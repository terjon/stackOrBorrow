/*
 * File: HubsTests.cs
 * Purpose: Unit tests for AdminHub, LobbyHub, and GameRoomHub verifying SignalR group routing, real-time notifications, chat muting, and SQLite match persistence.
 * Structure:
 *   - AdminHub and LobbyHub tests covering snapshots, connection tracking, public/private room creation, and missing identity handling
 *   - GameRoomHub tests covering join/ready/leave, full match execution through GameOver with DB persistence, and muted chat rejection
 *   - Lightweight SignalR HubCallerContext, HubClients, GroupManager, and recording client test doubles
 */
using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackOrBorrow.Contracts.Admin;
using StackOrBorrow.Contracts.Gameplay;
using StackOrBorrow.Contracts.Hubs;
using StackOrBorrow.Contracts.Notifications;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Models;
using StackOrBorrow.Server.Api.Data;
using StackOrBorrow.Server.Api.Data.Entities;
using StackOrBorrow.Server.Api.Hubs;
using StackOrBorrow.Server.Api.Services;
using Xunit;

namespace StackOrBorrow.Server.Tests;

public sealed class HubsTests
{
    private static async Task<(SqliteConnection Connection, ServiceProvider Provider)> CreateSqliteScopeHostAsync()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var services = new ServiceCollection();
        services.AddDbContext<StackOrBorrowDbContext>(options => options.UseSqlite(connection));
        var provider = services.BuildServiceProvider();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();
            await db.Database.EnsureCreatedAsync();
        }

        return (connection, provider);
    }

    private static ClaimsPrincipal CreatePrincipal(string? userId, string? displayName = null, bool useSubClaim = false)
    {
        var claims = new List<Claim>();
        if (userId is not null)
        {
            claims.Add(new Claim(useSubClaim ? "sub" : ClaimTypes.NameIdentifier, userId));
        }

        if (displayName is not null)
        {
            claims.Add(new Claim("display_name", displayName));
        }

        var identity = claims.Count > 0 ? new ClaimsIdentity(claims, "TestAuth") : new ClaimsIdentity();
        return new ClaimsPrincipal(identity);
    }

    // -------------------------------------------------------------------------
    // AdminHub
    // -------------------------------------------------------------------------

    [Fact]
    public async Task AdminHub_OnConnectedAndRequestSnapshot_SendMetricsAndRoomsToCaller()
    {
        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        await roomManager.CreateRoomAsync("host-1", "Nova", new CreateRoomRequest("Bridge 1"));

        var callerClient = new RecordingAdminHubClient();
        var hub = new AdminHub(roomManager)
        {
            Context = new TestHubCallerContext("admin-conn-1", CreatePrincipal("admin-1", "Admin")),
            Clients = new TestHubCallerClients<IAdminHubClient>(callerClient),
            Groups = new TestGroupManager()
        };

        await hub.OnConnectedAsync();
        Assert.Single(callerClient.MetricsUpdates);
        Assert.Single(callerClient.RoomListUpdates);
        Assert.Single(callerClient.RoomListUpdates[0]);

        await hub.RequestSnapshotAsync();
        Assert.Equal(2, callerClient.MetricsUpdates.Count);
        Assert.Equal(2, callerClient.RoomListUpdates.Count);
    }

    // -------------------------------------------------------------------------
    // LobbyHub
    // -------------------------------------------------------------------------

    [Fact]
    public async Task LobbyHub_LifecycleAndRoomCreation_TracksConnectionsAndBroadcastsPublicRoomsOnly()
    {
        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        var lobbyClient = new RecordingLobbyHubClient();
        var adminClient = new RecordingAdminHubClient();

        var hub = new LobbyHub(roomManager, new TestHubContext<AdminHub, IAdminHubClient>(adminClient))
        {
            Context = new TestHubCallerContext("lobby-conn-1", CreatePrincipal("u1", "Commander Nova")),
            Clients = new TestHubCallerClients<ILobbyHubClient>(lobbyClient),
            Groups = new TestGroupManager()
        };

        await hub.OnConnectedAsync();
        Assert.True(roomManager.IsUserOnline("u1"));
        Assert.Single(adminClient.MetricsUpdates);

        var pubDetail = await hub.CreateRoomAsync(new CreateRoomRequest("Public Arena", RoomVisibility.Public));
        Assert.Equal("Public Arena", pubDetail.RoomName);
        Assert.Single(lobbyClient.CreatedRooms);
        Assert.Equal(pubDetail.RoomId, lobbyClient.CreatedRooms[0].RoomId);
        Assert.Single(adminClient.RoomListUpdates);

        var privDetail = await hub.CreateRoomAsync(new CreateRoomRequest("Private Vault", RoomVisibility.Private));
        Assert.Equal(RoomVisibility.Private, privDetail.Visibility);
        Assert.Single(lobbyClient.CreatedRooms); // Private room is NOT broadcast to lobby
        Assert.Equal(2, adminClient.RoomListUpdates.Count);

        var publicRooms = await hub.GetPublicRoomsAsync();
        var onlyPublic = Assert.Single(publicRooms);
        Assert.Equal(pubDetail.RoomId, onlyPublic.RoomId);

        await hub.OnDisconnectedAsync(null);
        Assert.False(roomManager.IsUserOnline("u1"));
    }

    [Fact]
    public async Task LobbyHub_MissingIdentity_ThrowsOnCreateRoom_AndNoOpsOnConnectDisconnect()
    {
        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        var lobbyClient = new RecordingLobbyHubClient();
        var adminClient = new RecordingAdminHubClient();

        var hub = new LobbyHub(roomManager, new TestHubContext<AdminHub, IAdminHubClient>(adminClient))
        {
            Context = new TestHubCallerContext("anon-conn", new ClaimsPrincipal(new ClaimsIdentity())),
            Clients = new TestHubCallerClients<ILobbyHubClient>(lobbyClient),
            Groups = new TestGroupManager()
        };

        await hub.OnConnectedAsync();
        await hub.OnDisconnectedAsync(null);
        Assert.Empty(adminClient.MetricsUpdates);

        await Assert.ThrowsAsync<HubException>(() => hub.CreateRoomAsync(new CreateRoomRequest("Fail Room")));
    }

    // -------------------------------------------------------------------------
    // GameRoomHub
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GameRoomHub_ConnectDisconnectJoinReadyLeave_UpdatesGroupsRoomsAndHubs()
    {
        var (connection, provider) = await CreateSqliteScopeHostAsync();
        await using var _ = connection;
        await using var __ = provider;

        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        var lobbyClient = new RecordingLobbyHubClient();
        var adminClient = new RecordingAdminHubClient();
        var gameClient = new RecordingGameRoomHubClient();
        var groups = new TestGroupManager();

        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();

        GameRoomHub CreateHub(string connId, string userId, string displayName) => new(
            roomManager,
            new TestHubContext<LobbyHub, ILobbyHubClient>(lobbyClient),
            new TestHubContext<AdminHub, IAdminHubClient>(adminClient),
            scopeFactory)
        {
            Context = new TestHubCallerContext(connId, CreatePrincipal(userId, displayName)),
            Clients = new TestHubCallerClients<IGameRoomHubClient>(gameClient),
            Groups = groups
        };

        var created = await roomManager.CreateRoomAsync("p1", "Nova", new CreateRoomRequest("Orion Station", RoomVisibility.Public));

        // p1 connects -> added to existing room group and marked connected
        var hubP1 = CreateHub("conn-p1", "p1", "Nova");
        await hubP1.OnConnectedAsync();
        Assert.Contains(("conn-p1", GameRoomHub.RoomGroup(created.RoomId)), groups.Added);
        Assert.Contains(("p1", true), gameClient.ConnectionChanges);

        // p2 joins via hub
        var hubP2 = CreateHub("conn-p2", "p2", "Vega");
        await hubP2.OnConnectedAsync();
        var joined = await hubP2.JoinRoomAsync(new JoinRoomRequest(RoomId: created.RoomId));
        Assert.Equal(2, joined.Participants.Count);
        Assert.Contains(("conn-p2", GameRoomHub.RoomGroup(created.RoomId)), groups.Added);
        Assert.NotEmpty(lobbyClient.UpdatedRooms);

        // SetReady
        await hubP1.SetReadyAsync(created.RoomId, true);
        await hubP2.SetReadyAsync(created.RoomId, true);
        Assert.True(gameClient.RoomStateUpdates.Last().Participants.All(p => p.IsReady));

        // p2 disconnects -> PlayerConnectionChanged(false)
        await hubP2.OnDisconnectedAsync(null);
        Assert.Contains(("p2", false), gameClient.ConnectionChanges);

        // p2 leaves -> room remains open with p1
        await hubP2.LeaveRoomAsync(created.RoomId);
        Assert.Contains(("conn-p2", GameRoomHub.RoomGroup(created.RoomId)), groups.Removed);
        Assert.Empty(lobbyClient.ClosedRoomIds);

        // p1 leaves -> room closes and lobby is notified
        await hubP1.LeaveRoomAsync(created.RoomId);
        Assert.Contains(created.RoomId, lobbyClient.ClosedRoomIds);
    }

    [Fact]
    public async Task GameRoomHub_FullMatchFlow_PersistsMatchMovesAndBroadcastsAllEventNotifications()
    {
        var (connection, provider) = await CreateSqliteScopeHostAsync();
        await using var _ = connection;
        await using var __ = provider;

        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        var lobbyClient = new RecordingLobbyHubClient();
        var adminClient = new RecordingAdminHubClient();
        var gameClient = new RecordingGameRoomHubClient();
        var groups = new TestGroupManager();
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();

        GameRoomHub CreateHub(string connId, string userId, string displayName) => new(
            roomManager,
            new TestHubContext<LobbyHub, ILobbyHubClient>(lobbyClient),
            new TestHubContext<AdminHub, IAdminHubClient>(adminClient),
            scopeFactory)
        {
            Context = new TestHubCallerContext(connId, CreatePrincipal(userId, displayName)),
            Clients = new TestHubCallerClients<IGameRoomHubClient>(gameClient),
            Groups = groups
        };

        var room = await roomManager.CreateRoomAsync(
            "p1",
            "Commander Nova",
            new CreateRoomRequest("Escape Pod Duel", RoomVisibility.Public, RuleOptions: new CosmicRuleOptions(Edition: DeckEdition.EscapePod60)));

        var hubP1 = CreateHub("conn-1", "p1", "Commander Nova");
        var hubP2 = CreateHub("conn-2", "p2", "Captain Vega");

        await hubP2.JoinRoomAsync(new JoinRoomRequest(RoomId: room.RoomId));
        await hubP1.SetReadyAsync(room.RoomId, true);
        await hubP2.SetReadyAsync(room.RoomId, true);

        await hubP1.StartMatchAsync(room.RoomId);

        // Verify MatchRecord persisted
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();
            var match = await db.Matches.SingleAsync();
            Assert.Equal(room.RoomId, match.RoomId);
            Assert.Null(match.CompletedAtUtc);
        }

        Assert.Contains(gameClient.Notifications, n => n.Type == NotificationType.TurnStarted);

        // Invalid action (wrong player) returns failure without broadcasting
        var preTableUpdates = gameClient.TableStateUpdates.Count;
        var invalidRes = await hubP2.SubmitActionAsync(new SubmitActionRequest(room.RoomId, new HarvestAction("p1")));
        Assert.False(invalidRes.Success);
        Assert.Equal(preTableUpdates, gameClient.TableStateUpdates.Count);

        // Play the match to completion using full table state so we hit Harvest, SpacePiracy, ExtraTurn, TurnAdvanced, and GameWon
        var sawPiracy = false;
        var sawExtraTurn = false;
        var safety = 0;

        while (safety++ < 250)
        {
            var fullState = roomManager.GetFullTableState(room.RoomId)!;
            if (fullState.Phase == TurnPhase.GameOver)
            {
                break;
            }

            var active = fullState.CurrentCommander;
            var opponent = fullState.Commanders.First(c => c.PlayerId != active.PlayerId);
            var activeHub = active.PlayerId == "p1" ? hubP1 : hubP2;
            var topSuit = fullState.DeepSpaceDeck[0].FrontSuit;

            GameAction action;
            if (opponent.SectorBay.Any(c => c.Suit == topSuit))
            {
                // Guaranteed SpacePiracy hit -> CardsPiratedEvent + ExtraTurnGrantedEvent
                action = new SpacePiracyAction(active.PlayerId, opponent.PlayerId);
            }
            else if (active.SectorBay.Any(c => c.Suit == topSuit))
            {
                // Guaranteed Harvest hit -> CardsVaultedEvent + ExtraTurnGrantedEvent (or GameWonEvent)
                action = new HarvestAction(active.PlayerId);
            }
            else if (!sawPiracy && safety % 3 == 0)
            {
                // SpacePiracy miss -> RaidFailedEvent + TurnAdvancedEvent
                action = new SpacePiracyAction(active.PlayerId, opponent.PlayerId);
            }
            else
            {
                // Harvest miss -> HarvestMissedEvent + TurnAdvancedEvent
                action = new HarvestAction(active.PlayerId);
            }

            var res = await activeHub.SubmitActionAsync(new SubmitActionRequest(room.RoomId, action));
            Assert.True(res.Success, res.ErrorMessage);

            if (res.Events.Any(e => e is CardsPiratedEvent)) sawPiracy = true;
            if (res.Events.Any(e => e is ExtraTurnGrantedEvent)) sawExtraTurn = true;
        }

        Assert.True(sawPiracy);
        Assert.True(sawExtraTurn);
        Assert.Contains(gameClient.Notifications, n => n.Type == NotificationType.SectorPirated);
        Assert.Contains(gameClient.Notifications, n => n.Type == NotificationType.ExtraTurnGranted);
        Assert.Contains(gameClient.Notifications, n => n.Type == NotificationType.TurnStarted);
        Assert.Contains(gameClient.Notifications, n => n.Type == NotificationType.MatchCompleted);

        // Verify MoveLogs and MatchRecord completion persisted in SQLite
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();
            var match = await db.Matches.SingleAsync();
            Assert.NotNull(match.CompletedAtUtc);
            Assert.NotNull(match.FinalStateJson);
            Assert.True(match.TotalTurns > 0);
            Assert.True(await db.MoveLogs.CountAsync() > 0);
        }
    }

    [Fact]
    public async Task GameRoomHub_SendChatMessage_IgnoresWhitespace_BroadcastsNormal_AndBlocksMutedUsers()
    {
        var (connection, provider) = await CreateSqliteScopeHostAsync();
        await using var _ = connection;
        await using var __ = provider;

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();
            db.Users.Add(new PlayerAccount
            {
                Id = "muted-user",
                UserName = "muted",
                DisplayName = "Silent Sam",
                IsMuted = true,
                MutedUntilUtc = DateTimeOffset.UtcNow.AddHours(1)
            });
            await db.SaveChangesAsync();
        }

        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        var gameClient = new RecordingGameRoomHubClient();
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();

        GameRoomHub CreateHub(string userId, string displayName) => new(
            roomManager,
            new TestHubContext<LobbyHub, ILobbyHubClient>(new RecordingLobbyHubClient()),
            new TestHubContext<AdminHub, IAdminHubClient>(new RecordingAdminHubClient()),
            scopeFactory)
        {
            Context = new TestHubCallerContext($"conn-{userId}", CreatePrincipal(userId, displayName)),
            Clients = new TestHubCallerClients<IGameRoomHubClient>(gameClient),
            Groups = new TestGroupManager()
        };

        var normalHub = CreateHub("p1", "Nova");
        await normalHub.SendChatMessageAsync("room-1", "   ");
        Assert.Empty(gameClient.ChatMessages);

        await normalHub.SendChatMessageAsync("room-1", "  Good luck commanders!  ");
        var chat = Assert.Single(gameClient.ChatMessages);
        Assert.Equal("Good luck commanders!", chat.Content);
        Assert.Equal("p1", chat.SenderPlayerId);
        Assert.Equal("Nova", chat.SenderDisplayName);

        var mutedHub = CreateHub("muted-user", "Silent Sam");
        var ex = await Assert.ThrowsAsync<HubException>(() => mutedHub.SendChatMessageAsync("room-1", "Hello?"));
        Assert.Contains("muted", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // Lightweight SignalR test doubles
    // -------------------------------------------------------------------------

    private sealed class TestHubCallerContext : HubCallerContext
    {
        private readonly string _connectionId;
        private readonly ClaimsPrincipal? _user;
        private readonly Dictionary<object, object?> _items = [];
        private readonly IFeatureCollection _features = new FeatureCollection();

        public TestHubCallerContext(string connectionId, ClaimsPrincipal? user)
        {
            _connectionId = connectionId;
            _user = user;
        }

        public override string ConnectionId => _connectionId;
        public override string? UserIdentifier => _user?.FindFirstValue(ClaimTypes.NameIdentifier);
        public override ClaimsPrincipal? User => _user;
        public override IDictionary<object, object?> Items => _items;
        public override IFeatureCollection Features => _features;
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }

    private sealed class TestHubCallerClients<TClient> : IHubCallerClients<TClient>
        where TClient : class
    {
        private readonly TClient _client;

        public TestHubCallerClients(TClient client) => _client = client;

        public TClient All => _client;
        public TClient Caller => _client;
        public TClient Others => _client;
        public TClient AllExcept(IReadOnlyList<string> excludedConnectionIds) => _client;
        public TClient Client(string connectionId) => _client;
        public TClient Clients(IReadOnlyList<string> connectionIds) => _client;
        public TClient Group(string groupName) => _client;
        public TClient GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => _client;
        public TClient Groups(IReadOnlyList<string> groupNames) => _client;
        public TClient OthersInGroup(string groupName) => _client;
        public TClient User(string userId) => _client;
        public TClient Users(IReadOnlyList<string> userIds) => _client;
    }

    private sealed class TestHubContext<THub, TClient> : IHubContext<THub, TClient>
        where THub : Hub<TClient>
        where TClient : class
    {
        public TestHubContext(TClient client)
        {
            Clients = new TestHubCallerClients<TClient>(client);
            Groups = new TestGroupManager();
        }

        public IHubClients<TClient> Clients { get; }
        public IGroupManager Groups { get; }
    }

    private sealed class TestGroupManager : IGroupManager
    {
        public List<(string ConnectionId, string GroupName)> Added { get; } = [];
        public List<(string ConnectionId, string GroupName)> Removed { get; } = [];

        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            Added.Add((connectionId, groupName));
            return Task.CompletedTask;
        }

        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            Removed.Add((connectionId, groupName));
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLobbyHubClient : ILobbyHubClient
    {
        public List<RoomSummaryDto> CreatedRooms { get; } = [];
        public List<RoomSummaryDto> UpdatedRooms { get; } = [];
        public List<string> ClosedRoomIds { get; } = [];
        public List<NotificationPayload> Notifications { get; } = [];

        public Task RoomCreatedAsync(RoomSummaryDto room) { CreatedRooms.Add(room); return Task.CompletedTask; }
        public Task RoomUpdatedAsync(RoomSummaryDto room) { UpdatedRooms.Add(room); return Task.CompletedTask; }
        public Task RoomClosedAsync(string roomId) { ClosedRoomIds.Add(roomId); return Task.CompletedTask; }
        public Task ReceiveNotificationAsync(NotificationPayload notification) { Notifications.Add(notification); return Task.CompletedTask; }
    }

    private sealed class RecordingGameRoomHubClient : IGameRoomHubClient
    {
        public List<RoomDetailDto> RoomStateUpdates { get; } = [];
        public List<(ClientTableView View, ActionResultDto Result)> TableStateUpdates { get; } = [];
        public List<ChatMessageDto> ChatMessages { get; } = [];
        public List<(string PlayerId, bool IsConnected)> ConnectionChanges { get; } = [];
        public List<NotificationPayload> Notifications { get; } = [];
        public List<(string RoomId, string Reason)> ForceClosedEvents { get; } = [];

        public Task RoomStateUpdatedAsync(RoomDetailDto room) { RoomStateUpdates.Add(room); return Task.CompletedTask; }
        public Task TableStateUpdatedAsync(ClientTableView tableView, ActionResultDto lastAction) { TableStateUpdates.Add((tableView, lastAction)); return Task.CompletedTask; }
        public Task ChatMessageReceivedAsync(ChatMessageDto message) { ChatMessages.Add(message); return Task.CompletedTask; }
        public Task PlayerConnectionChangedAsync(string playerId, bool isConnected) { ConnectionChanges.Add((playerId, isConnected)); return Task.CompletedTask; }
        public Task ReceiveNotificationAsync(NotificationPayload notification) { Notifications.Add(notification); return Task.CompletedTask; }
        public Task RoomForceClosedAsync(string roomId, string reason) { ForceClosedEvents.Add((roomId, reason)); return Task.CompletedTask; }
    }

    private sealed class RecordingAdminHubClient : IAdminHubClient
    {
        public List<ServerMetricsDto> MetricsUpdates { get; } = [];
        public List<IReadOnlyList<RoomSummaryDto>> RoomListUpdates { get; } = [];

        public Task MetricsUpdatedAsync(ServerMetricsDto metrics) { MetricsUpdates.Add(metrics); return Task.CompletedTask; }
        public Task RoomListChangedAsync(IReadOnlyList<RoomSummaryDto> rooms) { RoomListUpdates.Add(rooms); return Task.CompletedTask; }
    }
}
