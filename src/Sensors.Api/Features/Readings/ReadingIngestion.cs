using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Options;

namespace Sensors.Api.Features.Readings;

public sealed record ReadingInput
{
    [Required]
    [StringLength(DeviceMetric.NameMaxLength, MinimumLength = 1)]
    public string Metric { get; init; } = "";

    /// <summary>When it was measured, by the device's clock, with an offset (UTC is best).</summary>
    [Required]
    public DateTimeOffset? Time { get; init; }

    [Required]
    public double? Value { get; init; }
}

/// <summary>A batch of readings from one device: one reading, or what it buffered while offline.</summary>
public sealed record IngestRequest
{
    public const int MaxReadings = 500;

    [Required]
    [MinLength(1)]
    [MaxLength(MaxReadings)]
    public IReadOnlyList<ReadingInput> Readings { get; init; } = [];
}

/// <summary>Why a reading in a batch was not stored.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RejectedReason>))]
public enum RejectedReason
{
    /// <summary>The device does not have a metric with that name.</summary>
    UnknownMetric,

    /// <summary>Stamped further ahead of the server's clock than <c>Readings:MaxClockAheadMinutes</c>.</summary>
    InFuture,

    /// <summary>Older than raw readings are kept, so it would be dropped at once.</summary>
    TooOld,
}

/// <param name="Index">The reading's position in the batch, from 0.</param>
/// <param name="Reason">Why it was refused.</param>
public sealed record RejectedReading(int Index, RejectedReason Reason);

/// <param name="Received">Readings in the batch.</param>
/// <param name="Stored">Readings that were new. Repeats of readings already stored are skipped and not counted.</param>
/// <param name="Rejected">Readings refused, with the reason. Sending them again will not help.</param>
public sealed record IngestResponse(int Received, int Stored, IReadOnlyList<RejectedReading> Rejected);

/// <summary>The newest value of one metric, as the live dashboard shows it.</summary>
public sealed record LatestValue(string Metric, DateTimeOffset Time, double Value);

/// <summary>What the real-time channels carry after a batch: the newest value of each metric in it.</summary>
public sealed record ReadingsReceived(Guid DeviceId, IReadOnlyList<LatestValue> Values);

/// <summary>
/// <c>POST /v1/ingest</c>: where devices send readings. It does as little as it can per batch: check the
/// device's metrics (cached), one INSERT for the whole batch, a throttled last-seen stamp, and one
/// real-time event. Alerts and rollups read the stored rows later, on their own schedule, so a busy
/// dashboard or a slow email never holds a device up.
/// </summary>
internal static partial class ReadingIngestion
{
    public const string RateLimitPolicy = "device-ingest";
    private static readonly TimeSpan _lastSeenResolution = TimeSpan.FromSeconds(10);

    public static IServiceCollection AddReadingIngestion(this IServiceCollection services)
    {
        services.AddAuthentication()
            .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, DeviceAuthenticationHandler>(DeviceAuthenticationHandler.SchemeName, configureOptions: null);
        services.AddAuthorizationBuilder()
            .AddPolicy(DeviceAuthenticationHandler.PolicyName, policy => policy
                .AddAuthenticationSchemes(DeviceAuthenticationHandler.SchemeName)
                .RequireClaim(DeviceAuthenticationHandler.DeviceIdClaimType));
        services.AddRateLimiter(options => options.AddPolicy(RateLimitPolicy, context =>
        {
            if (!context.RequestServices.GetRequiredService<IOptionsMonitor<RateLimitingOptions>>().CurrentValue.Enabled)
            {
                return RateLimitPartition.GetNoLimiter("disabled");
            }

            var perMinute = context.RequestServices.GetRequiredService<IOptionsMonitor<ReadingsOptions>>().CurrentValue.DeviceBatchesPerMinute;
            var device = context.User.FindFirstValue(DeviceAuthenticationHandler.DeviceIdClaimType) ?? $"ip:{context.Connection.RemoteIpAddress}";
            var database = context.RequestServices.GetRequiredService<DatabaseRouting>().Key;
            // A token bucket lets a device that was offline send its backlog in a short burst.
            return RateLimitPartition.GetTokenBucketLimiter($"device:{database}:{device}", _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = perMinute,
                TokensPerPeriod = perMinute,
                ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
        }));
        return services;
    }

    public static IEndpointRouteBuilder MapIngestEndpoint(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/ingest", IngestAsync)
            .WithTags("Ingestion")
            .RequireAuthorization(DeviceAuthenticationHandler.PolicyName)
            .RequireRateLimiting(RateLimitPolicy)
            .WithName("Ingest")
            .WithSummary("Store a batch of readings from the device whose key is in X-Device-Key");
        return routes;
    }

    private static async Task<Ok<IngestResponse>> IngestAsync(
        IngestRequest request,
        ClaimsPrincipal principal,
        AppDbContext db,
        ReadingsDbContext readings,
        HybridCache cache,
        DatabaseRouting routing,
        AppEvents events,
        IOptionsMonitor<ReadingsOptions> options,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var deviceId = principal.GetDeviceId();
        var metrics = await MetricNamesAsync(deviceId, db, cache, routing, cancellationToken);
        var now = time.GetUtcNow();
        var settings = options.CurrentValue;
        var latestAllowed = now.AddMinutes(settings.MaxClockAheadMinutes);
        var oldestAllowed = now.AddDays(-settings.RawRetentionDays);

        var rejected = new List<RejectedReading>();
        var accepted = new List<(string Metric, DateTimeOffset Time, double Value)>(request.Readings.Count);
        for (var index = 0; index < request.Readings.Count; index++)
        {
            var reading = request.Readings[index];
            // PostgreSQL stores timestamptz in UTC; Npgsql only sends DateTimeOffset values with a zero offset.
            var at = reading.Time!.Value.ToUniversalTime();
            RejectedReason? reason = !metrics.Contains(reading.Metric) ? RejectedReason.UnknownMetric
                : at > latestAllowed ? RejectedReason.InFuture
                : at < oldestAllowed ? RejectedReason.TooOld
                : null;
            if (reason is { } why)
            {
                rejected.Add(new RejectedReading(index, why));
            }
            else
            {
                accepted.Add((reading.Metric, at, reading.Value!.Value));
            }
        }

        var stored = accepted.Count == 0 ? 0 : await InsertAsync(readings, deviceId, accepted, cancellationToken);

        // At most one write per device every few seconds, however often it sends.
        var staleBefore = now - _lastSeenResolution;
        await db.Devices.Where(device => device.Id == deviceId && (device.LastSeenAt == null || device.LastSeenAt < staleBefore))
            .ExecuteUpdateAsync(update => update.SetProperty(device => device.LastSeenAt, now), cancellationToken);

        if (accepted.Count > 0)
        {
            var latest = accepted.GroupBy(reading => reading.Metric, StringComparer.Ordinal)
                .Select(group => group.MaxBy(reading => reading.Time))
                .Select(reading => new LatestValue(reading.Metric, reading.Time, reading.Value))
                .ToList();
            await events.PublishAsync(new AppEvent(AppEventTypes.ReadingsReceived, UserId: null, new ReadingsReceived(deviceId, latest)), cancellationToken);
        }

        return TypedResults.Ok(new IngestResponse(request.Readings.Count, stored, rejected));
    }

    /// <summary>
    /// One INSERT for the whole batch, with the values passed as arrays and unnested into rows. A reading
    /// already stored conflicts with the key and is skipped, so a device that sends a batch again (it
    /// never saw the answer) stores nothing twice. Hand-written SQL, because EF Core has no ON CONFLICT.
    /// </summary>
    private static Task<int> InsertAsync(ReadingsDbContext readings, Guid deviceId, List<(string Metric, DateTimeOffset Time, double Value)> batch, CancellationToken cancellationToken)
    {
        var metricNames = batch.Select(reading => reading.Metric).ToArray();
        var times = batch.Select(reading => reading.Time).ToArray();
        var values = batch.Select(reading => reading.Value).ToArray();
        return readings.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "Readings" ("DeviceId", "Metric", "Time", "Value")
            SELECT {deviceId}, metric, time, value FROM unnest({metricNames}, {times}, {values}) AS batch (metric, time, value)
            ON CONFLICT DO NOTHING
            """,
            cancellationToken);
    }

    /// <summary>The device's metric names, cached like its key. Changing a device's metrics removes the entry.</summary>
    private static async Task<HashSet<string>> MetricNamesAsync(Guid deviceId, AppDbContext db, HybridCache cache, DatabaseRouting routing, CancellationToken cancellationToken)
    {
        var names = await cache.GetOrCreateAsync(
            MetricsCacheKey(routing, deviceId),
            async token => await db.Set<DeviceMetric>().Where(metric => metric.DeviceId == deviceId).Select(metric => metric.Name).ToArrayAsync(token),
            new HybridCacheEntryOptions
            {
                Expiration = TimeSpan.FromSeconds(DeviceAuthenticationHandler.CacheSeconds),
                LocalCacheExpiration = TimeSpan.FromSeconds(DeviceAuthenticationHandler.CacheSeconds),
            },
            cancellationToken: cancellationToken);
        return names.ToHashSet(StringComparer.Ordinal);
    }

    public static string MetricsCacheKey(DatabaseRouting routing, Guid deviceId) =>
        DeviceAuthenticationHandler.CacheKey(routing, $"metrics:{deviceId}");
}
