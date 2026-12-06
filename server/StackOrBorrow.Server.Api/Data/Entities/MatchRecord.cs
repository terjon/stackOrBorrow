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
