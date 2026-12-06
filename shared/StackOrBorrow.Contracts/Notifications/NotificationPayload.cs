namespace StackOrBorrow.Contracts.Notifications;

public enum NotificationType
{
    TurnStarted = 0,
    StackBorrowed = 1,
    RoomInvite = 2,
    ServerAnnouncement = 3,
    MatchCompleted = 4
}

public sealed record NotificationPayload(
    NotificationType Type,
    string Title,
    string Message,
    string? RoomId = null,
    DateTimeOffset? TimestampUtc = null);
