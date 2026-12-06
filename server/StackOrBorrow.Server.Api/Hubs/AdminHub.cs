/*
 * File: AdminHub.cs
 * Purpose: Admin-authorized SignalR hub pushing live server metrics and room-list snapshots to connected admin consoles.
 * Structure:
 *   - OnConnectedAsync pushing initial metrics and room list to the connecting admin
 *   - RequestSnapshotAsync allowing on-demand refresh of metrics and room summaries
 */
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using StackOrBorrow.Contracts.Hubs;
using StackOrBorrow.Server.Api.Services;

namespace StackOrBorrow.Server.Api.Hubs;

[Authorize(Policy = "AdminOnly")]
public sealed class AdminHub : Hub<IAdminHubClient>
{
    private readonly IRoomManagerService _roomManager;

    public AdminHub(IRoomManagerService roomManager)
    {
        _roomManager = roomManager;
    }

    public override async Task OnConnectedAsync()
    {
        await Clients.Caller.MetricsUpdatedAsync(_roomManager.GetMetrics());
        await Clients.Caller.RoomListChangedAsync(_roomManager.GetAllRooms());
        await base.OnConnectedAsync();
    }

    public async Task RequestSnapshotAsync()
    {
        await Clients.Caller.MetricsUpdatedAsync(_roomManager.GetMetrics());
        await Clients.Caller.RoomListChangedAsync(_roomManager.GetAllRooms());
    }
}
