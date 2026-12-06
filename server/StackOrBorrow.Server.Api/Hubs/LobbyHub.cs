/*
 * File: LobbyHub.cs
 * Purpose: Authenticated SignalR hub for lobby connection tracking, browsing public rooms, and creating new rooms.
 * Structure:
 *   - OnConnectedAsync/OnDisconnectedAsync updating presence tracking and notifying AdminHub metrics
 *   - GetPublicRoomsAsync and CreateRoomAsync broadcasting public room creation to lobby clients and admin consoles
 */
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using StackOrBorrow.Contracts.Hubs;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Server.Api.Services;

namespace StackOrBorrow.Server.Api.Hubs;

[Authorize]
public sealed class LobbyHub : Hub<ILobbyHubClient>, ILobbyHubServer
{
    private readonly IRoomManagerService _roomManager;
    private readonly IHubContext<AdminHub, IAdminHubClient> _adminHub;

    public LobbyHub(
        IRoomManagerService roomManager,
        IHubContext<AdminHub, IAdminHubClient> adminHub)
    {
        _roomManager = roomManager;
        _adminHub = adminHub;
    }

    public override async Task OnConnectedAsync()
    {
        var userId = GetUserId();
        if (!string.IsNullOrEmpty(userId))
        {
            _roomManager.TrackConnection(userId, Context.ConnectionId);
            await _adminHub.Clients.All.MetricsUpdatedAsync(_roomManager.GetMetrics());
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = GetUserId();
        if (!string.IsNullOrEmpty(userId))
        {
            _roomManager.UntrackConnection(userId, Context.ConnectionId);
            await _adminHub.Clients.All.MetricsUpdatedAsync(_roomManager.GetMetrics());
        }

        await base.OnDisconnectedAsync(exception);
    }

    public Task<IReadOnlyList<RoomSummaryDto>> GetPublicRoomsAsync()
    {
        return Task.FromResult(_roomManager.GetPublicRooms());
    }

    public async Task<RoomDetailDto> CreateRoomAsync(CreateRoomRequest request)
    {
        var userId = GetRequiredUserId();
        var displayName = GetDisplayName();

        var detail = await _roomManager.CreateRoomAsync(userId, displayName, request);

        if (detail.Visibility == RoomVisibility.Public)
        {
            var summary = _roomManager.GetPublicRooms().FirstOrDefault(r => r.RoomId == detail.RoomId);
            if (summary is not null)
            {
                await Clients.All.RoomCreatedAsync(summary);
            }
        }

        await _adminHub.Clients.All.RoomListChangedAsync(_roomManager.GetAllRooms());
        await _adminHub.Clients.All.MetricsUpdatedAsync(_roomManager.GetMetrics());

        return detail;
    }

    private string? GetUserId() =>
        Context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? Context.User?.FindFirstValue("sub");

    private string GetRequiredUserId() =>
        GetUserId() ?? throw new HubException("User identity is missing.");

    private string GetDisplayName() =>
        Context.User?.FindFirstValue("display_name")
        ?? Context.User?.Identity?.Name
        ?? "Player";
}
