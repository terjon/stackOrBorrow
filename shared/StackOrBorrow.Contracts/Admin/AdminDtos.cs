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
