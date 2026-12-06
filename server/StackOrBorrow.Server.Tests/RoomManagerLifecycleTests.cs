/*
 * File: RoomManagerLifecycleTests.cs
 * Purpose: Unit tests verifying RoomManagerService lifecycle transitions, host transfer, presence tracking, idle pruning, and validation error paths.
 * Structure:
 *   - Tests for LeaveRoomAsync host transfer/closure, SetPlayerConnectionAsync, and connection tracking metrics
 *   - Tests for GetFullTableState, CleanupIdleRoomsAsync, password/invite/capacity validation, and ready/start/action/kick/force-close branches
 */
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Models;
using StackOrBorrow.Server.Api.Data.Entities;
using StackOrBorrow.Server.Api.Observability;
using StackOrBorrow.Server.Api.Services;
using Xunit;

namespace StackOrBorrow.Server.Tests;

public sealed class RoomManagerLifecycleTests
{
    private static RoomManagerService CreateManager()
    {
        return new RoomManagerService(new StackOrBorrowEngine());
    }

    [Fact]
    public async Task LeaveRoomAsync_TransfersHostToNextActivePlayer_AndClosesRoomWhenLastLeaves()
    {
        var manager = CreateManager();
        var room = await manager.CreateRoomAsync("host-1", "Commander Nova", new CreateRoomRequest("Orion Outpost"));
        await manager.JoinRoomAsync("spec-1", "Watcher", new JoinRoomRequest(RoomId: room.RoomId, AsSpectator: true));
        await manager.JoinRoomAsync("p2", "Captain Vega", new JoinRoomRequest(RoomId: room.RoomId));

        // Host leaves -> host should transfer to non-spectator p2, not spec-1
        var (afterHostLeft, closedAfterHost) = await manager.LeaveRoomAsync(room.RoomId, "host-1");
        Assert.False(closedAfterHost);
        Assert.NotNull(afterHostLeft);
        Assert.Equal(2, afterHostLeft.Participants.Count);
        Assert.True(afterHostLeft.Participants.Single(p => p.PlayerId == "p2").IsHost);
        Assert.False(afterHostLeft.Participants.Single(p => p.PlayerId == "spec-1").IsHost);

        // p2 leaves -> only spectator remains, so host transfers to spec-1
        var (afterP2Left, closedAfterP2) = await manager.LeaveRoomAsync(room.RoomId, "p2");
        Assert.False(closedAfterP2);
        Assert.NotNull(afterP2Left);
        var onlyRemaining = Assert.Single(afterP2Left.Participants);
        Assert.Equal("spec-1", onlyRemaining.PlayerId);
        Assert.True(onlyRemaining.IsHost);

        // Last participant leaves -> room closes and is removed from active rooms
        var (afterLastLeft, closedAfterLast) = await manager.LeaveRoomAsync(room.RoomId, "spec-1");
        Assert.True(closedAfterLast);
        Assert.Null(afterLastLeft);
        Assert.Null(manager.GetRoomDetail(room.RoomId));
        Assert.Empty(manager.GetAllRooms());

        // Leaving unknown room returns (null, false)
        var (unknownRoom, unknownClosed) = await manager.LeaveRoomAsync("unknown-room", "p1");
        Assert.Null(unknownRoom);
        Assert.False(unknownClosed);
    }

    [Fact]
    public async Task SetPlayerConnectionAsync_MarksPlayerDisconnectedAndReconnectedAcrossRooms()
    {
        var manager = CreateManager();
        var room1 = await manager.CreateRoomAsync("p1", "Nova", new CreateRoomRequest("Sector 1"));
        var room2 = await manager.CreateRoomAsync("p2", "Vega", new CreateRoomRequest("Sector 2"));
        await manager.JoinRoomAsync("p1", "Nova", new JoinRoomRequest(RoomId: room2.RoomId));

        var disconnectedUpdates = await manager.SetPlayerConnectionAsync("p1", isConnected: false);
        Assert.Equal(2, disconnectedUpdates.Count);
        Assert.All(disconnectedUpdates, detail =>
        {
            var p1 = detail.Participants.Single(p => p.PlayerId == "p1");
            Assert.False(p1.IsConnected);
        });

        var reconnectedUpdates = await manager.SetPlayerConnectionAsync("p1", isConnected: true);
        Assert.Equal(2, reconnectedUpdates.Count);
        Assert.All(reconnectedUpdates, detail =>
        {
            var p1 = detail.Participants.Single(p => p.PlayerId == "p1");
            Assert.True(p1.IsConnected);
        });
    }

    [Fact]
    public void TrackAndUntrackConnection_UpdatesOnlineStateConnectedIdsAndMetrics()
    {
        var manager = CreateManager();

        Assert.False(manager.IsUserOnline("p1"));
        Assert.Equal(0, manager.GetMetrics().ConnectedPlayerCount);

        manager.TrackConnection("p1", "conn-a");
        manager.TrackConnection("p1", "conn-b");
        manager.TrackConnection("p2", "conn-c");

        Assert.True(manager.IsUserOnline("p1"));
        Assert.True(manager.IsUserOnline("p2"));
        Assert.Equal(2, manager.GetMetrics().ConnectedPlayerCount);
        var connectedIds = manager.GetConnectedUserIds();
        Assert.Equal(2, connectedIds.Count);
        Assert.Contains("p1", connectedIds);
        Assert.Contains("p2", connectedIds);

        // Removing one of p1's two connections keeps p1 online
        manager.UntrackConnection("p1", "conn-a");
        Assert.True(manager.IsUserOnline("p1"));
        Assert.Equal(2, manager.GetMetrics().ConnectedPlayerCount);

        // Removing p1's last connection marks p1 offline
        manager.UntrackConnection("p1", "conn-b");
        Assert.False(manager.IsUserOnline("p1"));
        Assert.Equal(1, manager.GetMetrics().ConnectedPlayerCount);
    }

    [Fact]
    public async Task GetFullTableState_ReturnsNullInLobby_AndUnredactedTableStateWithDeepSpaceDeckInMatch()
    {
        var manager = CreateManager();
        var room = await manager.CreateRoomAsync(
            "host-1",
            "Nova",
            new CreateRoomRequest("Deck Inspection", RuleOptions: new CosmicRuleOptions(Edition: DeckEdition.Standard105)));

        Assert.Null(manager.GetFullTableState(room.RoomId));
        Assert.Null(manager.GetFullTableState("missing-room"));

        await manager.JoinRoomAsync("p2", "Vega", new JoinRoomRequest(RoomId: room.RoomId));
        await manager.SetReadyAsync(room.RoomId, "host-1", true);
        await manager.SetReadyAsync(room.RoomId, "p2", true);
        await manager.StartMatchAsync(room.RoomId, "host-1");

        var fullState = manager.GetFullTableState(room.RoomId);
        Assert.NotNull(fullState);
        Assert.NotEmpty(fullState.DeepSpaceDeck);
        Assert.Equal(2, fullState.Commanders.Count);

        var detail = manager.GetRoomDetail(room.RoomId);
        Assert.NotNull(detail?.CurrentTableView);
        Assert.Equal(fullState.DeepSpaceDeck.Count, detail.CurrentTableView.DeepSpaceDeckCount);
    }

    [Fact]
    public async Task CleanupIdleRoomsAsync_RemovesExpiredRoomsAndPreservesActiveRooms()
    {
        var manager = CreateManager();
        var idleRoom = await manager.CreateRoomAsync("host-1", "Nova", new CreateRoomRequest("Idle Room"));

        // Ensure measurable time passes before creating/touching the active room
        await Task.Delay(30);
        var activeRoom = await manager.CreateRoomAsync("host-2", "Vega", new CreateRoomRequest("Active Room"));

        // Cutoff with negative timeout closes everything; test selective cleanup first with 15ms timeout
        var closedSelective = await manager.CleanupIdleRoomsAsync(TimeSpan.FromMilliseconds(15));
        Assert.Contains(idleRoom.RoomId, closedSelective);
        Assert.DoesNotContain(activeRoom.RoomId, closedSelective);
        Assert.Null(manager.GetRoomDetail(idleRoom.RoomId));
        Assert.NotNull(manager.GetRoomDetail(activeRoom.RoomId));

        // Cleanup with zero timeout removes remaining room
        var closedAll = await manager.CleanupIdleRoomsAsync(TimeSpan.Zero);
        Assert.Contains(activeRoom.RoomId, closedAll);
        Assert.Empty(manager.GetAllRooms());
    }

    [Fact]
    public async Task CreateAndJoinRoom_ValidatesNamePasswordInviteCodeRejoinAndCapacity()
    {
        var sink = new RecordingObservabilitySink();
        var manager = new RoomManagerService(new StackOrBorrowEngine(), sink);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            manager.CreateRoomAsync("host-1", "Nova", new CreateRoomRequest("   ")));

        var room = await manager.CreateRoomAsync(
            "host-1",
            "Nova",
            new CreateRoomRequest(
                "Locked Bay",
                RoomVisibility.Private,
                Password: "warp-password",
                RuleOptions: new CosmicRuleOptions(Edition: DeckEdition.EscapePod60, MaxPlayers: 2)));

        // Nonexistent room ID and invalid invite code
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            manager.JoinRoomAsync("p2", "Vega", new JoinRoomRequest(RoomId: "does-not-exist")));
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            manager.JoinRoomAsync("p2", "Vega", new JoinRoomRequest(InviteCode: "BAD999")));

        // Missing or wrong password
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            manager.JoinRoomAsync("p2", "Vega", new JoinRoomRequest(RoomId: room.RoomId)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            manager.JoinRoomAsync("p2", "Vega", new JoinRoomRequest(RoomId: room.RoomId, Password: "wrong")));

        // Join via invite code with valid password
        var joined = await manager.JoinRoomAsync("p2", "Vega", new JoinRoomRequest(InviteCode: room.InviteCode, Password: "warp-password"));
        Assert.Equal(2, joined.Participants.Count);

        // Rejoin updates display name
        var rejoined = await manager.JoinRoomAsync("p2", "Captain Vega", new JoinRoomRequest(RoomId: room.RoomId, Password: "warp-password"));
        Assert.Equal("Captain Vega", rejoined.Participants.Single(p => p.PlayerId == "p2").DisplayName);

        // Full room rejects 3rd active player, but allows spectator
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.JoinRoomAsync("p3", "Orion", new JoinRoomRequest(RoomId: room.RoomId, Password: "warp-password")));
        var asSpec = await manager.JoinRoomAsync("p3", "Orion", new JoinRoomRequest(RoomId: room.RoomId, Password: "warp-password", AsSpectator: true));
        Assert.True(asSpec.Participants.Single(p => p.PlayerId == "p3").IsSpectator);

        // Non-member LeaveRoom returns current detail and false
        var (afterNonMemberLeave, wasClosed) = await manager.LeaveRoomAsync(room.RoomId, "stranger");
        Assert.False(wasClosed);
        Assert.NotNull(afterNonMemberLeave);

        Assert.Contains(sink.Entries, e => e.EventName == "RoomCreated");
        Assert.Contains(sink.Entries, e => e.EventName == "PlayerJoined");
        Assert.Contains(sink.Entries, e => e.EventName == "PlayerRejoined");
    }

    [Fact]
    public async Task ReadyStartAndSubmitAction_EnforceAllValidationBranches()
    {
        var sink = new RecordingObservabilitySink();
        var manager = new RoomManagerService(new StackOrBorrowEngine(), sink);

        var room = await manager.CreateRoomAsync("host-1", "Nova", new CreateRoomRequest("Validation Arena"));

        // SetReady errors: missing room, missing player, spectator
        await Assert.ThrowsAsync<KeyNotFoundException>(() => manager.SetReadyAsync("missing", "host-1", true));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => manager.SetReadyAsync(room.RoomId, "ghost", true));
        await manager.JoinRoomAsync("spec-1", "Watcher", new JoinRoomRequest(RoomId: room.RoomId, AsSpectator: true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SetReadyAsync(room.RoomId, "spec-1", true));

        // SubmitAction before match starts & for nonexistent room
        var missingRoomRes = await manager.SubmitActionAsync("missing", "host-1", new HarvestAction("host-1"));
        Assert.False(missingRoomRes.Success);
        Assert.Equal("ROOM_NOT_FOUND", missingRoomRes.ErrorCode);

        var preMatchRes = await manager.SubmitActionAsync(room.RoomId, "host-1", new HarvestAction("host-1"));
        Assert.False(preMatchRes.Success);
        Assert.Equal("MATCH_NOT_ACTIVE", preMatchRes.ErrorCode);

        // StartMatch errors: < 2 players, non-host, unready players
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartMatchAsync(room.RoomId, "host-1"));
        await manager.JoinRoomAsync("p2", "Vega", new JoinRoomRequest(RoomId: room.RoomId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => manager.StartMatchAsync(room.RoomId, "p2"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartMatchAsync(room.RoomId, "host-1"));

        await manager.SetReadyAsync(room.RoomId, "host-1", true);
        await manager.SetReadyAsync(room.RoomId, "p2", true);
        await manager.StartMatchAsync(room.RoomId, "host-1");

        // Cannot toggle ready or start again once InProgress
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SetReadyAsync(room.RoomId, "host-1", false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartMatchAsync(room.RoomId, "host-1"));

        // SubmitAction validation: player mismatch, spectator, out-of-turn engine failure
        var mismatch = await manager.SubmitActionAsync(room.RoomId, "host-1", new HarvestAction("p2"));
        Assert.False(mismatch.Success);
        Assert.Equal("PLAYER_MISMATCH", mismatch.ErrorCode);

        var spectatorAct = await manager.SubmitActionAsync(room.RoomId, "spec-1", new HarvestAction("spec-1"));
        Assert.False(spectatorAct.Success);
        Assert.Equal("NOT_A_PLAYER", spectatorAct.ErrorCode);

        var state = manager.GetFullTableState(room.RoomId)!;
        var notCurrentPlayer = state.Commanders.First(c => c.PlayerId != state.CurrentCommander.PlayerId).PlayerId;
        var outOfTurn = await manager.SubmitActionAsync(room.RoomId, notCurrentPlayer, new HarvestAction(notCurrentPlayer));
        Assert.False(outOfTurn.Success);
        Assert.NotNull(outOfTurn.ErrorCode);

        // KickPlayer & ForceCloseRoom
        var afterKick = await manager.KickPlayerAsync(room.RoomId, "spec-1");
        Assert.NotNull(afterKick);
        Assert.DoesNotContain(afterKick.Participants, p => p.PlayerId == "spec-1");

        Assert.False(await manager.ForceCloseRoomAsync("missing", "test"));
        Assert.True(await manager.ForceCloseRoomAsync(room.RoomId, "test"));
        Assert.Contains(sink.Entries, e => e.EventName == "RoomForceClosed");
        Assert.Contains(sink.Entries, e => e.EventName == "PlayerKicked");
    }

    private sealed class RecordingObservabilitySink : ISqliteObservabilitySink
    {
        public List<ObservabilityLogEntry> Entries { get; } = [];
        public void Enqueue(ObservabilityLogEntry entry) => Entries.Add(entry);
        public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
