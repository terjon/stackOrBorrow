/*
 * File: GameHubClientIntegrationTests.cs
 * Purpose: End-to-end integration tests exercising GameHubClientService against an in-process StubSignalRServer over live HTTP and SignalR connections.
 * Structure:
 *   - GameHubClientIntegrationTests xUnit test class covering guest auth, all Lobby/GameRoom hub RPCs, broadcast event delivery, error/disconnect handling, and ExponentialBackoffRetryPolicy bounds
 */
using System.Reflection;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging.Abstractions;
using StackOrBorrow.Client.App.Services;
using StackOrBorrow.Contracts.Gameplay;
using StackOrBorrow.Contracts.Notifications;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Models;
using Xunit;

namespace StackOrBorrow.Client.Tests;

public sealed class GameHubClientIntegrationTests
{
    private static async Task<(ClientSettingsService Settings, string TempPath)> CreateSettingsAsync(string serverUrl, string displayName = "Captain Test")
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"sob-hub-int-{Guid.NewGuid():N}.json");
        var settingsService = new ClientSettingsService(customFilePath: tempPath);
        await settingsService.SaveAsync(new ClientSettings
        {
            ServerUrl = serverUrl,
            PlayerDisplayName = displayName
        });
        return (settingsService, tempPath);
    }

    [Fact]
    public async Task ConnectAndAllHubMethodsAndEvents_EndToEnd_Succeeds()
    {
        await using var server = await StubSignalRServer.StartAsync();
        server.State.UserId = "cmdr-42";
        server.State.PublicRooms.Add(new RoomSummaryDto(
            RoomId: "room-seed",
            RoomName: "Orion Prime",
            Visibility: RoomVisibility.Public,
            Status: RoomStatus.Lobby,
            Edition: DeckEdition.Standard105,
            HardcoreTelemetry: false,
            PlayerCount: 1,
            MaxPlayers: 4,
            SpectatorCount: 0,
            HostDisplayName: "Admiral Vega",
            CreatedAtUtc: DateTimeOffset.UtcNow));

        var (settingsService, tempPath) = await CreateSettingsAsync(server.BaseUrl, "Captain Nova");
        try
        {
            await using var hubClient = new GameHubClientService(settingsService, NullLogger<GameHubClientService>.Instance);

            var connectionStates = new List<HubConnectionState>();
            hubClient.ConnectionStateChanged += s => connectionStates.Add(s);

            // Connect using guest auth flow
            await hubClient.ConnectAsync();

            Assert.True(hubClient.IsConnected);
            Assert.Equal(HubConnectionState.Connected, hubClient.LobbyState);
            Assert.Equal(HubConnectionState.Connected, hubClient.GameRoomState);
            Assert.Equal("cmdr-42", hubClient.CurrentUserId);
            Assert.Equal("Captain Nova", hubClient.CurrentDisplayName);
            Assert.Contains(HubConnectionState.Connected, connectionStates);

            // GetPublicRoomsAsync
            var rooms = await hubClient.GetPublicRoomsAsync();
            Assert.Single(rooms);
            Assert.Equal("Orion Prime", rooms[0].RoomName);

            // CreateRoomAsync (also triggers auto JoinRoomAsync)
            var created = await hubClient.CreateRoomAsync(new CreateRoomRequest(
                RoomName: "Nebula Clash",
                Visibility: RoomVisibility.Public,
                Password: null,
                RuleOptions: new CosmicRuleOptions(DeckEdition.Standard105, MaxPlayers: 4, HardcoreTelemetry: true)));
            Assert.Equal("Nebula Clash", created.RoomName);
            Assert.Equal(created.RoomId, hubClient.CurrentRoom?.RoomId);

            // JoinRoomAsync by invite code
            var joinedByInvite = await hubClient.JoinRoomAsync(new JoinRoomRequest(InviteCode: "INV777", AsSpectator: true));
            Assert.Equal(created.RoomId, joinedByInvite.RoomId);

            // SetReadyAsync & RoomStateUpdated event
            var roomStateTcs = new TaskCompletionSource<RoomDetailDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            hubClient.RoomStateUpdated += r => roomStateTcs.TrySetResult(r);
            await hubClient.SetReadyAsync(created.RoomId, true);
            var updatedRoom = await roomStateTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains(updatedRoom.Participants, p => p.PlayerId == "cmdr-42" && p.IsReady);

            // StartMatchAsync
            var engine = new StackOrBorrowEngine();
            var gameState = engine.CreateNewGame("game-int-1", [("cmdr-42", "Captain Nova", false), ("rival-1", "Mantis", true)], new CosmicRuleOptions());
            var tableView = TableViewProjector.Project(gameState);
            server.State.StartMatchRoomFactory = roomId => created with
            {
                Status = RoomStatus.InProgress,
                CurrentTableView = tableView
            };
            await hubClient.StartMatchAsync(created.RoomId);
            Assert.Contains(server.State.RecordedCalls, c => c == $"StartMatch:{created.RoomId}");

            // SubmitActionAsync (Success = true)
            server.State.SubmitActionHandler = req => new ActionResultDto(
                Success: true,
                ErrorCode: null,
                ErrorMessage: null,
                UpdatedTableView: tableView,
                Events: [],
                CorrelationId: "corr-ok");
            var okResult = await hubClient.SubmitActionAsync(new SubmitActionRequest(created.RoomId, new HarvestAction("cmdr-42")));
            Assert.True(okResult.Success);
            Assert.Equal("corr-ok", okResult.CorrelationId);

            // SubmitActionAsync (Success = false)
            server.State.SubmitActionHandler = req => new ActionResultDto(
                Success: false,
                ErrorCode: "NOT_YOUR_TURN",
                ErrorMessage: "Wait for your turn.",
                UpdatedTableView: null,
                Events: [],
                CorrelationId: "corr-rej");
            var rejectedResult = await hubClient.SubmitActionAsync(new SubmitActionRequest(created.RoomId, new HarvestAction("cmdr-42")));
            Assert.False(rejectedResult.Success);
            Assert.Equal("NOT_YOUR_TURN", rejectedResult.ErrorCode);

            // SendChatMessageAsync & ChatMessageReceived event
            var chatTcs = new TaskCompletionSource<ChatMessageDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            hubClient.ChatMessageReceived += msg => chatTcs.TrySetResult(msg);
            await hubClient.SendChatMessageAsync(created.RoomId, "All power to tractor beams!");
            var receivedChat = await chatTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("All power to tractor beams!", receivedChat.Content);

            // Lobby broadcast events: RoomCreated, RoomUpdated, RoomClosed, NotificationReceived
            var createdTcs = new TaskCompletionSource<RoomSummaryDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            var updatedTcs = new TaskCompletionSource<RoomSummaryDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            var closedTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var notifQueue = new System.Collections.Concurrent.ConcurrentQueue<NotificationPayload>();
            var notifCount = 0;
            var twoNotifsTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            hubClient.RoomCreated += r => createdTcs.TrySetResult(r);
            hubClient.RoomUpdated += r => updatedTcs.TrySetResult(r);
            hubClient.RoomClosed += id => closedTcs.TrySetResult(id);
            hubClient.NotificationReceived += n =>
            {
                notifQueue.Enqueue(n);
                if (Interlocked.Increment(ref notifCount) >= 2)
                {
                    twoNotifsTcs.TrySetResult(true);
                }
            };

            var summary = new RoomSummaryDto("room-live-1", "Cygnus Rift", RoomVisibility.Public, RoomStatus.Lobby, DeckEdition.EscapePod60, false, 1, 4, 0, "Lyra", DateTimeOffset.UtcNow);
            await server.BroadcastRoomCreatedAsync(summary);
            await server.BroadcastRoomUpdatedAsync(summary with { PlayerCount = 2 });
            await server.BroadcastRoomClosedAsync("room-live-1");
            await server.BroadcastLobbyNotificationAsync(new NotificationPayload(NotificationType.ServerAnnouncement, "Lobby", "Hello", null, DateTimeOffset.UtcNow));
            await server.BroadcastGameRoomNotificationAsync(new NotificationPayload(NotificationType.TurnStarted, "Turn", "Your turn", created.RoomId, DateTimeOffset.UtcNow));

            Assert.Equal("Cygnus Rift", (await createdTcs.Task.WaitAsync(TimeSpan.FromSeconds(5))).RoomName);
            Assert.Equal(2, (await updatedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5))).PlayerCount);
            Assert.Equal("room-live-1", await closedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            await twoNotifsTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, notifQueue.Count);

            // GameRoom broadcast events: TableStateUpdated, PlayerConnectionChanged, RoomForceClosed
            var tableTcs = new TaskCompletionSource<(ClientTableView View, ActionResultDto Result)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var connChangedTcs = new TaskCompletionSource<(string PlayerId, bool Connected)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var forceClosedTcs = new TaskCompletionSource<(string RoomId, string Reason)>(TaskCreationOptions.RunContinuationsAsynchronously);

            hubClient.TableStateUpdated += (v, r) => tableTcs.TrySetResult((v, r));
            hubClient.PlayerConnectionChanged += (p, c) => connChangedTcs.TrySetResult((p, c));
            hubClient.RoomForceClosed += (id, reason) => forceClosedTcs.TrySetResult((id, reason));

            await server.BroadcastTableStateUpdatedAsync(tableView, new ActionResultDto(true, null, null, tableView, [], "corr-table"));
            await server.BroadcastPlayerConnectionChangedAsync("rival-1", false);
            await server.BroadcastRoomForceClosedAsync(created.RoomId, "Admin shutdown");

            var (rxView, rxRes) = await tableTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(tableView.GameId, rxView.GameId);
            Assert.Equal("corr-table", rxRes.CorrelationId);

            var (rxPlayer, rxConn) = await connChangedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("rival-1", rxPlayer);
            Assert.False(rxConn);

            var (rxRoomId, rxReason) = await forceClosedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(created.RoomId, rxRoomId);
            Assert.Equal("Admin shutdown", rxReason);

            // LeaveRoomAsync
            await hubClient.LeaveRoomAsync(created.RoomId);
            Assert.Contains(server.State.RecordedCalls, c => c == $"LeaveRoom:{created.RoomId}");

            // DisconnectAsync
            await hubClient.DisconnectAsync();
            Assert.False(hubClient.IsConnected);
            Assert.Equal(HubConnectionState.Disconnected, hubClient.LobbyState);
            Assert.Equal(HubConnectionState.Disconnected, hubClient.GameRoomState);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task ConnectWithExplicitToken_AndErrorPaths_HandleExceptionsCleanly()
    {
        await using var server = await StubSignalRServer.StartAsync();
        var (settingsService, tempPath) = await CreateSettingsAsync(server.BaseUrl, string.Empty);
        try
        {
            await using var hubClient = new GameHubClientService(settingsService, NullLogger<GameHubClientService>.Instance);

            // Connect with explicit token (bypasses /api/auth/guest)
            await hubClient.ConnectAsync(accessToken: "pre-issued-token");
            Assert.True(hubClient.IsConnected);

            // CreateRoomAsync when auto-join throws (caught & logged as warning, returns created room)
            server.State.ThrowOnJoinRoom = true;
            var created = await hubClient.CreateRoomAsync(new CreateRoomRequest("Resilient Sector"));
            Assert.Equal("Resilient Sector", created.RoomName);

            // Direct JoinRoomAsync throws
            await Assert.ThrowsAsync<HubException>(() => hubClient.JoinRoomAsync(new JoinRoomRequest(RoomId: created.RoomId)));

            // GetPublicRoomsAsync throws
            server.State.ThrowOnGetPublicRooms = true;
            await Assert.ThrowsAsync<HubException>(() => hubClient.GetPublicRoomsAsync());

            // CreateRoomAsync throws
            server.State.ThrowOnCreateRoom = true;
            await Assert.ThrowsAsync<HubException>(() => hubClient.CreateRoomAsync(new CreateRoomRequest("Fail Sector")));

            // LeaveRoomAsync throws
            server.State.ThrowOnLeaveRoom = true;
            await Assert.ThrowsAsync<HubException>(() => hubClient.LeaveRoomAsync(created.RoomId));

            // SubmitActionAsync throws
            server.State.ThrowOnSubmitAction = true;
            await Assert.ThrowsAsync<HubException>(() => hubClient.SubmitActionAsync(new SubmitActionRequest(created.RoomId, new HarvestAction("p1"))));
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task ConnectAsync_WhenServerUnavailable_ThrowsAndEmitsDisconnected()
    {
        var (settingsService, tempPath) = await CreateSettingsAsync("http://127.0.0.1:1", "OfflineTester");
        try
        {
            await using var hubClient = new GameHubClientService(settingsService, NullLogger<GameHubClientService>.Instance);
            HubConnectionState? lastState = null;
            hubClient.ConnectionStateChanged += s => lastState = s;

            await Assert.ThrowsAnyAsync<Exception>(() => hubClient.ConnectAsync(accessToken: "tok"));
            Assert.Equal(HubConnectionState.Disconnected, lastState);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void ExponentialBackoffRetryPolicy_ReturnsBoundedDelaysWithJitter()
    {
        var policyType = typeof(GameHubClientService).GetNestedType("ExponentialBackoffRetryPolicy", BindingFlags.NonPublic);
        Assert.NotNull(policyType);

        var policy = (IRetryPolicy)Activator.CreateInstance(policyType!)!;

        var expectedSeconds = new[] { 1, 2, 4, 8, 16, 30, 30 };
        for (var i = 0; i < expectedSeconds.Length; i++)
        {
            var delay = policy.NextRetryDelay(new RetryContext { PreviousRetryCount = i });
            Assert.NotNull(delay);
            Assert.True(delay!.Value >= TimeSpan.FromSeconds(expectedSeconds[i]));
            Assert.True(delay.Value < TimeSpan.FromSeconds(expectedSeconds[i]) + TimeSpan.FromMilliseconds(500));
        }
    }
}
