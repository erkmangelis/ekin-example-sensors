using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Sensors.Api.Features.Readings;

/// <summary>Which table a chart reads.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SeriesSource>))]
public enum SeriesSource
{
    Raw,
    Minute,
    Hour,
}

/// <summary>How a chart of one range is answered: from which table, in steps of what size.</summary>
internal sealed record SeriesPlan(SeriesSource Source, TimeSpan Step)
{
    /// <summary>About this many points per chart, whatever the range.</summary>
    public const int TargetPoints = 300;

    /// <summary>Raw readings answer ranges up to this long: beyond it the minute table is as good and far smaller.</summary>
    public static readonly TimeSpan RawSpan = TimeSpan.FromHours(6);

    /// <summary>The minute table answers ranges up to this long.</summary>
    public static readonly TimeSpan MinuteSpan = TimeSpan.FromDays(7);

    /// <summary>
    /// Picks the finest table that still holds the start of the range and is not needlessly detailed for
    /// its length, then a step that gives about <see cref="TargetPoints"/> points. Pure, so it is unit tested.
    /// </summary>
    public static SeriesPlan For(DateTimeOffset from, DateTimeOffset to, DateTimeOffset now, ReadingsOptions retention)
    {
        var span = to - from;
        var source = span <= RawSpan && from >= now.AddDays(-retention.RawRetentionDays) ? SeriesSource.Raw
            : span <= MinuteSpan && from >= now.AddDays(-retention.MinuteRetentionDays) ? SeriesSource.Minute
            : SeriesSource.Hour;
        var smallest = source switch
        {
            SeriesSource.Raw => TimeSpan.FromSeconds(1),
            SeriesSource.Minute => TimeSpan.FromMinutes(1),
            _ => TimeSpan.FromHours(1),
        };
        var wanted = TimeSpan.FromTicks(span.Ticks / TargetPoints);
        // Whole multiples of the table's own slice, so a step never splits a summary row.
        var step = TimeSpan.FromTicks(Math.Max(1, (long)Math.Ceiling((double)wanted.Ticks / smallest.Ticks)) * smallest.Ticks);
        return new SeriesPlan(source, step);
    }
}

/// <summary>One step of a chart.</summary>
public sealed record SeriesPoint(DateTimeOffset Time, double Average, double Minimum, double Maximum, long Count);

public sealed record SeriesResponse(Guid DeviceId, string Metric, DateTimeOffset From, DateTimeOffset To, SeriesSource Source, int StepSeconds, IReadOnlyList<SeriesPoint> Points);

/// <summary>Reads a chart's points with the plan from <see cref="SeriesPlan.For"/>.</summary>
internal static class SeriesQuery
{
    public static Task<List<SeriesPoint>> ReadAsync(ReadingsDbContext db, Guid deviceId, string metric, DateTimeOffset from, DateTimeOffset to, SeriesPlan plan, CancellationToken cancellationToken)
    {
        var step = plan.Step;
        // time_bucket groups rows into fixed slices; summaries are combined weighted by their counts.
        // Hand-written SQL, because EF Core cannot express time_bucket. Every value is a parameter.
        return plan.Source switch
        {
            SeriesSource.Raw => db.Database.SqlQuery<SeriesPoint>(
                $"""
                SELECT time_bucket({step}, "Time") AS "Time", avg("Value") AS "Average", min("Value") AS "Minimum", max("Value") AS "Maximum", count(*) AS "Count"
                FROM "Readings"
                WHERE "DeviceId" = {deviceId} AND "Metric" = {metric} AND "Time" >= {from} AND "Time" < {to}
                GROUP BY 1 ORDER BY 1
                """).ToListAsync(cancellationToken),
            SeriesSource.Minute => db.Database.SqlQuery<SeriesPoint>(
                $"""
                SELECT time_bucket({step}, "Bucket") AS "Time", sum("Average" * "Count") / sum("Count") AS "Average", min("Minimum") AS "Minimum", max("Maximum") AS "Maximum", sum("Count")::bigint AS "Count"
                FROM "ReadingsPerMinute"
                WHERE "DeviceId" = {deviceId} AND "Metric" = {metric} AND "Bucket" >= {from} AND "Bucket" < {to}
                GROUP BY 1 ORDER BY 1
                """).ToListAsync(cancellationToken),
            _ => db.Database.SqlQuery<SeriesPoint>(
                $"""
                SELECT time_bucket({step}, "Bucket") AS "Time", sum("Average" * "Count") / sum("Count") AS "Average", min("Minimum") AS "Minimum", max("Maximum") AS "Maximum", sum("Count")::bigint AS "Count"
                FROM "ReadingsPerHour"
                WHERE "DeviceId" = {deviceId} AND "Metric" = {metric} AND "Bucket" >= {from} AND "Bucket" < {to}
                GROUP BY 1 ORDER BY 1
                """).ToListAsync(cancellationToken),
        };
    }

    /// <summary>The newest value of each metric of each device, from the raw readings of the last day.</summary>
    public static async Task<Dictionary<Guid, List<LatestValue>>> LatestAsync(ReadingsDbContext db, DateTimeOffset since, CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQuery<LatestRow>(
            $"""
            SELECT DISTINCT ON ("DeviceId", "Metric") "DeviceId", "Metric", "Time", "Value"
            FROM "Readings"
            WHERE "Time" >= {since}
            ORDER BY "DeviceId", "Metric", "Time" DESC
            """).ToListAsync(cancellationToken);
        return rows.GroupBy(row => row.DeviceId).ToDictionary(group => group.Key, group => group.Select(row => new LatestValue(row.Metric, row.Time, row.Value)).ToList());
    }

    private sealed record LatestRow(Guid DeviceId, string Metric, DateTimeOffset Time, double Value);
}
