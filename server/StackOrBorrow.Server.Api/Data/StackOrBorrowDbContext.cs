/*
 * File: StackOrBorrowDbContext.cs
 * Purpose: EF Core IdentityDbContext managing SQLite persistence for player accounts, match history, move logs, moderation records, and observability logs.
 * Structure:
 *   - DbSet properties for Matches, MoveLogs, ModerationRecords, and ObservabilityLogs
 *   - OnModelCreating configuration defining keys, column constraints, relationships, ISO-8601 UTC timestamp conversion, and indexes
 */
using System.Globalization;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StackOrBorrow.Server.Api.Data.Entities;

namespace StackOrBorrow.Server.Api.Data;

public class StackOrBorrowDbContext : IdentityDbContext<PlayerAccount>
{
    public StackOrBorrowDbContext(DbContextOptions<StackOrBorrowDbContext> options)
        : base(options)
    {
    }

    public DbSet<MatchRecord> Matches => Set<MatchRecord>();
    public DbSet<MoveLogEntry> MoveLogs => Set<MoveLogEntry>();
    public DbSet<ModerationRecord> ModerationRecords => Set<ModerationRecord>();
    public DbSet<ObservabilityLogEntry> ObservabilityLogs => Set<ObservabilityLogEntry>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<PlayerAccount>(entity =>
        {
            entity.Property(p => p.DisplayName).HasMaxLength(64).IsRequired();
            entity.Property(p => p.BanReason).HasMaxLength(512);
        });

        builder.Entity<MatchRecord>(entity =>
        {
            entity.HasKey(m => m.MatchId);
            entity.Property(m => m.MatchId).HasMaxLength(64);
            entity.Property(m => m.RoomId).HasMaxLength(64).IsRequired();
            entity.Property(m => m.RoomName).HasMaxLength(128).IsRequired();
            entity.HasIndex(m => m.RoomId);
            entity.HasIndex(m => m.StartedAtUtc);
        });

        builder.Entity<MoveLogEntry>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.MatchId).HasMaxLength(64).IsRequired();
            entity.Property(e => e.PlayerId).HasMaxLength(64).IsRequired();
            entity.Property(e => e.ActionType).HasMaxLength(64).IsRequired();
            entity.HasIndex(e => new { e.MatchId, e.TurnNumber });
            entity.HasOne(e => e.Match)
                .WithMany(m => m.Moves)
                .HasForeignKey(e => e.MatchId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ModerationRecord>(entity =>
        {
            entity.HasKey(r => r.Id);
            entity.Property(r => r.TargetUserId).HasMaxLength(64).IsRequired();
            entity.Property(r => r.IssuedByUserId).HasMaxLength(64).IsRequired();
            entity.Property(r => r.Reason).HasMaxLength(512).IsRequired();
            entity.Property(r => r.RoomId).HasMaxLength(64);
            entity.HasIndex(r => r.TargetUserId);
            entity.HasIndex(r => r.CreatedAtUtc);
        });

        builder.Entity<ObservabilityLogEntry>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.TimestampUtc)
                .HasConversion(
                    v => v.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
                    v => DateTimeOffset.Parse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
            entity.Property(e => e.Level).HasMaxLength(32).IsRequired();
            entity.Property(e => e.Category).HasMaxLength(256).IsRequired();
            entity.Property(e => e.CorrelationId).HasMaxLength(128);
            entity.Property(e => e.RoomId).HasMaxLength(64);
            entity.Property(e => e.PlayerId).HasMaxLength(64);
            entity.Property(e => e.EventName).HasMaxLength(128);
            entity.Property(e => e.Message).IsRequired();
            entity.HasIndex(e => e.TimestampUtc);
            entity.HasIndex(e => e.RoomId);
            entity.HasIndex(e => e.CorrelationId);
            entity.HasIndex(e => e.Level);
        });
    }
}
