using System.Text.Json.Serialization;

namespace Sensors.Api.Features.Alerts;

/// <summary>What a rule watches for. Sent as its name, not a number.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AlertKind>))]
public enum AlertKind
{
    /// <summary>The metric stays above the threshold for at least the rule's duration.</summary>
    Above,

    /// <summary>The metric stays below the threshold for at least the rule's duration.</summary>
    Below,

    /// <summary>The device sends nothing for at least the rule's duration.</summary>
    NoData,
}

/// <summary>A condition on one device that opens an alert, and who hears about it.</summary>
internal sealed class AlertRule : IRecordMetadata, IAudited
{
    public const int MaxRecipients = 10;

    public Guid Id { get; init; }

    public Guid DeviceId { get; init; }

    /// <summary>The metric for <see cref="AlertKind.Above"/> and <see cref="AlertKind.Below"/>; null for <see cref="AlertKind.NoData"/>.</summary>
    public string? Metric { get; set; }

    public AlertKind Kind { get; set; }

    public double? Threshold { get; set; }

    /// <summary>How long the condition must hold before the alert opens.</summary>
    public int ForSeconds { get; set; }

    /// <summary>Email addresses told when an alert opens and when it clears.</summary>
    public string[] Recipients { get; set; } = [];

    public bool Enabled { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string? CreatedBy { get; set; }

    public string? UpdatedBy { get; set; }
}

/// <summary>
/// Where the evaluator got to with one rule. Changes every few seconds, so it lives apart from
/// <see cref="AlertRule"/>, whose changes the audit records.
/// </summary>
internal sealed class AlertRuleState
{
    public Guid RuleId { get; init; }

    /// <summary>Readings up to this time (by the device's clock) have been looked at.</summary>
    public DateTimeOffset? EvaluatedUntil { get; set; }

    /// <summary>When the condition started holding without a break, or null when it does not hold.</summary>
    public DateTimeOffset? ConditionSince { get; set; }
}

/// <summary>
/// One time a rule's condition held long enough. At most one alert per rule is open at a time (a
/// unique index makes sure); it closes itself when the condition clears. Its times are its own, not
/// record metadata: the evaluator opens it at the moment of the reading that crossed the line.
/// </summary>
internal sealed class Alert
{
    public Guid Id { get; init; }

    /// <summary>The rule, or null once the rule is deleted; the alert keeps its own copy of what was watched.</summary>
    public Guid? RuleId { get; set; }

    public Guid DeviceId { get; init; }

    public string? Metric { get; init; }

    public AlertKind Kind { get; init; }

    public double? Threshold { get; init; }

    public int ForSeconds { get; init; }

    public DateTimeOffset OpenedAt { get; init; }

    /// <summary>The reading that opened it; null for <see cref="AlertKind.NoData"/>.</summary>
    public double? OpeningValue { get; init; }

    public DateTimeOffset? ClosedAt { get; set; }

    public DateTimeOffset? AcknowledgedAt { get; set; }

    public string? AcknowledgedBy { get; set; }
}
