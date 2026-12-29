using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Options;
using Microsoft.FeatureManagement.AspNetCore;

namespace Sensors.Api.Features.Devices;

/// <summary>Devices, their keys, charts and CSV export, and their alert rules, under <c>/v1/devices</c>.</summary>
internal static class DeviceEndpoints
{
    /// <summary>Callers with <see cref="Permissions.MonitoringRead"/>, or an API key with <see cref="ApiKeyScopes.MonitoringRead"/>.</summary>
    public const string MonitoringReaders = "monitoring-readers";

    public const int OnlineSeconds = 120;
    public const int MaxRangeDays = 400;

    /// <summary>Raw rows in one CSV export at most; longer ranges export minute summaries.</summary>
    public const int MaxExportRows = 200_000;

    public static IServiceCollection AddDevices(this IServiceCollection services)
    {
        services.AddOptions<AuthorizationOptions>()
            .Configure<IOptions<Microsoft.AspNetCore.Authentication.AuthenticationOptions>>((authorization, authentication) =>
                authorization.AddPolicy(MonitoringReaders, policy => policy
                    .AddAuthenticationSchemes(authentication.Value.DefaultScheme!, ApiKeyAuthenticationHandler.SchemeName)
                    .RequireAuthenticatedUser()
                    // A key needs the scope, and its owner the permission (the key handler adds the owner's roles).
                    .RequireClaim(Permissions.ClaimType, Permissions.MonitoringRead)
                    .RequireAssertion(context => !ApiKeyPolicies.IsApiKey(context.User) || context.User.HasClaim(ApiKeyScopes.ClaimType, ApiKeyScopes.MonitoringRead))));
        services.AddScoped<AlertService>();
        services.AddScoped<AlertEvaluationRun>();
        services.AddScoped<AlertEmailJob>();
        services.AddSingleton<AlertEmailTemplates>();
        services.AddOptions<AlertsOptions>().BindConfiguration(AlertsOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddHostedService<AlertEvaluationLoop>();
        return services;
    }

    public static IEndpointRouteBuilder MapDeviceEndpoints(this IEndpointRouteBuilder routes)
    {
        var devices = routes.MapGroup("/devices").WithTags("Devices");
        devices.MapGet("/", ListAsync).RequireAuthorization(MonitoringReaders).WithName("ListDevices").WithSummary("Every device with its latest values and open alerts");
        devices.MapGet("/{id:guid}", GetAsync).RequireAuthorization(MonitoringReaders).WithName("GetDevice").WithSummary("One device");
        devices.MapGet("/{id:guid}/series", SeriesAsync).RequireAuthorization(MonitoringReaders).WithName("GetSeries")
            .WithSummary("A chart of one metric: about 300 points from raw readings, minute or hour summaries, whichever fits the range");
        devices.MapGet("/{id:guid}/export", ExportAsync).RequireAuthorization(MonitoringReaders).WithFeatureGate(FeatureFlags.ReadingExport)
            .WithName("ExportReadings").WithSummary("One metric's readings as CSV: raw while they are kept, minute summaries after");
        devices.MapPost("/", CreateAsync).RequirePermission(Permissions.DevicesManage).WithIdempotency().WithName("CreateDevice").WithSummary("Add a device; its key is in the answer, once");
        devices.MapPut("/{id:guid}", UpdateAsync).RequirePermission(Permissions.DevicesManage).WithName("UpdateDevice").WithSummary("Change a device's name, site, kind and metrics");
        devices.MapPost("/{id:guid}/key", RotateKeyAsync).RequirePermission(Permissions.DevicesManage).WithName("RotateDeviceKey")
            .WithSummary("Give the device a new key; the old one stops working at once");
        devices.MapPost("/{id:guid}/retire", RetireAsync).RequirePermission(Permissions.DevicesManage).WithName("RetireDevice")
            .WithSummary("Stop taking readings from a device and close its alerts; its history stays");
        devices.MapGet("/{id:guid}/rules", ListRulesAsync).RequireAuthorization(MonitoringReaders).WithName("ListAlertRules").WithSummary("A device's alert rules");
        devices.MapPost("/{id:guid}/rules", CreateRuleAsync).RequirePermission(Permissions.DevicesManage).WithIdempotency().WithName("CreateAlertRule").WithSummary("Add an alert rule to a device");

        var rules = routes.MapGroup("/alert-rules").WithTags("Devices");
        rules.MapPut("/{id:guid}", UpdateRuleAsync).RequirePermission(Permissions.DevicesManage).WithName("UpdateAlertRule").WithSummary("Change an alert rule");
        rules.MapDelete("/{id:guid}", DeleteRuleAsync).RequirePermission(Permissions.DevicesManage).WithName("DeleteAlertRule").WithSummary("Delete an alert rule; its past alerts stay");
        return routes;
    }

    private static async Task<Ok<List<DeviceResponse>>> ListAsync(AppDbContext db, ReadingsDbContext readings, TimeProvider time, CancellationToken cancellationToken, bool includeRetired = false)
    {
        var query = db.Devices.AsNoTracking().Include(device => device.Metrics).Where(device => includeRetired || device.RetiredAt == null);
        return TypedResults.Ok(await ToResponsesAsync(db, readings, time, query.OrderBy(device => device.Site).ThenBy(device => device.Name), cancellationToken));
    }

    private static async Task<Results<Ok<DeviceResponse>, NotFound>> GetAsync(Guid id, AppDbContext db, ReadingsDbContext readings, TimeProvider time, CancellationToken cancellationToken)
    {
        var found = await ToResponsesAsync(db, readings, time, db.Devices.AsNoTracking().Include(device => device.Metrics).Where(device => device.Id == id), cancellationToken);
        return found.Count == 0 ? TypedResults.NotFound() : TypedResults.Ok(found[0]);
    }

    private static async Task<Results<Created<DeviceKeyResponse>, ProblemHttpResult>> CreateAsync(
        DeviceRequest request, HttpContext http, AppDbContext db, ReadingsDbContext readings, TimeProvider time, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var device = new Device
        {
            Id = Guid.CreateVersion7(now),
            Name = request.Name.Trim(),
            Site = request.Site.Trim(),
            Kind = request.Kind.Trim(),
        };
        device.Metrics.AddRange(request.Metrics.Select(metric => ToMetric(device.Id, metric)));
        db.Devices.Add(device);
        var key = AddKey(db, device.Id, now);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            return NameTaken();
        }

        var response = (await ToResponsesAsync(db, readings, time, db.Devices.AsNoTracking().Include(item => item.Metrics).Where(item => item.Id == device.Id), cancellationToken))[0];
        return TypedResults.Created(ApiVersions.PathFor(http, $"devices/{device.Id}"), new DeviceKeyResponse(key, response));
    }

    private static async Task<Results<Ok<DeviceResponse>, NotFound, ProblemHttpResult>> UpdateAsync(
        Guid id, DeviceRequest request, AppDbContext db, ReadingsDbContext readings, HybridCache cache, DatabaseRouting routing, TimeProvider time, CancellationToken cancellationToken)
    {
        var device = await db.Devices.Include(item => item.Metrics).FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (device is null)
        {
            return TypedResults.NotFound();
        }

        device.Name = request.Name.Trim();
        device.Site = request.Site.Trim();
        device.Kind = request.Kind.Trim();
        // Metrics are matched by name: a kept one keeps its readings, a removed one stops taking new ones.
        foreach (var metric in request.Metrics)
        {
            if (device.Metrics.FirstOrDefault(existing => existing.Name == metric.Name) is { } existing)
            {
                existing.Unit = metric.Unit.Trim();
                existing.Minimum = metric.Minimum!.Value;
                existing.Maximum = metric.Maximum!.Value;
            }
            else
            {
                device.Metrics.Add(ToMetric(device.Id, metric));
            }
        }

        device.Metrics.RemoveAll(existing => !request.Metrics.Any(metric => metric.Name == existing.Name));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            return NameTaken();
        }

        await cache.RemoveAsync(ReadingIngestion.MetricsCacheKey(routing, id), cancellationToken);
        return TypedResults.Ok((await ToResponsesAsync(db, readings, time, db.Devices.AsNoTracking().Include(item => item.Metrics).Where(item => item.Id == id), cancellationToken))[0]);
    }

    private static async Task<Results<Ok<DeviceKeyResponse>, NotFound, ProblemHttpResult>> RotateKeyAsync(
        Guid id, AppDbContext db, ReadingsDbContext readings, HybridCache cache, DatabaseRouting routing, TimeProvider time, CancellationToken cancellationToken)
    {
        var device = await db.Devices.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (device is null)
        {
            return TypedResults.NotFound();
        }

        if (device.RetiredAt is not null)
        {
            return Retired();
        }

        var now = time.GetUtcNow();
        await RevokeKeysAsync(db, cache, routing, id, now, cancellationToken);
        var key = AddKey(db, id, now);
        await db.SaveChangesAsync(cancellationToken);
        var response = (await ToResponsesAsync(db, readings, time, db.Devices.AsNoTracking().Include(item => item.Metrics).Where(item => item.Id == id), cancellationToken))[0];
        return TypedResults.Ok(new DeviceKeyResponse(key, response));
    }

    private static async Task<Results<Ok<DeviceResponse>, NotFound>> RetireAsync(
        Guid id, AppDbContext db, ReadingsDbContext readings, AlertService alerts, HybridCache cache, DatabaseRouting routing, TimeProvider time, CancellationToken cancellationToken)
    {
        var device = await db.Devices.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (device is null)
        {
            return TypedResults.NotFound();
        }

        var now = time.GetUtcNow();
        var closed = new List<Guid>();
        if (device.RetiredAt is null)
        {
            device.RetiredAt = now;
            await RevokeKeysAsync(db, cache, routing, id, now, cancellationToken);
            closed = await AlertService.CloseOpenAsync(db.Alerts.Where(alert => alert.DeviceId == id), now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }

        foreach (var alertId in closed)
        {
            await alerts.PublishAsync(alertId, AppEventTypes.AlertClosed, cancellationToken);
        }

        return TypedResults.Ok((await ToResponsesAsync(db, readings, time, db.Devices.AsNoTracking().Include(item => item.Metrics).Where(item => item.Id == id), cancellationToken))[0]);
    }

    private static async Task<Results<Ok<SeriesResponse>, NotFound, ValidationProblem>> SeriesAsync(
        Guid id, [AsParameters] SeriesQueryParameters query, AppDbContext db, ReadingsDbContext readings, IOptions<ReadingsOptions> options, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!await db.Set<DeviceMetric>().AnyAsync(metric => metric.DeviceId == id && metric.Name == query.Metric, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        var (from, to) = (query.From!.Value.ToUniversalTime(), query.To!.Value.ToUniversalTime());
        var plan = SeriesPlan.For(from, to, time.GetUtcNow(), options.Value);
        var points = await SeriesQuery.ReadAsync(readings, id, query.Metric!, from, to, plan, cancellationToken);
        return TypedResults.Ok(new SeriesResponse(id, query.Metric!, from, to, plan.Source, (int)plan.Step.TotalSeconds, points));
    }

    /// <summary>
    /// Streams the rows as they are read, so a long export never sits in memory. Raw readings while the
    /// range is still kept raw; minute summaries (average, minimum, maximum, count) after.
    /// </summary>
    private static async Task<Results<EmptyHttpResult, NotFound>> ExportAsync(
        Guid id, [AsParameters] SeriesQueryParameters query, HttpContext http, AppDbContext db, ReadingsDbContext readings, IOptions<ReadingsOptions> options, TimeProvider time, CancellationToken cancellationToken)
    {
        var device = await db.Devices.AsNoTracking().Where(item => item.Id == id).Select(item => item.Name).FirstOrDefaultAsync(cancellationToken);
        if (device is null || !await db.Set<DeviceMetric>().AnyAsync(metric => metric.DeviceId == id && metric.Name == query.Metric, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        var (from, to) = (query.From!.Value.ToUniversalTime(), query.To!.Value.ToUniversalTime());
        var raw = from >= time.GetUtcNow().AddDays(-options.Value.RawRetentionDays);
        http.Response.ContentType = "text/csv; charset=utf-8";
        http.Response.Headers.ContentDisposition = $"attachment; filename=\"{query.Metric}-{from:yyyyMMdd}-{to:yyyyMMdd}.csv\"";
        await using var writer = new StreamWriter(http.Response.Body, new UTF8Encoding(false));
        if (raw)
        {
            await writer.WriteLineAsync("time,value");
            await foreach (var reading in readings.Readings.AsNoTracking()
                .Where(reading => reading.DeviceId == id && reading.Metric == query.Metric && reading.Time >= from && reading.Time < to)
                .OrderBy(reading => reading.Time).Take(MaxExportRows).AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                await writer.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{reading.Time:O},{reading.Value}"));
            }
        }
        else
        {
            await writer.WriteLineAsync("minute,average,minimum,maximum,count");
            await foreach (var row in readings.Set<ReadingRollup>(ReadingsDbContext.MinuteTable).AsNoTracking()
                .Where(row => row.DeviceId == id && row.Metric == query.Metric && row.Bucket >= from && row.Bucket < to)
                .OrderBy(row => row.Bucket).Take(MaxExportRows).AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                await writer.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{row.Bucket:O},{row.Average},{row.Minimum},{row.Maximum},{row.Count}"));
            }
        }

        return TypedResults.Empty;
    }

    private static async Task<Results<Ok<List<AlertRuleResponse>>, NotFound>> ListRulesAsync(Guid id, AppDbContext db, CancellationToken cancellationToken)
    {
        if (!await db.Devices.AnyAsync(device => device.Id == id, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        var rules = await db.AlertRules.AsNoTracking().Where(rule => rule.DeviceId == id).OrderBy(rule => rule.CreatedAt).ToListAsync(cancellationToken);
        return TypedResults.Ok(rules.Select(ToResponse).ToList());
    }

    private static async Task<Results<Created<AlertRuleResponse>, NotFound, ValidationProblem>> CreateRuleAsync(
        Guid id, AlertRuleRequest request, HttpContext http, AppDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!await db.Devices.AnyAsync(device => device.Id == id && device.RetiredAt == null, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        if (await CheckMetricAsync(db, id, request, cancellationToken) is { } problem)
        {
            return problem;
        }

        var rule = new AlertRule { Id = Guid.CreateVersion7(time.GetUtcNow()), DeviceId = id };
        Apply(rule, request);
        db.AlertRules.Add(rule);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created(ApiVersions.PathFor(http, $"alert-rules/{rule.Id}"), ToResponse(rule));
    }

    private static async Task<Results<Ok<AlertRuleResponse>, NotFound, ValidationProblem>> UpdateRuleAsync(
        Guid id, AlertRuleRequest request, AppDbContext db, AlertService alerts, TimeProvider time, CancellationToken cancellationToken)
    {
        var rule = await db.AlertRules.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (rule is null)
        {
            return TypedResults.NotFound();
        }

        if (await CheckMetricAsync(db, rule.DeviceId, request, cancellationToken) is { } problem)
        {
            return problem;
        }

        Apply(rule, request);
        // The condition is judged afresh under the new settings; an open alert stays open until it clears.
        await db.AlertRuleStates.Where(state => state.RuleId == id).ExecuteUpdateAsync(update => update.SetProperty(state => state.ConditionSince, (DateTimeOffset?)null), cancellationToken);
        var closed = rule.Enabled ? [] : await AlertService.CloseOpenAsync(db.Alerts.Where(alert => alert.RuleId == id), time.GetUtcNow(), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var alertId in closed)
        {
            await alerts.PublishAsync(alertId, AppEventTypes.AlertClosed, cancellationToken);
        }

        return TypedResults.Ok(ToResponse(rule));
    }

    private static async Task<Results<NoContent, NotFound>> DeleteRuleAsync(Guid id, AppDbContext db, AlertService alerts, TimeProvider time, CancellationToken cancellationToken)
    {
        var rule = await db.AlertRules.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (rule is null)
        {
            return TypedResults.NotFound();
        }

        var closed = await AlertService.CloseOpenAsync(db.Alerts.Where(alert => alert.RuleId == id), time.GetUtcNow(), cancellationToken);
        db.AlertRules.Remove(rule);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var alertId in closed)
        {
            await alerts.PublishAsync(alertId, AppEventTypes.AlertClosed, cancellationToken);
        }

        return TypedResults.NoContent();
    }

    private static async Task<ValidationProblem?> CheckMetricAsync(AppDbContext db, Guid deviceId, AlertRuleRequest request, CancellationToken cancellationToken)
    {
        if (request.Kind is AlertKind.NoData || await db.Set<DeviceMetric>().AnyAsync(metric => metric.DeviceId == deviceId && metric.Name == request.Metric, cancellationToken))
        {
            return null;
        }

        return TypedResults.ValidationProblem(new Dictionary<string, string[]> { [nameof(AlertRuleRequest.Metric)] = ["The device has no metric with this name."] });
    }

    private static void Apply(AlertRule rule, AlertRuleRequest request)
    {
        rule.Kind = request.Kind!.Value;
        rule.Metric = request.Kind is AlertKind.NoData ? null : request.Metric;
        rule.Threshold = request.Kind is AlertKind.NoData ? null : request.Threshold;
        rule.ForSeconds = request.ForSeconds;
        rule.Recipients = [.. request.Recipients.Select(recipient => recipient.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];
        rule.Enabled = request.Enabled;
    }

    private static AlertRuleResponse ToResponse(AlertRule rule) =>
        new(rule.Id, rule.DeviceId, rule.Kind, rule.Metric, rule.Threshold, rule.ForSeconds, rule.Recipients, rule.Enabled);

    private static DeviceMetric ToMetric(Guid deviceId, MetricInput metric) => new()
    {
        DeviceId = deviceId,
        Name = metric.Name,
        Unit = metric.Unit.Trim(),
        Minimum = metric.Minimum!.Value,
        Maximum = metric.Maximum!.Value,
    };

    private static string AddKey(AppDbContext db, Guid deviceId, DateTimeOffset now)
    {
        var (key, lookupId, hash) = DeviceKeyFormat.Generate();
        db.DeviceKeys.Add(new DeviceKey { Id = Guid.CreateVersion7(now), DeviceId = deviceId, LookupId = lookupId, SecretHash = hash, CreatedAt = now });
        return key;
    }

    private static async Task RevokeKeysAsync(AppDbContext db, HybridCache cache, DatabaseRouting routing, Guid deviceId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Every key of the device leaves the cache, also one already revoked: its cached entry may be older.
        var keys = await db.DeviceKeys.Where(key => key.DeviceId == deviceId).ToListAsync(cancellationToken);
        foreach (var key in keys)
        {
            key.RevokedAt ??= now;
            await cache.RemoveAsync(DeviceAuthenticationHandler.CacheKey(routing, key.LookupId), cancellationToken);
        }
    }

    private static async Task<List<DeviceResponse>> ToResponsesAsync(AppDbContext db, ReadingsDbContext readings, TimeProvider time, IQueryable<Device> query, CancellationToken cancellationToken)
    {
        var devices = await query.ToListAsync(cancellationToken);
        var ids = devices.Select(device => device.Id).ToList();
        var now = time.GetUtcNow();
        var hints = await db.DeviceKeys.AsNoTracking().Where(key => ids.Contains(key.DeviceId) && key.RevokedAt == null)
            .Select(key => new { key.DeviceId, key.LookupId }).ToListAsync(cancellationToken);
        var openAlerts = await db.Alerts.AsNoTracking().Where(alert => ids.Contains(alert.DeviceId) && alert.ClosedAt == null)
            .GroupBy(alert => alert.DeviceId).Select(group => new { DeviceId = group.Key, Count = group.Count() }).ToListAsync(cancellationToken);
        var latest = await SeriesQuery.LatestAsync(readings, now.AddDays(-1), cancellationToken);
        return [.. devices.Select(device => new DeviceResponse(
            device.Id,
            device.Name,
            device.Site,
            device.Kind,
            device.LastSeenAt,
            device.RetiredAt is null && device.LastSeenAt is { } seen && now - seen <= TimeSpan.FromSeconds(OnlineSeconds),
            device.RetiredAt,
            hints.FirstOrDefault(hint => hint.DeviceId == device.Id) is { } hint ? DeviceKeyFormat.Hint(hint.LookupId) : null,
            openAlerts.FirstOrDefault(item => item.DeviceId == device.Id)?.Count ?? 0,
            [.. device.Metrics.OrderBy(metric => metric.Name, StringComparer.Ordinal).Select(metric => new MetricResponse(
                metric.Name,
                metric.Unit,
                metric.Minimum,
                metric.Maximum,
                latest.TryGetValue(device.Id, out var values) ? values.FirstOrDefault(value => value.Metric == metric.Name) : null))]))];
    }

    private static ProblemHttpResult NameTaken() => TypedResults.Problem(
        "A device with this name already exists.",
        statusCode: StatusCodes.Status409Conflict,
        title: "Duplicate name",
        extensions: new Dictionary<string, object?> { ["code"] = "device_name_taken" });

    private static ProblemHttpResult Retired() => TypedResults.Problem(
        "This device is retired and takes no readings.",
        statusCode: StatusCodes.Status409Conflict,
        title: "Device retired",
        extensions: new Dictionary<string, object?> { ["code"] = "device_retired" });
}
