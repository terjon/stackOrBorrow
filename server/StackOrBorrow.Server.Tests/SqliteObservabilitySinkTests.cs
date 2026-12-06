/*
 * File: SqliteObservabilitySinkTests.cs
 * Purpose: Integration-style unit tests verifying SqliteObservabilitySink batch persistence and SqliteLoggerProvider filtering against in-memory SQLite.
 * Structure:
 *   - Enqueue/FlushAsync persistence and room/correlation/level query tests
 *   - SqliteLoggerProvider category/level filtering, recursion guard, and Activity correlation ID capture tests
 */
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackOrBorrow.Server.Api.Data;
using StackOrBorrow.Server.Api.Data.Entities;
using StackOrBorrow.Server.Api.Observability;
using Xunit;

namespace StackOrBorrow.Server.Tests;

public sealed class SqliteObservabilitySinkTests
{
    private static async Task<(SqliteConnection Connection, ServiceProvider Provider)> CreateSqliteTestHostAsync()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var services = new ServiceCollection();
        services.AddDbContext<StackOrBorrowDbContext>(options => options.UseSqlite(connection));
        services.AddSingleton<ISqliteObservabilitySink, SqliteObservabilitySink>();

        var provider = services.BuildServiceProvider();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();
            await db.Database.EnsureCreatedAsync();
        }

        return (connection, provider);
    }

    [Fact]
    public async Task EnqueueAndFlush_PersistsLogsToSqlite_AndSupportsFilteringByRoomCorrelationAndLevel()
    {
        var (connection, provider) = await CreateSqliteTestHostAsync();
        await using var _ = connection;
        await using var __ = provider;

        var sink = provider.GetRequiredService<ISqliteObservabilitySink>();
        var baseTime = DateTimeOffset.UtcNow;

        sink.Enqueue(new ObservabilityLogEntry
        {
            TimestampUtc = baseTime.AddSeconds(-2),
            Level = "Information",
            Category = "StackOrBorrow.Server.Api.Services.RoomManagerService",
            CorrelationId = "corr-alpha",
            RoomId = "room-1",
            PlayerId = "p1",
            EventName = "RoomCreated",
            Message = "Room 1 created.",
            PayloadJson = "{\"edition\":\"Standard105\"}"
        });

        sink.Enqueue(new ObservabilityLogEntry
        {
            TimestampUtc = baseTime.AddSeconds(-1),
            Level = "Warning",
            Category = "StackOrBorrow.Server.Api.Services.RoomManagerService",
            CorrelationId = "corr-beta",
            RoomId = "room-1",
            PlayerId = "p2",
            EventName = "ActionValidationFailed",
            Message = "Out-of-turn maneuver rejected."
        });

        sink.Enqueue(new ObservabilityLogEntry
        {
            TimestampUtc = baseTime,
            Level = "Error",
            Category = "StackOrBorrow.Server.Api.Hubs.GameRoomHub",
            CorrelationId = "corr-gamma",
            RoomId = "room-2",
            PlayerId = "p3",
            EventName = "UnhandledHubError",
            Message = "Simulated failure",
            ExceptionDetails = "System.InvalidOperationException: Boom"
        });

        await sink.FlushAsync();

        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();

        var allOrdered = await db.ObservabilityLogs
            .OrderByDescending(e => e.TimestampUtc)
            .ToListAsync();
        Assert.Equal(3, allOrdered.Count);
        Assert.Equal("corr-gamma", allOrdered[0].CorrelationId);
        Assert.Equal("corr-beta", allOrdered[1].CorrelationId);
        Assert.Equal("corr-alpha", allOrdered[2].CorrelationId);

        var byRoom = await db.ObservabilityLogs.Where(e => e.RoomId == "room-1").ToListAsync();
        Assert.Equal(2, byRoom.Count);

        var byCorrelation = await db.ObservabilityLogs.Where(e => e.CorrelationId == "corr-beta").SingleAsync();
        Assert.Equal("Warning", byCorrelation.Level);
        Assert.Equal("p2", byCorrelation.PlayerId);

        var byLevel = await db.ObservabilityLogs.Where(e => e.Level == "Error").SingleAsync();
        Assert.Equal("room-2", byLevel.RoomId);
        Assert.Contains("InvalidOperationException", byLevel.ExceptionDetails);
    }

    [Fact]
    public async Task SqliteLoggerProvider_CapturesStackOrBorrowInfoAndExternalWarnings_WithActivityCorrelationId()
    {
        var (connection, provider) = await CreateSqliteTestHostAsync();
        await using var _ = connection;
        await using var __ = provider;

        var sink = provider.GetRequiredService<ISqliteObservabilitySink>();
        using var loggerProvider = new SqliteLoggerProvider(sink);

        var appLogger = loggerProvider.CreateLogger("StackOrBorrow.Server.Api.Services.GameService");
        var externalLogger = loggerProvider.CreateLogger("Microsoft.AspNetCore.Hosting");
        var observabilityLogger = loggerProvider.CreateLogger("StackOrBorrow.Server.Api.Observability.SqliteObservabilitySink");

        using var activity = new Activity("TestManeuver");
        activity.Start();
        var expectedCorrelationId = activity.Id;

        // Should be captured (Information under StackOrBorrow.*)
        appLogger.LogInformation(new EventId(100, "TelemetryPulse"), "Telemetry pulse recorded for sector {Sector}", "Orion");

        // Should NOT be captured (Debug is below Information)
        appLogger.LogDebug("Verbose debug trace");

        // Should NOT be captured (Information outside StackOrBorrow.*)
        externalLogger.LogInformation("Routine framework info");

        // Should be captured (Warning+ outside StackOrBorrow.*)
        externalLogger.LogWarning("External warning detected");

        // Should be captured with ExceptionDetails
        var ex = new InvalidOperationException("Warp drive unstable");
        appLogger.LogError(new EventId(500, "WarpFault"), ex, "Failed to process warp jump");

        // Should NOT be captured (Observability namespace excluded to prevent recursion)
        observabilityLogger.LogWarning("Self-diagnostic warning");

        activity.Stop();

        await sink.FlushAsync();

        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();
        var logs = await db.ObservabilityLogs.OrderBy(e => e.Id).ToListAsync();

        Assert.Equal(3, logs.Count);

        Assert.Equal("Information", logs[0].Level);
        Assert.Equal("StackOrBorrow.Server.Api.Services.GameService", logs[0].Category);
        Assert.Equal("TelemetryPulse", logs[0].EventName);
        Assert.Equal(expectedCorrelationId, logs[0].CorrelationId);
        Assert.Contains("Orion", logs[0].Message);

        Assert.Equal("Warning", logs[1].Level);
        Assert.Equal("Microsoft.AspNetCore.Hosting", logs[1].Category);
        Assert.Equal(expectedCorrelationId, logs[1].CorrelationId);
        Assert.Equal("External warning detected", logs[1].Message);

        Assert.Equal("Error", logs[2].Level);
        Assert.Equal("WarpFault", logs[2].EventName);
        Assert.Equal(expectedCorrelationId, logs[2].CorrelationId);
        Assert.Contains("Warp drive unstable", logs[2].ExceptionDetails);
    }
}
