/*
 * File: SqliteObservabilitySink.cs
 * Purpose: Bounded-channel observability sink and background writer service that batch-persists structured logs into SQLite without blocking gameplay.
 * Structure:
 *   - SqliteObservabilitySink managing a bounded Channel<ObservabilityLogEntry> and synchronized batched EF Core flushes
 *   - SqliteObservabilityWriterService BackgroundService periodically flushing buffered logs and performing a best-effort shutdown flush
 */
using System.Threading.Channels;
using StackOrBorrow.Server.Api.Data;
using StackOrBorrow.Server.Api.Data.Entities;

namespace StackOrBorrow.Server.Api.Observability;

public sealed class SqliteObservabilitySink : ISqliteObservabilitySink, IDisposable
{
    private const int DefaultCapacity = 10_000;
    private const int MaxBatchSize = 50;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly Channel<ObservabilityLogEntry> _channel;
    private readonly SemaphoreSlim _flushLock = new(1, 1);

    public SqliteObservabilitySink(IServiceScopeFactory scopeFactory, int capacity = DefaultCapacity)
    {
        _scopeFactory = scopeFactory;
        _channel = Channel.CreateBounded<ObservabilityLogEntry>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
    }

    public void Enqueue(ObservabilityLogEntry entry)
    {
        _channel.Writer.TryWrite(entry);
    }

    public async Task FlushAsync(CancellationToken ct = default)
    {
        await _flushLock.WaitAsync(ct);
        try
        {
            while (true)
            {
                var batch = new List<ObservabilityLogEntry>(MaxBatchSize);
                while (batch.Count < MaxBatchSize && _channel.Reader.TryRead(out var entry))
                {
                    batch.Add(entry);
                }

                if (batch.Count == 0)
                {
                    break;
                }

                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();
                db.ObservabilityLogs.AddRange(batch);
                await db.SaveChangesAsync(ct);
            }
        }
        finally
        {
            _flushLock.Release();
        }
    }

    public void Dispose()
    {
        _channel.Writer.TryComplete();
        _flushLock.Dispose();
    }
}

public sealed class SqliteObservabilityWriterService : BackgroundService
{
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(1);

    private readonly ISqliteObservabilitySink _sink;

    public SqliteObservabilityWriterService(ISqliteObservabilitySink sink)
    {
        _sink = sink;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(FlushInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await _sink.FlushAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // Swallow persistence failures in background flush so gameplay is never disrupted.
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown
        }
        finally
        {
            try
            {
                await _sink.FlushAsync(CancellationToken.None);
            }
            catch
            {
                // Best-effort flush during shutdown
            }
        }
    }
}
