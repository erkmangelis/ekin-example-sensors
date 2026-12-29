using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Sensors.Api.Features.Readings;

/// <summary>
/// One measurement from one device at one moment: a temperature, a humidity, a power draw. Rows only
/// ever arrive and, once old, leave a chunk at a time: they are never updated, so they carry no audit
/// columns, version or soft delete.
/// </summary>
internal sealed class Reading
{
    public Guid DeviceId { get; init; }

    /// <summary>The metric's name, one of the device's <see cref="DeviceMetric"/> names.</summary>
    public required string Metric { get; init; }

    /// <summary>When it was measured, by the device's clock: the hypertable's time column.</summary>
    public DateTimeOffset Time { get; init; }

    public double Value { get; init; }
}

/// <summary>
/// A summary of a device metric's readings over one fixed slice of time. Two tables hold them: one
/// row per minute (<see cref="ReadingsDbContext.MinuteTable"/>) and one per hour
/// (<see cref="ReadingsDbContext.HourTable"/>). Charts of long ranges read these instead of raw rows.
/// </summary>
internal sealed class ReadingRollup
{
    public Guid DeviceId { get; init; }

    public required string Metric { get; init; }

    /// <summary>The start of the slice.</summary>
    public DateTimeOffset Bucket { get; init; }

    public double Average { get; init; }

    public double Minimum { get; init; }

    public double Maximum { get; init; }

    public long Count { get; init; }
}

/// <summary>How far each rollup has got: everything before <see cref="UpTo"/> has been summarised once.</summary>
internal sealed class RollupProgress
{
    public required string Name { get; init; }

    public DateTimeOffset UpTo { get; set; }
}

/// <summary>Readings settings, bound from the <c>Readings</c> section.</summary>
internal sealed class ReadingsOptions
{
    public const string SectionName = "Readings";

    /// <summary>Raw readings are kept this long, then dropped a whole chunk at a time.</summary>
    [Range(1, 365)]
    public int RawRetentionDays { get; set; } = 3;

    /// <summary>One-minute summaries are kept this long.</summary>
    [Range(1, 3650)]
    public int MinuteRetentionDays { get; set; } = 31;

    /// <summary>Hourly summaries are kept this long.</summary>
    [Range(1, 36_500)]
    public int HourRetentionDays { get; set; } = 400;

    [Range(1, 1440)]
    public int RetentionIntervalMinutes { get; set; } = 60;

    /// <summary>
    /// Each rollup run summarises again this far behind where the last one stopped, so a reading that
    /// arrives a little late (a device on a slow link) still lands in its minute.
    /// </summary>
    [Range(0, 1440)]
    public int LateArrivalMinutes { get; set; } = 5;

    /// <summary>A device may send readings stamped at most this far ahead of the server's clock.</summary>
    [Range(0, 60)]
    public int MaxClockAheadMinutes { get; set; } = 5;

    /// <summary>Batches one device may send per minute; more answer 429 for that device alone.</summary>
    [Range(1, 100_000)]
    public int DeviceBatchesPerMinute { get; set; } = 120;
}

/// <summary>
/// Readings and their rollups, in TimescaleDB hypertables. A context of its own, with its own migrations
/// (see <see cref="ModuleDatabase"/>), whose migrations turn the tables into hypertables.
/// </summary>
internal sealed class ReadingsDbContext(DbContextOptions<ReadingsDbContext> options) : DbContext(options)
{
    public const string HistoryTable = "__EFMigrationsHistory_Readings";
    public const string RawTable = "Readings";
    public const string MinuteTable = "ReadingsPerMinute";
    public const string HourTable = "ReadingsPerHour";

    public DbSet<Reading> Readings => Set<Reading>();

    public DbSet<RollupProgress> RollupProgress => Set<RollupProgress>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Migrations run CREATE EXTENSION timescaledb; the database image must ship it preloaded.
        modelBuilder.HasPostgresExtension("timescaledb");
        modelBuilder.Entity<Reading>(reading =>
        {
            reading.ToTable(RawTable);
            reading.Property(item => item.Metric).HasMaxLength(DeviceMetric.NameMaxLength);
            // A hypertable's unique keys must include its time column. The key also makes a repeated
            // reading (same device, metric and moment) a duplicate that ingestion skips.
            reading.HasKey(item => new { item.DeviceId, item.Metric, item.Time });
        });

        // The same shape in two tables, as shared-type entities.
        foreach (var table in new[] { MinuteTable, HourTable })
        {
            modelBuilder.SharedTypeEntity<ReadingRollup>(table, rollup =>
            {
                rollup.ToTable(table);
                rollup.Property(item => item.Metric).HasMaxLength(DeviceMetric.NameMaxLength);
                rollup.HasKey(item => new { item.DeviceId, item.Metric, item.Bucket });
            });
        }

        modelBuilder.Entity<RollupProgress>(progress =>
        {
            progress.HasKey(item => item.Name);
            progress.Property(item => item.Name).HasMaxLength(50);
        });
    }
}

internal sealed class ReadingsDbContextFactory()
    : ModuleDbContextFactory<ReadingsDbContext>(ReadingsDbContext.HistoryTable, options => new ReadingsDbContext(options));
