/*
 * File: SqliteLoggerProvider.cs
 * Purpose: Microsoft.Extensions.Logging provider that forwards filtered server logs into the SQLite observability sink.
 * Structure:
 *   - SqliteLoggerProvider factory implementing ILoggerProvider
 *   - Nested SqliteLogger filtering by category/level and enqueuing ObservabilityLogEntry records with correlation IDs
 */
using System.Diagnostics;
using StackOrBorrow.Server.Api.Data.Entities;

namespace StackOrBorrow.Server.Api.Observability;

public sealed class SqliteLoggerProvider : ILoggerProvider
{
    private readonly ISqliteObservabilitySink _sink;

    public SqliteLoggerProvider(ISqliteObservabilitySink sink)
    {
        _sink = sink;
    }

    public ILogger CreateLogger(string categoryName) => new SqliteLogger(categoryName, _sink);

    public void Dispose()
    {
    }

    private sealed class SqliteLogger : ILogger
    {
        private readonly string _categoryName;
        private readonly ISqliteObservabilitySink _sink;

        public SqliteLogger(string categoryName, ISqliteObservabilitySink sink)
        {
            _categoryName = categoryName;
            _sink = sink;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel)
        {
            if (logLevel == LogLevel.None)
            {
                return false;
            }

            if (_categoryName.StartsWith("StackOrBorrow.Server.Api.Observability", StringComparison.Ordinal))
            {
                return false;
            }

            if (logLevel >= LogLevel.Warning)
            {
                return true;
            }

            return logLevel >= LogLevel.Information
                && _categoryName.StartsWith("StackOrBorrow.", StringComparison.Ordinal);
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var message = formatter(state, exception);
            if (string.IsNullOrEmpty(message) && exception is null)
            {
                return;
            }

            _sink.Enqueue(new ObservabilityLogEntry
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Level = logLevel.ToString(),
                Category = _categoryName,
                CorrelationId = Activity.Current?.Id,
                EventName = string.IsNullOrWhiteSpace(eventId.Name) ? null : eventId.Name,
                Message = message,
                ExceptionDetails = exception?.ToString()
            });
        }
    }
}
