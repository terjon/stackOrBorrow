/*
 * File: MatchRecord.cs
 * Purpose: EF Core entity representing a persisted Stack Or Borrow match record in SQLite.
 * Structure:
 *   - Match metadata properties (MatchId, RoomId, RoomName, timestamps, winner, turn count)
 *   - Serialized participant/final-state JSON payloads and navigation collection to MoveLogEntry
 */
namespace StackOrBorrow.Server.Api.Data.Entities;

public class MatchRecord
{
    public string MatchId { get; set; } = Guid.NewGuid().ToString("N");
    public string RoomId { get; set; } = string.Empty;
    public string RoomName { get; set; } = string.Empty;
    public DateTimeOffset StartedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public string? WinnerPlayerId { get; set; }
    public int TotalTurns { get; set; }
    public string ParticipantsJson { get; set; } = "[]";
    public string? FinalStateJson { get; set; }

    public ICollection<MoveLogEntry> Moves { get; set; } = new List<MoveLogEntry>();
}
