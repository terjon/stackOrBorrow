/*
 * File: MoveLogEntry.cs
 * Purpose: EF Core entity storing an individual turn action and resulting domain events for a persisted match.
 * Structure:
 *   - Turn metadata (MatchId, TurnNumber, PlayerId, ActionType, OccurredAtUtc)
 *   - JSON payload columns for the action and emitted events, plus MatchRecord navigation property
 */
namespace StackOrBorrow.Server.Api.Data.Entities;

public class MoveLogEntry
{
    public long Id { get; set; }
    public string MatchId { get; set; } = string.Empty;
    public int TurnNumber { get; set; }
    public string PlayerId { get; set; } = string.Empty;
    public string ActionType { get; set; } = string.Empty;
    public string ActionPayloadJson { get; set; } = "{}";
    public string EventsPayloadJson { get; set; } = "[]";
    public DateTimeOffset OccurredAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public MatchRecord? Match { get; set; }
}
