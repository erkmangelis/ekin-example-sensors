using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Sensors.Api.Features.Alerts;

/// <summary>Alert settings, bound from the <c>Alerts</c> section.</summary>
internal sealed class AlertsOptions
{
    public const string SectionName = "Alerts";

    /// <summary>How often rules are checked against new readings.</summary>
    [System.ComponentModel.DataAnnotations.Range(1, 3600)]
    public int EvaluationSeconds { get; set; } = 5;

    /// <summary>The most readings one rule looks at per run; the rest wait for the next run.</summary>
    [System.ComponentModel.DataAnnotations.Range(100, 100_000)]
    public int MaxReadingsPerRule { get; set; } = 10_000;

    /// <summary>The address alert emails link to, such as https://sensors.example.com. Empty leaves the link out.</summary>
    public string? DashboardUrl { get; set; }
}

/// <summary>
/// Checks every enabled rule against the readings that arrived since its last check, every few seconds.
/// It runs apart from ingestion, so devices are never slowed by it. One instance at a time: the others
/// find the lock taken and skip that round.
/// </summary>
internal sealed partial class AlertEvaluationLoop(IServiceScopeFactory scopes, IOptions<AlertsOptions> options, TimeProvider time, ILogger<AlertEvaluationLoop> logger)
    : ScopedBackgroundLoop(scopes, time, logger)
{
    public const string LockName = "alert-evaluation";

    protected override string Name => "alert evaluation";

    protected override TimeSpan Interval => TimeSpan.FromSeconds(options.Value.EvaluationSeconds);

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var held = await services.GetRequiredService<IDistributedLock>().TryAcquireAsync(LockName, cancellationToken);
        if (held is null)
        {
            return;
        }

        await services.GetRequiredService<MonitoringScopes>().RunInEachAsync(
            (inner, token) => inner.GetRequiredService<AlertEvaluationRun>().RunAsync(token),
            cancellationToken);
    }
}

/// <summary>One round of evaluation in one database: load, ask <see cref="AlertEvaluator"/>, save, tell.</summary>
internal sealed partial class AlertEvaluationRun(
    AppDbContext db,
    ReadingsDbContext readings,
    IJobQueue jobs,
    AlertService alerts,
    IOptions<AlertsOptions> options,
    TimeProvider time,
    ILogger<AlertEvaluationRun> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var rules = await db.AlertRules
            .Where(rule => rule.Enabled)
            .Join(db.Devices.Where(device => device.RetiredAt == null), rule => rule.DeviceId, device => device.Id, (rule, device) => new { Rule = rule, device.LastSeenAt })
            .ToListAsync(cancellationToken);
        var ruleIds = rules.Select(item => item.Rule.Id).ToList();
        var states = await db.AlertRuleStates.Where(state => ruleIds.Contains(state.RuleId)).ToDictionaryAsync(state => state.RuleId, cancellationToken);
        var open = await db.Alerts.Where(alert => alert.ClosedAt == null && alert.RuleId != null && ruleIds.Contains(alert.RuleId.Value))
            .ToDictionaryAsync(alert => alert.RuleId!.Value, cancellationToken);

        foreach (var item in rules)
        {
            var rule = item.Rule;
            if (!states.TryGetValue(rule.Id, out var state))
            {
                state = new AlertRuleState { RuleId = rule.Id };
                db.AlertRuleStates.Add(state);
            }

            open.TryGetValue(rule.Id, out var openAlert);
            Evaluation evaluation;
            if (rule.Kind == AlertKind.NoData)
            {
                evaluation = AlertEvaluator.NoData(TimeSpan.FromSeconds(rule.ForSeconds), item.LastSeenAt, rule.CreatedAt, now, openAlert is not null);
            }
            else
            {
                // A new rule starts a minute and one duration before it was made, so a condition that
                // already holds is caught soon. The start comes from the rule, not from this run's clock:
                // a run that saw no readings must not move it past readings that are still on the way.
                var since = state.EvaluatedUntil ?? rule.CreatedAt.AddSeconds(-rule.ForSeconds).AddMinutes(-1);
                var samples = await readings.Readings.AsNoTracking()
                    .Where(reading => reading.DeviceId == rule.DeviceId && reading.Metric == rule.Metric && reading.Time > since)
                    .OrderBy(reading => reading.Time)
                    .Take(options.Value.MaxReadingsPerRule)
                    .Select(reading => new Sample(reading.Time, reading.Value))
                    .ToListAsync(cancellationToken);
                evaluation = AlertEvaluator.Threshold(rule.Kind, rule.Threshold!.Value, TimeSpan.FromSeconds(rule.ForSeconds), since, state.ConditionSince, openAlert is not null, samples);
            }

            state.EvaluatedUntil = evaluation.EvaluatedUntil;
            state.ConditionSince = evaluation.ConditionSince;
            var opened = new List<Alert>();
            var closed = new List<Alert>();
            foreach (var change in evaluation.Changes)
            {
                if (change.Opens)
                {
                    openAlert = new Alert
                    {
                        Id = Guid.CreateVersion7(change.Time),
                        RuleId = rule.Id,
                        DeviceId = rule.DeviceId,
                        Metric = rule.Metric,
                        Kind = rule.Kind,
                        Threshold = rule.Threshold,
                        ForSeconds = rule.ForSeconds,
                        OpenedAt = change.Time,
                        OpeningValue = change.Value,
                    };
                    db.Alerts.Add(openAlert);
                    opened.Add(openAlert);
                }
                else if (openAlert is not null)
                {
                    openAlert.ClosedAt = change.Time;
                    closed.Add(openAlert);
                    openAlert = null;
                }
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
            {
                // Another evaluator opened it first (the lock should prevent this); it will tell people.
                LogAlreadyOpen(logger, rule.Id);
                db.ChangeTracker.Clear();
                continue;
            }

            foreach (var alert in opened.Concat(closed))
            {
                await jobs.EnqueueAsync<AlertEmailJob, AlertEmailArgs>(new AlertEmailArgs(alert.Id, Opened: alert.ClosedAt is null), cancellationToken);
                await alerts.PublishAsync(alert.Id, alert.ClosedAt is null ? AppEventTypes.AlertOpened : AppEventTypes.AlertClosed, cancellationToken);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rule {RuleId} already had an open alert; skipped this round")]
    private static partial void LogAlreadyOpen(ILogger logger, Guid ruleId);
}

/// <param name="AlertId">The alert.</param>
/// <param name="Opened">True for the "alert opened" email, false for "cleared".</param>
internal sealed record AlertEmailArgs(Guid AlertId, bool Opened);

/// <summary>Emails a rule's recipients when its alert opens or clears, once per alert and kind, however often the job runs.</summary>
internal sealed class AlertEmailJob(AppDbContext db, JobIdempotency idempotency, AlertEmailTemplates templates, IEmailTransport email) : IJob<AlertEmailArgs>
{
    public Task RunAsync(AlertEmailArgs args, CancellationToken cancellationToken) =>
        idempotency.RunOnceAsync(nameof(AlertEmailJob), $"{args.AlertId}:{(args.Opened ? "opened" : "closed")}", async token =>
        {
            var found = await db.Alerts.AsNoTracking()
                .Where(alert => alert.Id == args.AlertId)
                .Join(db.Devices, alert => alert.DeviceId, device => device.Id, (alert, device) => new { Alert = alert, Device = device })
                .FirstOrDefaultAsync(token);
            if (found is null || found.Alert.RuleId is null)
            {
                return;
            }

            var recipients = await db.AlertRules.Where(rule => rule.Id == found.Alert.RuleId).Select(rule => rule.Recipients).FirstOrDefaultAsync(token) ?? [];
            var unit = await db.Set<DeviceMetric>().Where(metric => metric.DeviceId == found.Device.Id && metric.Name == found.Alert.Metric).Select(metric => metric.Unit).FirstOrDefaultAsync(token);
            foreach (var recipient in recipients)
            {
                var message = args.Opened
                    ? templates.AlertOpened(recipient, found.Alert, found.Device, unit)
                    : templates.AlertCleared(recipient, found.Alert, found.Device, unit);
                await email.SendAsync(message, token);
            }
        },
        cancellationToken);
}
