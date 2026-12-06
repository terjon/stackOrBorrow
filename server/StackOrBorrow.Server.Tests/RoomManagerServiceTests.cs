using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Models;
using StackOrBorrow.Server.Api.Services;
using Xunit;

namespace StackOrBorrow.Server.Tests;

public sealed class RoomManagerServiceTests
{
    private static RoomManagerService CreateManager() => new(new StackOrBorrowEngine());

    [Fact]
    public async Task CreateRoom_AddsHostAndAppearsInPublicList()
    {
        var manager = CreateManager();

        var detail = await manager.CreateRoomAsync(
            "p1",
            "Alice",
            new CreateRoomRequest("Friday Night Table", RoomVisibility.Public));

        Assert.Equal("Friday Night Table", detail.RoomName);
        Assert.Equal(RoomStatus.Lobby, detail.Status);
        Assert.False(string.IsNullOrWhiteSpace(detail.InviteCode));
        Assert.Single(detail.Participants);
        Assert.True(detail.Participants[0].IsHost);

        var publicRooms = manager.GetPublicRooms();
        Assert.Single(publicRooms);
        Assert.Equal(detail.RoomId, publicRooms[0].RoomId);
    }

    [Fact]
    public async Task JoinRoom_WithPasswordAndInviteCode_ValidatesCredentials()
    {
        var manager = CreateManager();
        var created = await manager.CreateRoomAsync(
            "p1",
            "Alice",
            new CreateRoomRequest("Secret Table", RoomVisibility.Private, Password: "cards"));

        Assert.Empty(manager.GetPublicRooms());

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            manager.JoinRoomAsync("p2", "Bob", new JoinRoomRequest(InviteCode: created.InviteCode, Password: "wrong")));

        var joined = await manager.JoinRoomAsync(
            "p2",
            "Bob",
            new JoinRoomRequest(InviteCode: created.InviteCode, Password: "cards"));

        Assert.Equal(2, joined.Participants.Count);
        Assert.Contains(joined.Participants, p => p.PlayerId == "p2" && !p.IsSpectator);
    }

    [Fact]
    public async Task StartMatch_RequiresReadyPlayers_AndInitializesTableState()
    {
        var manager = CreateManager();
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
        Assert.NotNull(started.CurrentTableState);
        Assert.Equal(TurnPhase.DrawPhase, started.CurrentTableState!.Phase);
        Assert.Equal(2, started.CurrentTableState.Players.Count);
    }

    [Fact]
    public async Task SubmitAction_ConcurrentDrawRequests_AreSerializedByPerRoomLock()
    {
        var manager = CreateManager();
        var room = await manager.CreateRoomAsync("p1", "Alice", new CreateRoomRequest("Concurrency Room"));
        await manager.JoinRoomAsync("p2", "Bob", new JoinRoomRequest(RoomId: room.RoomId));
        await manager.SetReadyAsync(room.RoomId, "p1", true);
        await manager.SetReadyAsync(room.RoomId, "p2", true);

        var started = await manager.StartMatchAsync(room.RoomId, "p1");
        var currentPlayerId = started.CurrentTableState!.CurrentPlayer.PlayerId;

        var tasks = Enumerable.Range(0, 8)
            .Select(_ => manager.SubmitActionAsync(
                room.RoomId,
                currentPlayerId,
                new DrawCardAction(currentPlayerId, DrawSource.DrawPile)))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        // Exactly one draw should succeed; the remaining 7 must fail because phase transitioned to ActionPhase
        Assert.Equal(1, results.Count(r => r.Success));
        Assert.Equal(7, results.Count(r => !r.Success));

        var latest = manager.GetRoomDetail(room.RoomId);
        Assert.Equal(TurnPhase.ActionPhase, latest!.CurrentTableState!.Phase);
    }

    [Fact]
    public async Task ForceCloseRoom_RemovesRoomAndUpdatesMetrics()
    {
        var manager = CreateManager();
        var room = await manager.CreateRoomAsync("p1", "Alice", new CreateRoomRequest("Closable Room"));

        Assert.Equal(1, manager.GetMetrics().ActiveRoomCount);

        var closed = await manager.ForceCloseRoomAsync(room.RoomId, "Admin test");
        Assert.True(closed);
        Assert.Null(manager.GetRoomDetail(room.RoomId));
        Assert.Equal(0, manager.GetMetrics().ActiveRoomCount);
        Assert.Empty(manager.GetAllRooms());
    }
}
