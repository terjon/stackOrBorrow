/*
 * File: AdminDtos.cs
 * Purpose: Defines shared administrative, moderation, telemetry metrics, and observability log DTOs for Stack Or Borrow.
 * Structure:
 *   - ServerMetricsDto: Snapshot of active rooms, players, matches, and server uptime
 *   - AdminAnnouncementRequest: Broadcast announcement payload with optional client attention flash
 *   - ModerationActionType & ModerationActionRequest: Moderation action taxonomy and request contract
 *   - PlayerModerationSummaryDto: Per-player online, mute, and ban status summary
 *   - ObservabilityLogDto: Structured log entry contract for administrative diagnostics
 */
namespace StackOrBorrow.Contracts.Admin;

public sealed record ServerMetricsDto(
    int ActiveRoomCount,
    int ConnectedPlayerCount,
    int ActiveMatchCount,
    TimeSpan Uptime,
    DateTimeOffset CapturedAtUtc);

public sealed record AdminAnnouncementRequest(
    string Title,
    string Message,
    bool FlashClientAttention = true);

public enum ModerationActionType
{
    Warn = 0,
    Mute = 1,
    Kick = 2,
    Ban = 3,
    Unban = 4
}

public sealed record ModerationActionRequest(
    string TargetUserId,
    ModerationActionType ActionType,
    string Reason,
    string? RoomId = null,
    TimeSpan? Duration = null);

public sealed record PlayerModerationSummaryDto(
    string UserId,
    string DisplayName,
    bool IsOnline,
    bool IsMuted,
    bool IsBanned,
    DateTimeOffset? LastSeenUtc);

public sealed record ObservabilityLogDto(
    long Id,
    DateTimeOffset TimestampUtc,
    string Level,
    string Category,
    string? CorrelationId,
    string? RoomId,
    string? PlayerId,
    string? EventName,
    string Message,
    string? PayloadJson,
    string? ExceptionDetails);
