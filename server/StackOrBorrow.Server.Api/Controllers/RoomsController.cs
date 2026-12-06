using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using StackOrBorrow.Contracts.Hubs;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Server.Api.Hubs;
using StackOrBorrow.Server.Api.Services;

namespace StackOrBorrow.Server.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class RoomsController : ControllerBase
{
    private readonly IRoomManagerService _roomManager;
    private readonly IHubContext<LobbyHub, ILobbyHubClient> _lobbyHub;
    private readonly IHubContext<AdminHub, IAdminHubClient> _adminHub;

    public RoomsController(
        IRoomManagerService roomManager,
        IHubContext<LobbyHub, ILobbyHubClient> lobbyHub,
        IHubContext<AdminHub, IAdminHubClient> adminHub)
    {
        _roomManager = roomManager;
        _lobbyHub = lobbyHub;
        _adminHub = adminHub;
    }

    [HttpGet]
    public ActionResult<IReadOnlyList<RoomSummaryDto>> GetPublicRooms()
    {
        return Ok(_roomManager.GetPublicRooms());
    }

    [HttpGet("{roomId}")]
    public ActionResult<RoomDetailDto> GetRoom(string roomId)
    {
        var detail = _roomManager.GetRoomDetail(roomId);
        return detail is null ? NotFound() : Ok(detail);
    }

    [Authorize]
    [HttpPost]
    public async Task<ActionResult<RoomDetailDto>> CreateRoom([FromBody] CreateRoomRequest request, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var displayName = User.FindFirstValue("display_name") ?? User.Identity?.Name ?? "Player";
        var detail = await _roomManager.CreateRoomAsync(userId, displayName, request, cancellationToken);

        if (detail.Visibility == RoomVisibility.Public)
        {
            var summary = _roomManager.GetPublicRooms().FirstOrDefault(r => r.RoomId == detail.RoomId);
            if (summary is not null)
            {
                await _lobbyHub.Clients.All.RoomCreatedAsync(summary);
            }
        }

        await _adminHub.Clients.All.RoomListChangedAsync(_roomManager.GetAllRooms());
        await _adminHub.Clients.All.MetricsUpdatedAsync(_roomManager.GetMetrics());

        return CreatedAtAction(nameof(GetRoom), new { roomId = detail.RoomId }, detail);
    }
}
