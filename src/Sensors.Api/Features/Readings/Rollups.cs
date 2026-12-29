using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Sensors.Api.Features.Readings;

/// <summary>
/// Summarises raw readings into one row per minute, and minutes into one row per hour, so long charts
/// stay fast after the raw rows are gone. TimescaleDB's continuous aggregates would do this inside the
/// database, but they are under the Timescale License; this uses only Apache-2 functions.
/// </summary>
/// <remarks>
/// Each run starts <see cref="ReadingsOptions.LateArrivalMinutes"/> before where the last stopped and
/// writes with <c>ON CONFLICT DO UPDATE</c>, so running twice, or a reading that arrives a few
/// minutes late, gives the same rows. Only one instance runs it at a time (a distributed lock).
/// </remarks>
internal sealed partial class ReadingRollupJob(
    MonitoringScopes scopes,
    IDistributedLock locks,
    IOptions<ReadingsOptions> options,
    TimeProvider time,
    ILogger<ReadingRollupJob> logger) : IRecurringJob
{
    public const string Name = "readings-rollup";
    public const string Cron = "* * * * *";
    private const string MinuteProgress = "minute";
    private const string HourProgress = "hour";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var held = await locks.TryAcquireAsync(Name, cancellationToken);
        if (held is null)
        {
            LogSkipped(logger);
            return;
        }

        await scopes.RunInEachAsync((services, token) => RollUpAsync(services.GetRequiredService<ReadingsDbContext>(), token), cancellationToken);
    }

    /// <summary>Brings both tables up to the last whole minute (and hour). Safe to run again at any time.</summary>
    internal async Task RollUpAsync(ReadingsDbContext db, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var late = TimeSpan.FromMinutes(options.Value.LateArrivalMinutes);
        var minuteEnd = Floor(now, TimeSpan.FromMinutes(1));
        var hourEnd = Floor(now, TimeSpan.FromHours(1));
        var oldest = now.AddDays(-options.Value.RawRetentionDays);

        var minuteFrom = await StartAsync(db, MinuteProgress, oldest, cancellationToken) - late;
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "ReadingsPerMinute" ("DeviceId", "Metric", "Bucket", "Average", "Minimum", "Maximum", "Count")
            SELECT "DeviceId", "Metric", time_bucket(INTERVAL '1 minute', "Time"), avg("Value"), min("Value"), max("Value"), count(*)
            FROM "Readings"
            WHERE "Time" >= {minuteFrom} AND "Time" < {minuteEnd}
            GROUP BY 1, 2, 3
            ON CONFLICT ("DeviceId", "Metric", "Bucket") DO UPDATE
            SET "Average" = excluded."Average", "Minimum" = excluded."Minimum", "Maximum" = excluded."Maximum", "Count" = excluded."Count"
            """,
            cancellationToken);
        await SaveProgressAsync(db, MinuteProgress, minuteEnd, cancellationToken);

        // Hours are made from minutes, and start an hour back so a late minute still reaches its hour.
        var hourFrom = Floor(await StartAsync(db, HourProgress, oldest, cancellationToken) - late, TimeSpan.FromHours(1));
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "ReadingsPerHour" ("DeviceId", "Metric", "Bucket", "Average", "Minimum", "Maximum", "Count")
            SELECT "DeviceId", "Metric", time_bucket(INTERVAL '1 hour', "Bucket"), sum("Average" * "Count") / sum("Count"), min("Minimum"), max("Maximum"), sum("Count")
            FROM "ReadingsPerMinute"
            WHERE "Bucket" >= {hourFrom} AND "Bucket" < {hourEnd}
            GROUP BY 1, 2, 3
            ON CONFLICT ("DeviceId", "Metric", "Bucket") DO UPDATE
            SET "Average" = excluded."Average", "Minimum" = excluded."Minimum", "Maximum" = excluded."Maximum", "Count" = excluded."Count"
            """,
            cancellationToken);
        await SaveProgressAsync(db, HourProgress, hourEnd, cancellationToken);
    }

    private static DateTimeOffset Floor(DateTimeOffset value, TimeSpan slice) => new(value.UtcTicks - (value.UtcTicks % slice.Ticks), TimeSpan.Zero);

    private static async Task<DateTimeOffset> StartAsync(ReadingsDbContext db, string name, DateTimeOffset oldest, CancellationToken cancellationToken)
    {
        var upTo = await db.RollupProgress.Where(progress => progress.Name == name).Select(progress => (DateTimeOffset?)progress.UpTo).FirstOrDefaultAsync(cancellationToken);
        return upTo is { } value && value > oldest ? value : oldest;
    }

    private static Task<int> SaveProgressAsync(ReadingsDbContext db, string name, DateTimeOffset upTo, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "RollupProgress" ("Name", "UpTo") VALUES ({name}, {upTo})
            ON CONFLICT ("Name") DO UPDATE SET "UpTo" = GREATEST("RollupProgress"."UpTo", excluded."UpTo")
            """,
            cancellationToken);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Readings rollup skipped: another instance is running it")]
    private static partial void LogSkipped(ILogger logger);
}

/// <summary>
/// Drops raw readings and both summaries once they are older than their retention, with TimescaleDB's
/// drop_chunks: whole chunks go at once, which is far cheaper than DELETE (no dead rows, no vacuum).
/// TimescaleDB's own retention policies are a Timescale License feature; this loop uses only the
/// Apache-2 function, and is safe to run on every instance.
/// </summary>
internal sealed class ReadingsRetentionLoop(IServiceScopeFactory scopes, IOptions<ReadingsOptions> options, TimeProvider time, ILogger<ReadingsRetentionLoop> logger)
    : ScopedBackgroundLoop(scopes, time, logger)
{
    private readonly TimeProvider _time = time;

    protected override string Name => "readings retention";

    protected override TimeSpan Interval => TimeSpan.FromMinutes(options.Value.RetentionIntervalMinutes);

    protected override Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<MonitoringScopes>().RunInEachAsync((inner, token) => DropExpiredAsync(inner.GetRequiredService<ReadingsDbContext>(), token), cancellationToken);

    /// <summary>Drops every chunk whose rows are all older than their table's retention.</summary>
    internal async Task DropExpiredAsync(ReadingsDbContext db, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var settings = options.Value;
        // drop_chunks answers the names of the chunks it dropped; nothing here needs them. Table names are constants.
        await db.Database.SqlQuery<string>($"""SELECT drop_chunks('"Readings"', older_than => {now.AddDays(-settings.RawRetentionDays)})::text AS "Value" """).ToListAsync(cancellationToken);
        await db.Database.SqlQuery<string>($"""SELECT drop_chunks('"ReadingsPerMinute"', older_than => {now.AddDays(-settings.MinuteRetentionDays)})::text AS "Value" """).ToListAsync(cancellationToken);
        await db.Database.SqlQuery<string>($"""SELECT drop_chunks('"ReadingsPerHour"', older_than => {now.AddDays(-settings.HourRetentionDays)})::text AS "Value" """).ToListAsync(cancellationToken);
    }
}

/// <summary>
/// Runs scheduled work against every database the app serves. A real deployment has one, so the work
/// runs once in a fresh scope; the demo replaces this to run it in each visitor's copy.
/// </summary>
internal class MonitoringScopes(IServiceScopeFactory scopes)
{
    public virtual async Task RunInEachAsync(Func<IServiceProvider, CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await work(scope.ServiceProvider, cancellationToken);
    }
}
