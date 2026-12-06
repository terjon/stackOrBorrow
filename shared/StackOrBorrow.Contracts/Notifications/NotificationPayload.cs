/*
 * File: NotificationPayload.cs
 * Purpose: Defines notification categories and payload contracts pushed to clients for turn alerts, piracy events, invites, and announcements.
 * Structure:
 *   - NotificationType: Enum of gameplay, room, and server-wide notification kinds
 *   - NotificationPayload: Immutable record carrying notification type, title, message, optional room ID, and timestamp
 */
namespace StackOrBorrow.Contracts.Notifications;

public enum NotificationType
{
    TurnStarted = 0,
    SectorPirated = 1,
    ExtraTurnGranted = 2,
    RoomInvite = 3,
    ServerAnnouncement = 4,
    MatchCompleted = 5
}

public sealed record NotificationPayload(
    NotificationType Type,
    string Title,
    string Message,
    string? RoomId = null,
    DateTimeOffset? TimestampUtc = null);
