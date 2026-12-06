/*
 * File: BackgroundServicesTests.cs
 * Purpose: Unit tests for server background hosted services handling SQLite observability flushing and idle room cleanup.
 * Structure:
 *   - SqliteObservabilityWriterService tests verifying periodic/shutdown flushes and fault tolerance
 *   - IdleRoomCleanupService test verifying scheduled pruning and SignalR hub notifications using stubbed hub clients
 */
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StackOrBorrow.Contracts.Admin;
using StackOrBorrow.Contracts.Gameplay;
using StackOrBorrow.Contracts.Hubs;
using StackOrBorrow.Contracts.Notifications;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Models;
using StackOrBorrow.Server.Api.Data;
using StackOrBorrow.Server.Api.Data.Entities;
using StackOrBorrow.Server.Api.Hubs;
using StackOrBorrow.Server.Api.Observability;
using StackOrBorrow.Server.Api.Services;
using Xunit;

namespace StackOrBorrow.Server.Tests;

public sealed class BackgroundServicesTests
{
    [Fact]
    public async Task SqliteObservabilityWriterService_FlushesEnqueuedLogsOnIntervalAndShutdown()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var _ = connection;

        var services = new ServiceCollection();
        services.AddDbContext<StackOrBorrowDbContext>(options => options.UseSqlite(connection));
        var provider = services.BuildServiceProvider();
        await using var __ = provider;

        using (var initScope = provider.CreateScope())
        {
            var db = initScope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();
            await db.Database.EnsureCreatedAsync();
        }

        using var sink = new SqliteObservabilitySink(provider.GetRequiredService<IServiceScopeFactory>());
        using var writerService = new SqliteObservabilityWriterService(sink);

        await writerService.StartAsync(CancellationToken.None);

        sink.Enqueue(new ObservabilityLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Level = "Information",
            Category = "StackOrBorrow.Server.Tests",
            EventName = "BackgroundFlush1",
            Message = "Persisted on periodic tick"
        });

        // Wait briefly for the 1-second PeriodicTimer tick to flush
        var persistedOnTick = false;
        for (var i = 0; i < 30; i++)
        {
            await Task.Delay(100);
            using var checkScope = provider.CreateScope();
            var db = checkScope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();
            if (await db.ObservabilityLogs.AnyAsync(l => l.EventName == "BackgroundFlush1"))
            {
                persistedOnTick = true;
                break;
            }
        }

        Assert.True(persistedOnTick);

        // Enqueue another entry right before StopAsync to verify shutdown flush in finally block
        sink.Enqueue(new ObservabilityLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Level = "Warning",
            Category = "StackOrBorrow.Server.Tests",
            EventName = "BackgroundFlushShutdown",
            Message = "Persisted on shutdown"
        });

        await writerService.StopAsync(CancellationToken.None);

        using var finalScope = provider.CreateScope();
        var finalDb = finalScope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();
        Assert.True(await finalDb.ObservabilityLogs.AnyAsync(l => l.EventName == "BackgroundFlushShutdown"));
    }

    [Fact]
    public async Task SqliteObservabilityWriterService_SwallowsFlushExceptionsGracefully()
    {
        var throwingSink = new ThrowingObservabilitySink();
        using var writerService = new SqliteObservabilityWriterService(throwingSink);

        await writerService.StartAsync(CancellationToken.None);
        await Task.Delay(1250);
        await writerService.StopAsync(CancellationToken.None);

        Assert.True(throwingSink.FlushAttempts >= 2);
    }

    [Fact]
    public async Task IdleRoomCleanupService_StartAndStopLifecycle_AndPrunesIdleRoomsOnTick()
    {
        var lobbyClient = new RecordingLobbyHubClient();
        var gameRoomClient = new RecordingGameRoomHubClient();
        var metricsSignalled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var adminClient = new RecordingAdminHubClient(() => metricsSignalled.TrySetResult(true));

        var stubManager = new StubCleanupRoomManager(["idle-room-1"]);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Rooms:CleanupIntervalSeconds"] = "5",
                ["Rooms:IdleTimeoutMinutes"] = "1"
            })
            .Build();

        using var service = new IdleRoomCleanupService(
            stubManager,
            new StubHubContext<LobbyHub, ILobbyHubClient>(lobbyClient),
            new StubHubContext<GameRoomHub, IGameRoomHubClient>(gameRoomClient),
            new StubHubContext<AdminHub, IAdminHubClient>(adminClient),
            config,
            NullLogger<IdleRoomCleanupService>.Instance);

        await service.StartAsync(CancellationToken.None);

        var completed = await Task.WhenAny(metricsSignalled.Task, Task.Delay(TimeSpan.FromSeconds(8)));
        await service.StopAsync(CancellationToken.None);

        Assert.Same(metricsSignalled.Task, completed);
        Assert.Contains("idle-room-1", lobbyClient.ClosedRoomIds);
        Assert.Contains(gameRoomClient.ForceClosedEvents, e => e.RoomId == "idle-room-1");
        Assert.True(adminClient.RoomListChangedCalls >= 1);
        Assert.True(adminClient.MetricsUpdatedCalls >= 1);
    }

    private sealed class ThrowingObservabilitySink : ISqliteObservabilitySink
    {
        public int FlushAttempts { get; private set; }
        public void Enqueue(ObservabilityLogEntry entry) { }
        public Task FlushAsync(CancellationToken ct = default)
        {
            FlushAttempts++;
            throw new InvalidOperationException("Simulated SQLite lock failure");
        }
    }

    private sealed class StubCleanupRoomManager : IRoomManagerService
    {
        private readonly IReadOnlyList<string> _roomsToClose;
        private bool _returnedOnce;

        public StubCleanupRoomManager(IReadOnlyList<string> roomsToClose) => _roomsToClose = roomsToClose;

        public Task<IReadOnlyList<string>> CleanupIdleRoomsAsync(TimeSpan idleTimeout, CancellationToken cancellationToken = default)
        {
            if (!_returnedOnce)
            {
                _returnedOnce = true;
                return Task.FromResult(_roomsToClose);
            }

            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }

        public IReadOnlyList<RoomSummaryDto> GetPublicRooms() => [];
        public IReadOnlyList<RoomSummaryDto> GetAllRooms() => [];
        public RoomDetailDto? GetRoomDetail(string roomId) => null;
        public TableState? GetFullTableState(string roomId) => null;
        public Task<RoomDetailDto> CreateRoomAsync(string hostPlayerId, string hostDisplayName, CreateRoomRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<RoomDetailDto> JoinRoomAsync(string playerId, string displayName, JoinRoomRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<(RoomDetailDto? UpdatedRoom, bool RoomClosed)> LeaveRoomAsync(string roomId, string playerId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<RoomDetailDto> SetReadyAsync(string roomId, string playerId, bool isReady, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<RoomDetailDto> StartMatchAsync(string roomId, string requestingPlayerId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ActionResultDto> SubmitActionAsync(string roomId, string playerId, GameAction action, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> ForceCloseRoomAsync(string roomId, string reason, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<RoomDetailDto?> KickPlayerAsync(string roomId, string targetPlayerId, CancellationToken cancellationToken = default) => Task.FromResult<RoomDetailDto?>(null);
        public Task<IReadOnlyList<RoomDetailDto>> SetPlayerConnectionAsync(string playerId, bool isConnected, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<RoomDetailDto>>([]);
        public ServerMetricsDto GetMetrics() => new(0, 0, 0, TimeSpan.FromMinutes(1), DateTimeOffset.UtcNow);
        public void TrackConnection(string userId, string connectionId) { }
        public void UntrackConnection(string userId, string connectionId) { }
        public bool IsUserOnline(string userId) => false;
        public IReadOnlyCollection<string> GetConnectedUserIds() => [];
    }

    private sealed class StubHubContext<THub, TClient> : IHubContext<THub, TClient>
        where THub : Hub<TClient>
        where TClient : class
    {
        public StubHubContext(TClient client)
        {
            Clients = new StubHubClients<TClient>(client);
            Groups = new StubGroupManager();
        }

        public IHubClients<TClient> Clients { get; }
        public IGroupManager Groups { get; }
    }

    private sealed class StubHubClients<TClient> : IHubClients<TClient>
        where TClient : class
    {
        private readonly TClient _client;
        public StubHubClients(TClient client) => _client = client;
        public TClient All => _client;
        public TClient AllExcept(IReadOnlyList<string> excludedConnectionIds) => _client;
        public TClient Client(string connectionId) => _client;
        public TClient Clients(IReadOnlyList<string> connectionIds) => _client;
        public TClient Group(string groupName) => _client;
        public TClient GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => _client;
        public TClient Groups(IReadOnlyList<string> groupNames) => _client;
        public TClient User(string userId) => _client;
        public TClient Users(IReadOnlyList<string> userIds) => _client;
    }

    private sealed class StubGroupManager : IGroupManager
    {
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class RecordingLobbyHubClient : ILobbyHubClient
    {
        public List<string> ClosedRoomIds { get; } = [];
        public Task RoomCreatedAsync(RoomSummaryDto room) => Task.CompletedTask;
        public Task RoomUpdatedAsync(RoomSummaryDto room) => Task.CompletedTask;
        public Task RoomClosedAsync(string roomId) { ClosedRoomIds.Add(roomId); return Task.CompletedTask; }
        public Task ReceiveNotificationAsync(NotificationPayload notification) => Task.CompletedTask;
    }

    private sealed class RecordingGameRoomHubClient : IGameRoomHubClient
    {
        public List<(string RoomId, string Reason)> ForceClosedEvents { get; } = [];
        public Task RoomStateUpdatedAsync(RoomDetailDto room) => Task.CompletedTask;
        public Task TableStateUpdatedAsync(ClientTableView tableView, ActionResultDto lastAction) => Task.CompletedTask;
        public Task ChatMessageReceivedAsync(ChatMessageDto message) => Task.CompletedTask;
        public Task PlayerConnectionChangedAsync(string playerId, bool isConnected) => Task.CompletedTask;
        public Task ReceiveNotificationAsync(NotificationPayload notification) => Task.CompletedTask;
        public Task RoomForceClosedAsync(string roomId, string reason) { ForceClosedEvents.Add((roomId, reason)); return Task.CompletedTask; }
    }

    private sealed class RecordingAdminHubClient : IAdminHubClient
    {
        private readonly Action _onMetrics;
        public RecordingAdminHubClient(Action onMetrics) => _onMetrics = onMetrics;
        public int MetricsUpdatedCalls { get; private set; }
        public int RoomListChangedCalls { get; private set; }
        public Task MetricsUpdatedAsync(ServerMetricsDto metrics) { MetricsUpdatedCalls++; _onMetrics(); return Task.CompletedTask; }
        public Task RoomListChangedAsync(IReadOnlyList<RoomSummaryDto> rooms) { RoomListChangedCalls++; return Task.CompletedTask; }
    }
}
