/*
 * File: AdminController.cs
 * Purpose: Admin-only REST API controller providing server telemetry, room oversight, player moderation, global broadcasts, and observability log queries.
 * Structure:
 *   - Metrics and room inspection/force-close endpoints with SignalR hub notifications
 *   - Player search and moderation action endpoints (warn, mute, kick, ban, unban) persisted to SQLite
 *   - Global announcement broadcast and filtered ObservabilityLogs query endpoints
 */
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using StackOrBorrow.Contracts.Admin;
using StackOrBorrow.Contracts.Hubs;
using StackOrBorrow.Contracts.Notifications;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Server.Api.Data;
using StackOrBorrow.Server.Api.Data.Entities;
using StackOrBorrow.Server.Api.Hubs;
using StackOrBorrow.Server.Api.Services;

namespace StackOrBorrow.Server.Api.Controllers;

[ApiController]
[Authorize(Policy = "AdminOnly")]
[Route("api/[controller]")]
public sealed class AdminController : ControllerBase
{
    private readonly IRoomManagerService _roomManager;
    private readonly StackOrBorrowDbContext _db;
    private readonly IHubContext<LobbyHub, ILobbyHubClient> _lobbyHub;
    private readonly IHubContext<GameRoomHub, IGameRoomHubClient> _gameRoomHub;
    private readonly IHubContext<AdminHub, IAdminHubClient> _adminHub;

    public AdminController(
        IRoomManagerService roomManager,
        StackOrBorrowDbContext db,
        IHubContext<LobbyHub, ILobbyHubClient> lobbyHub,
        IHubContext<GameRoomHub, IGameRoomHubClient> gameRoomHub,
        IHubContext<AdminHub, IAdminHubClient> adminHub)
    {
        _roomManager = roomManager;
        _db = db;
        _lobbyHub = lobbyHub;
        _gameRoomHub = gameRoomHub;
        _adminHub = adminHub;
    }

    [HttpGet("metrics")]
    public ActionResult<ServerMetricsDto> GetMetrics()
    {
        return Ok(_roomManager.GetMetrics());
    }

    [HttpGet("rooms")]
    public ActionResult<IReadOnlyList<RoomSummaryDto>> GetAllRooms()
    {
        return Ok(_roomManager.GetAllRooms());
    }

    [HttpGet("rooms/{roomId}")]
    public ActionResult<RoomDetailDto> GetRoomDetail(string roomId)
    {
        var detail = _roomManager.GetRoomDetail(roomId);
        return detail is null ? NotFound() : Ok(detail);
    }

    [HttpPost("rooms/{roomId}/force-close")]
    public async Task<IActionResult> ForceCloseRoom(
        string roomId,
        [FromQuery] string? reason = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveReason = string.IsNullOrWhiteSpace(reason) ? "Closed by server administrator." : reason.Trim();
        var closed = await _roomManager.ForceCloseRoomAsync(roomId, effectiveReason, cancellationToken);
        if (!closed)
        {
            return NotFound();
        }

        await _gameRoomHub.Clients.Group(GameRoomHub.RoomGroup(roomId)).RoomForceClosedAsync(roomId, effectiveReason);
        await _lobbyHub.Clients.All.RoomClosedAsync(roomId);
        await _adminHub.Clients.All.RoomListChangedAsync(_roomManager.GetAllRooms());
        await _adminHub.Clients.All.MetricsUpdatedAsync(_roomManager.GetMetrics());

        return NoContent();
    }

    [HttpGet("players")]
    public async Task<ActionResult<IReadOnlyList<PlayerModerationSummaryDto>>> SearchPlayers(
        [FromQuery] string? query = null,
        CancellationToken cancellationToken = default)
    {
        var usersQuery = _db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim().ToLowerInvariant();
            usersQuery = usersQuery.Where(u =>
                u.DisplayName.ToLower().Contains(term)
                || (u.UserName != null && u.UserName.ToLower().Contains(term))
                || u.Id.ToLower().Contains(term));
        }

        var users = (await usersQuery.ToListAsync(cancellationToken))
            .OrderByDescending(u => u.LastSeenUtc)
            .Take(100)
            .ToList();

        var results = users.Select(u => new PlayerModerationSummaryDto(
            u.Id,
            u.DisplayName,
            _roomManager.IsUserOnline(u.Id),
            u.IsMuted && (u.MutedUntilUtc is null || u.MutedUntilUtc > DateTimeOffset.UtcNow),
            u.IsBanned && (u.BannedUntilUtc is null || u.BannedUntilUtc > DateTimeOffset.UtcNow),
            u.LastSeenUtc)).ToList();

        return Ok(results);
    }

    [HttpPost("moderation")]
    public async Task<IActionResult> ApplyModerationAction(
        [FromBody] ModerationActionRequest request,
        CancellationToken cancellationToken = default)
    {
        var adminUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin";
        var expiresAt = request.Duration.HasValue ? DateTimeOffset.UtcNow.Add(request.Duration.Value) : (DateTimeOffset?)null;

        var account = await _db.Users.FindAsync([request.TargetUserId], cancellationToken);

        switch (request.ActionType)
        {
            case ModerationActionType.Warn:
            {
                var notification = new NotificationPayload(
                    NotificationType.ServerAnnouncement,
                    "Moderation Warning",
                    request.Reason,
                    request.RoomId,
                    DateTimeOffset.UtcNow);
                await _lobbyHub.Clients.User(request.TargetUserId).ReceiveNotificationAsync(notification);
                await _gameRoomHub.Clients.User(request.TargetUserId).ReceiveNotificationAsync(notification);
                break;
            }
            case ModerationActionType.Mute:
            {
                if (account is not null)
                {
                    account.IsMuted = true;
                    account.MutedUntilUtc = expiresAt;
                }
                break;
            }
            case ModerationActionType.Kick:
            {
                if (!string.IsNullOrWhiteSpace(request.RoomId))
                {
                    var updated = await _roomManager.KickPlayerAsync(request.RoomId, request.TargetUserId, cancellationToken);
                    if (updated is not null)
                    {
                        await _gameRoomHub.Clients.Group(GameRoomHub.RoomGroup(request.RoomId)).RoomStateUpdatedAsync(updated);
                    }
                    else
                    {
                        await _lobbyHub.Clients.All.RoomClosedAsync(request.RoomId);
                    }

                    await _adminHub.Clients.All.RoomListChangedAsync(_roomManager.GetAllRooms());
                }

                var notification = new NotificationPayload(
                    NotificationType.ServerAnnouncement,
                    "Removed from Room",
                    request.Reason,
                    request.RoomId,
                    DateTimeOffset.UtcNow);
                await _gameRoomHub.Clients.User(request.TargetUserId).ReceiveNotificationAsync(notification);
                break;
            }
            case ModerationActionType.Ban:
            {
                if (account is not null)
                {
                    account.IsBanned = true;
                    account.BannedUntilUtc = expiresAt;
                    account.BanReason = request.Reason;
                }

                if (!string.IsNullOrWhiteSpace(request.RoomId))
                {
                    var updated = await _roomManager.KickPlayerAsync(request.RoomId, request.TargetUserId, cancellationToken);
                    if (updated is not null)
                    {
                        await _gameRoomHub.Clients.Group(GameRoomHub.RoomGroup(request.RoomId)).RoomStateUpdatedAsync(updated);
                    }
                }
                break;
            }
            case ModerationActionType.Unban:
            {
                if (account is not null)
                {
                    account.IsBanned = false;
                    account.BannedUntilUtc = null;
                    account.BanReason = null;
                    account.IsMuted = false;
                    account.MutedUntilUtc = null;
                }
                break;
            }
        }

        _db.ModerationRecords.Add(new ModerationRecord
        {
            TargetUserId = request.TargetUserId,
            IssuedByUserId = adminUserId,
            ActionType = request.ActionType,
            Reason = request.Reason,
            RoomId = request.RoomId,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = expiresAt
        });

        await _db.SaveChangesAsync(cancellationToken);
        await _adminHub.Clients.All.MetricsUpdatedAsync(_roomManager.GetMetrics());

        return NoContent();
    }

    [HttpPost("broadcast")]
    public async Task<IActionResult> SendBroadcast([FromBody] AdminAnnouncementRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Message))
        {
            return BadRequest(new { error = "Title and Message are required." });
        }

        var payload = new NotificationPayload(
            NotificationType.ServerAnnouncement,
            request.Title.Trim(),
            request.Message.Trim(),
            null,
            DateTimeOffset.UtcNow);

        await _lobbyHub.Clients.All.ReceiveNotificationAsync(payload);
        await _gameRoomHub.Clients.All.ReceiveNotificationAsync(payload);

        return NoContent();
    }

    [HttpGet("logs")]
    public async Task<ActionResult<IReadOnlyList<ObservabilityLogDto>>> GetObservabilityLogs(
        [FromQuery] string? level = null,
        [FromQuery] string? roomId = null,
        [FromQuery] string? playerId = null,
        [FromQuery] string? correlationId = null,
        [FromQuery] int take = 100,
        CancellationToken cancellationToken = default)
    {
        var limit = Math.Clamp(take, 1, 500);
        var query = _db.ObservabilityLogs.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(level))
        {
            var trimmedLevel = level.Trim();
            query = query.Where(e => e.Level == trimmedLevel);
        }

        if (!string.IsNullOrWhiteSpace(roomId))
        {
            var trimmedRoomId = roomId.Trim();
            query = query.Where(e => e.RoomId == trimmedRoomId);
        }

        if (!string.IsNullOrWhiteSpace(playerId))
        {
            var trimmedPlayerId = playerId.Trim();
            query = query.Where(e => e.PlayerId == trimmedPlayerId);
        }

        if (!string.IsNullOrWhiteSpace(correlationId))
        {
            var trimmedCorrelationId = correlationId.Trim();
            query = query.Where(e => e.CorrelationId == trimmedCorrelationId);
        }

        var entries = await query
            .OrderByDescending(e => e.TimestampUtc)
            .ThenByDescending(e => e.Id)
            .Take(limit)
            .Select(e => new ObservabilityLogDto(
                e.Id,
                e.TimestampUtc,
                e.Level,
                e.Category,
                e.CorrelationId,
                e.RoomId,
                e.PlayerId,
                e.EventName,
                e.Message,
                e.PayloadJson,
                e.ExceptionDetails))
            .ToListAsync(cancellationToken);

        return Ok(entries);
    }
}
