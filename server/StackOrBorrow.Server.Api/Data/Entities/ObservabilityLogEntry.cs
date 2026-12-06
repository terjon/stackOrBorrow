/*
 * File: ObservabilityLogEntry.cs
 * Purpose: EF Core entity representing a structured server observability log row stored in SQLite.
 * Structure:
 *   - Timestamp, severity level, logger category, correlation/room/player identifiers, event name, message, payload JSON, and exception details
 */
namespace StackOrBorrow.Server.Api.Data.Entities;

public sealed class ObservabilityLogEntry
{
    public long Id { get; set; }
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public string Level { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string? CorrelationId { get; set; }
    public string? RoomId { get; set; }
    public string? PlayerId { get; set; }
    public string? EventName { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? PayloadJson { get; set; }
    public string? ExceptionDetails { get; set; }
}
