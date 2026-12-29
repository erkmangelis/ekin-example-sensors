using System.ComponentModel.DataAnnotations;

namespace Sensors.Api.Features.Alerts;

public sealed record AlertRuleRequest : IValidatableObject
{
    [Required]
    public AlertKind? Kind { get; init; }

    /// <summary>The metric for above and below rules; leave it out for no-data rules.</summary>
    [StringLength(DeviceMetric.NameMaxLength, MinimumLength = 1)]
    public string? Metric { get; init; }

    public double? Threshold { get; init; }

    /// <summary>How long the condition must hold, in seconds: 0 opens on the first reading past the threshold.</summary>
    [Range(0, 86_400)]
    public int ForSeconds { get; init; }

    [MaxLength(AlertRule.MaxRecipients)]
    public string[] Recipients { get; init; } = [];

    public bool Enabled { get; init; } = true;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Kind is AlertKind.NoData)
        {
            if (ForSeconds < 60)
            {
                yield return new ValidationResult("A no-data rule needs at least 60 seconds.", [nameof(ForSeconds)]);
            }
        }
        else if (Kind is not null)
        {
            if (Metric is null)
            {
                yield return new ValidationResult("Choose the metric to watch.", [nameof(Metric)]);
            }

            if (Threshold is null || !double.IsFinite(Threshold.Value))
            {
                yield return new ValidationResult("Give a threshold.", [nameof(Threshold)]);
            }
        }

        var email = new EmailAddressAttribute();
        if (Recipients.Any(recipient => recipient.Length > 254 || !email.IsValid(recipient)))
        {
            yield return new ValidationResult("Every recipient must be an email address.", [nameof(Recipients)]);
        }
    }
}

public sealed record AlertRuleResponse(Guid Id, Guid DeviceId, AlertKind Kind, string? Metric, double? Threshold, int ForSeconds, IReadOnlyList<string> Recipients, bool Enabled);

public sealed record AlertResponse(
    Guid Id,
    Guid? RuleId,
    Guid DeviceId,
    string DeviceName,
    string Site,
    AlertKind Kind,
    string? Metric,
    string? Unit,
    double? Threshold,
    int ForSeconds,
    DateTimeOffset OpenedAt,
    double? OpeningValue,
    DateTimeOffset? ClosedAt,
    DateTimeOffset? AcknowledgedAt,
    string? AcknowledgedBy);

public sealed record AlertListQuery
{
    /// <summary>True for open alerts only (the default), false for every alert, newest first.</summary>
    public bool? Open { get; init; }

    public Guid? DeviceId { get; init; }

    [Range(1, 500)]
    public int? Limit { get; init; }
}
