/*
 * File: RoomManagerServiceTests.cs
 * Purpose: Core unit tests for RoomManagerService covering deck editions, redacted table views, gameplay actions, concurrency locking, and observability logging.
 * Structure:
 *   - Edition capacity tests (Standard105 vs. EscapePod60) and password/invite join validation
 *   - Match start, ClientTableView redaction, Harvest/SpacePiracy execution, concurrent lock serialization, spectator restrictions, and moderation events
 */
using System.Collections.Concurrent;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Models;
using StackOrBorrow.Server.Api.Data.Entities;
using StackOrBorrow.Server.Api.Observability;
using StackOrBorrow.Server.Api.Services;
using Xunit;

namespace StackOrBorrow.Server.Tests;

public sealed class RoomManagerServiceTests
{
    private sealed class InMemoryObservabilitySink : ISqliteObservabilitySink
    {
        public ConcurrentQueue<ObservabilityLogEntry> Entries { get; } = new();

        public void Enqueue(ObservabilityLogEntry entry) => Entries.Enqueue(entry);

        public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private static (RoomManagerService Manager, InMemoryObservabilitySink Sink) CreateManagerWithSink()
    {
        var sink = new InMemoryObservabilitySink();
        var manager = new RoomManagerService(new StackOrBorrowEngine(), sink);
        return (manager, sink);
    }

    [Fact]
    public async Task CreateRoom_Standard105_AllowsUpToSixPlayersAndAppearsInPublicList()
    {
        var (manager, sink) = CreateManagerWithSink();

        var detail = await manager.CreateRoomAsync(
            "p1",
            "Commander 1",
            new CreateRoomRequest(
                "Nebula Sector",
                RoomVisibility.Public,
                RuleOptions: new CosmicRuleOptions(Edition: DeckEdition.Standard105, MaxPlayers: 6)));

        Assert.Equal("Nebula Sector", detail.RoomName);
        Assert.Equal(RoomStatus.Lobby, detail.Status);
        Assert.Equal(DeckEdition.Standard105, detail.RuleOptions.Edition);
        Assert.Equal(6, detail.RuleOptions.EffectiveMaxPlayers);
        Assert.False(string.IsNullOrWhiteSpace(detail.InviteCode));
        Assert.Single(detail.Participants);
        Assert.True(detail.Participants[0].IsHost);

        for (var i = 2; i <= 6; i++)
        {
            await manager.JoinRoomAsync($"p{i}", $"Commander {i}", new JoinRoomRequest(RoomId: detail.RoomId));
        }

        // 7th player must be rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.JoinRoomAsync("p7", "Commander 7", new JoinRoomRequest(RoomId: detail.RoomId)));

        var publicRooms = manager.GetPublicRooms();
        Assert.Single(publicRooms);
        Assert.Equal(detail.RoomId, publicRooms[0].RoomId);
        Assert.Equal(DeckEdition.Standard105, publicRooms[0].Edition);
        Assert.Equal(6, publicRooms[0].PlayerCount);
        Assert.Equal(6, publicRooms[0].MaxPlayers);

        Assert.Contains(sink.Entries, e => e.EventName == "RoomCreated" && e.RoomId == detail.RoomId);
        Assert.Equal(5, sink.Entries.Count(e => e.EventName == "PlayerJoined" && e.RoomId == detail.RoomId));
    }

    [Fact]
    public async Task CreateRoom_EscapePod60_EnforcesMaxFourPlayers()
    {
        var (manager, _) = CreateManagerWithSink();

        // Even if MaxPlayers is requested as 6, EscapePod60 caps EffectiveMaxPlayers to 4
        var detail = await manager.CreateRoomAsync(
            "p1",
            "Commander 1",
            new CreateRoomRequest(
                "Escape Pod",
                RoomVisibility.Public,
                RuleOptions: new CosmicRuleOptions(Edition: DeckEdition.EscapePod60, MaxPlayers: 6, HardcoreTelemetry: true)));

        Assert.Equal(DeckEdition.EscapePod60, detail.RuleOptions.Edition);
        Assert.Equal(4, detail.RuleOptions.EffectiveMaxPlayers);
        Assert.True(detail.RuleOptions.HardcoreTelemetry);

        await manager.JoinRoomAsync("p2", "Commander 2", new JoinRoomRequest(RoomId: detail.RoomId));
        await manager.JoinRoomAsync("p3", "Commander 3", new JoinRoomRequest(RoomId: detail.RoomId));
        await manager.JoinRoomAsync("p4", "Commander 4", new JoinRoomRequest(RoomId: detail.RoomId));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.JoinRoomAsync("p5", "Commander 5", new JoinRoomRequest(RoomId: detail.RoomId)));

        var summary = manager.GetPublicRooms().Single();
        Assert.Equal(DeckEdition.EscapePod60, summary.Edition);
        Assert.True(summary.HardcoreTelemetry);
        Assert.Equal(4, summary.MaxPlayers);
    }

    [Fact]
    public async Task JoinRoom_WithPasswordAndInviteCode_ValidatesCredentials()
    {
        var (manager, _) = CreateManagerWithSink();
        var created = await manager.CreateRoomAsync(
            "p1",
            "Alice",
            new CreateRoomRequest("Secret Sector", RoomVisibility.Private, Password: "warp"));

        Assert.Empty(manager.GetPublicRooms());

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            manager.JoinRoomAsync("p2", "Bob", new JoinRoomRequest(InviteCode: created.InviteCode, Password: "wrong")));

        var joined = await manager.JoinRoomAsync(
            "p2",
            "Bob",
            new JoinRoomRequest(InviteCode: created.InviteCode, Password: "warp"));

        Assert.Equal(2, joined.Participants.Count);
        Assert.Contains(joined.Participants, p => p.PlayerId == "p2" && !p.IsSpectator);
    }

    [Fact]
    public async Task StartMatch_RequiresReadyPlayers_AndProjectsRedactedTableView()
    {
        var (manager, sink) = CreateManagerWithSink();
        var room = await manager.CreateRoomAsync("p1", "Alice", new CreateRoomRequest("Match Room"));
        await manager.JoinRoomAsync("p2", "Bob", new JoinRoomRequest(RoomId: room.RoomId));

        // Not ready yet
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartMatchAsync(room.RoomId, "p1"));

        // Non-host cannot start
        await manager.SetReadyAsync(room.RoomId, "p1", true);
        await manager.SetReadyAsync(room.RoomId, "p2", true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => manager.StartMatchAsync(room.RoomId, "p2"));

        // Host starts when all players are ready
        var started = await manager.StartMatchAsync(room.RoomId, "p1");
        Assert.Equal(RoomStatus.InProgress, started.Status);
        Assert.NotNull(started.CurrentTableView);
        Assert.Equal(TurnPhase.AwaitingManeuver, started.CurrentTableView!.Phase);
        Assert.Equal(2, started.CurrentTableView.Commanders.Count);
        Assert.NotNull(started.CurrentTableView.TopCardSensorPing);
        Assert.Equal(105 - 8, started.CurrentTableView.DeepSpaceDeckCount);

        // Verify ClientTableView is strictly redacted (type has no DeepSpaceDeck or WarpVault card lists)
        Assert.Null(typeof(ClientTableView).GetProperty("DeepSpaceDeck"));
        Assert.Null(typeof(CommanderPublicView).GetProperty("WarpVault"));

        // Verify internal diagnostic method still holds authoritative TableState
        var fullState = manager.GetFullTableState(room.RoomId);
        Assert.NotNull(fullState);
        Assert.Equal(started.CurrentTableView.DeepSpaceDeckCount, fullState!.DeepSpaceDeck.Count);
        Assert.Equal(fullState.TopDeckCard!.BackPing, started.CurrentTableView.TopCardSensorPing);

        Assert.Contains(sink.Entries, e => e.EventName == "MatchStarted" && e.RoomId == room.RoomId);
    }

    [Fact]
    public async Task SubmitAction_HarvestAndSpacePiracy_ReturnCorrelationIdAndEmitObservabilityLogs()
    {
        var (manager, sink) = CreateManagerWithSink();
        var room = await manager.CreateRoomAsync("p1", "Alice", new CreateRoomRequest("Telemetry Arena"));
        await manager.JoinRoomAsync("p2", "Bob", new JoinRoomRequest(RoomId: room.RoomId));
        await manager.SetReadyAsync(room.RoomId, "p1", true);
        await manager.SetReadyAsync(room.RoomId, "p2", true);

        var started = await manager.StartMatchAsync(room.RoomId, "p1");
        var firstPlayer = started.CurrentTableView!.CurrentCommander.PlayerId;
        var otherPlayer = started.CurrentTableView.Commanders.First(c => c.PlayerId != firstPlayer).PlayerId;

        // 1. Validation failure (wrong player acting out of turn)
        var invalidResult = await manager.SubmitActionAsync(
            room.RoomId,
            otherPlayer,
            new HarvestAction(otherPlayer));

        Assert.False(invalidResult.Success);
        Assert.False(string.IsNullOrWhiteSpace(invalidResult.CorrelationId));
        Assert.NotNull(invalidResult.UpdatedTableView);
        Assert.Contains(sink.Entries, e =>
            e.EventName == "ActionValidationFailed"
            && e.Level == "Warning"
            && e.CorrelationId == invalidResult.CorrelationId
            && e.RoomId == room.RoomId
            && e.PlayerId == otherPlayer);

        // 2. Authoritative HarvestAction
        var harvestResult = await manager.SubmitActionAsync(
            room.RoomId,
            firstPlayer,
            new HarvestAction(firstPlayer));

        Assert.True(harvestResult.Success);
        Assert.False(string.IsNullOrWhiteSpace(harvestResult.CorrelationId));
        Assert.NotNull(harvestResult.UpdatedTableView);
        Assert.NotEmpty(harvestResult.Events);
        Assert.Contains(sink.Entries, e =>
            e.EventName == "ActionExecuted"
            && e.Level == "Information"
            && e.CorrelationId == harvestResult.CorrelationId
            && e.RoomId == room.RoomId
            && e.PlayerId == firstPlayer
            && !string.IsNullOrWhiteSpace(e.PayloadJson));

        // 3. Authoritative SpacePiracyAction on next active commander
        var nextCommander = harvestResult.UpdatedTableView!.CurrentCommander.PlayerId;
        var targetCommander = harvestResult.UpdatedTableView.Commanders.First(c => c.PlayerId != nextCommander).PlayerId;

        var piracyResult = await manager.SubmitActionAsync(
            room.RoomId,
            nextCommander,
            new SpacePiracyAction(nextCommander, targetCommander));

        Assert.True(piracyResult.Success);
        Assert.False(string.IsNullOrWhiteSpace(piracyResult.CorrelationId));
        Assert.NotNull(piracyResult.UpdatedTableView);
        Assert.NotEmpty(piracyResult.Events);
        Assert.Contains(sink.Entries, e =>
            e.EventName == "ActionExecuted"
            && e.CorrelationId == piracyResult.CorrelationId
            && e.PlayerId == nextCommander);
    }

    [Fact]
    public async Task SubmitAction_ConcurrentHarvestRequests_AreSerializedByPerRoomLock()
    {
        var (manager, _) = CreateManagerWithSink();
        var room = await manager.CreateRoomAsync("p1", "Alice", new CreateRoomRequest("Concurrency Room"));
        await manager.JoinRoomAsync("p2", "Bob", new JoinRoomRequest(RoomId: room.RoomId));
        await manager.SetReadyAsync(room.RoomId, "p1", true);
        await manager.SetReadyAsync(room.RoomId, "p2", true);

        var started = await manager.StartMatchAsync(room.RoomId, "p1");
        var currentPlayerId = started.CurrentTableView!.CurrentCommander.PlayerId;

        var tasks = Enumerable.Range(0, 8)
            .Select(_ => manager.SubmitActionAsync(
                room.RoomId,
                currentPlayerId,
                new HarvestAction(currentPlayerId)))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        // Exactly one harvest should succeed; the remaining 7 must fail because the turn advanced to the other commander
        Assert.Equal(1, results.Count(r => r.Success));
        Assert.Equal(7, results.Count(r => !r.Success));
        Assert.All(results, r => Assert.False(string.IsNullOrWhiteSpace(r.CorrelationId)));

        var latest = manager.GetRoomDetail(room.RoomId);
        Assert.NotNull(latest?.CurrentTableView);
        Assert.NotEqual(currentPlayerId, latest!.CurrentTableView!.CurrentCommander.PlayerId);
    }

    [Fact]
    public async Task ForceCloseRoom_AndKickPlayer_UpdateStateAndEmitObservabilityLogs()
    {
        var (manager, sink) = CreateManagerWithSink();
        var room = await manager.CreateRoomAsync("p1", "Alice", new CreateRoomRequest("Moderation Room"));
        await manager.JoinRoomAsync("p2", "Bob", new JoinRoomRequest(RoomId: room.RoomId));

        // Kick p2
        var afterKick = await manager.KickPlayerAsync(room.RoomId, "p2");
        Assert.NotNull(afterKick);
        Assert.Single(afterKick!.Participants);
        Assert.DoesNotContain(afterKick.Participants, p => p.PlayerId == "p2");
        Assert.Contains(sink.Entries, e => e.EventName == "PlayerKicked" && e.RoomId == room.RoomId && e.PlayerId == "p2");

        Assert.Equal(1, manager.GetMetrics().ActiveRoomCount);

        // Force-close room
        var closed = await manager.ForceCloseRoomAsync(room.RoomId, "Admin test");
        Assert.True(closed);
        Assert.Null(manager.GetRoomDetail(room.RoomId));
        Assert.Equal(0, manager.GetMetrics().ActiveRoomCount);
        Assert.Empty(manager.GetAllRooms());
        Assert.Contains(sink.Entries, e => e.EventName == "RoomForceClosed" && e.RoomId == room.RoomId);
    }

    [Fact]
    public async Task SubmitAction_OutOfTurn_ReturnsValidationErrorAndLogsFailure()
    {
        var (manager, sink) = CreateManagerWithSink();
        var room = await manager.CreateRoomAsync("p1", "Alice", new CreateRoomRequest("Validation Room"));
        await manager.JoinRoomAsync("p2", "Bob", new JoinRoomRequest(RoomId: room.RoomId));
        await manager.SetReadyAsync(room.RoomId, "p1", true);
        await manager.SetReadyAsync(room.RoomId, "p2", true);
        var started = await manager.StartMatchAsync(room.RoomId, "p1");

        var activeId = started.CurrentTableView!.CurrentCommander.PlayerId;
        var waitingId = activeId == "p1" ? "p2" : "p1";

        var rejected = await manager.SubmitActionAsync(room.RoomId, waitingId, new HarvestAction(waitingId));

        Assert.False(rejected.Success);
        Assert.Equal("NOT_YOUR_TURN", rejected.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(rejected.CorrelationId));
        Assert.Contains(sink.Entries, e => e.RoomId == room.RoomId && e.PlayerId == waitingId && e.Level == "Warning");
    }

    [Fact]
    public async Task Spectator_CanJoinRoomAndViewRedactedState_CannotSubmitActions()
    {
        var (manager, _) = CreateManagerWithSink();
        var room = await manager.CreateRoomAsync("p1", "Alice", new CreateRoomRequest("Spectator Room"));
        await manager.JoinRoomAsync("p2", "Bob", new JoinRoomRequest(RoomId: room.RoomId));
        var withSpec = await manager.JoinRoomAsync("spec1", "Watcher", new JoinRoomRequest(RoomId: room.RoomId, AsSpectator: true));

        Assert.Contains(withSpec.Participants, p => p.PlayerId == "spec1" && p.IsSpectator);

        await manager.SetReadyAsync(room.RoomId, "p1", true);
        await manager.SetReadyAsync(room.RoomId, "p2", true);
        await manager.StartMatchAsync(room.RoomId, "p1");

        var specAction = await manager.SubmitActionAsync(room.RoomId, "spec1", new HarvestAction("spec1"));
        Assert.False(specAction.Success);
    }
}
