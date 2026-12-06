/*
 * File: ModerationRecord.cs
 * Purpose: EF Core audit entity recording administrative moderation actions taken against players.
 * Structure:
 *   - Target/issuer identifiers, ModerationActionType, reason, optional RoomId, and creation/expiration timestamps
 */
using StackOrBorrow.Contracts.Admin;

namespace StackOrBorrow.Server.Api.Data.Entities;

public class ModerationRecord
{
    public long Id { get; set; }
    public string TargetUserId { get; set; } = string.Empty;
    public string IssuedByUserId { get; set; } = string.Empty;
    public ModerationActionType ActionType { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string? RoomId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ExpiresAtUtc { get; set; }
}
