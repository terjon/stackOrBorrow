/*
 * File: ISqliteObservabilitySink.cs
 * Purpose: Abstraction for buffering and flushing structured observability log entries to SQLite.
 * Structure:
 *   - ISqliteObservabilitySink interface declaring Enqueue and FlushAsync
 */
using StackOrBorrow.Server.Api.Data.Entities;

namespace StackOrBorrow.Server.Api.Observability;

public interface ISqliteObservabilitySink
{
    void Enqueue(ObservabilityLogEntry entry);
    Task FlushAsync(CancellationToken ct = default);
}
