using System.ComponentModel.DataAnnotations;

namespace Sensors.Api.Features.Devices;

public sealed record MetricInput : IValidatableObject
{
    /// <summary>The name the device sends: lowercase letters, digits and underscores, starting with a letter.</summary>
    [Required]
    [RegularExpression("^[a-z][a-z0-9_]*$", ErrorMessage = "Use lowercase letters, digits and underscores, starting with a letter.")]
    [StringLength(DeviceMetric.NameMaxLength, MinimumLength = 1)]
    public string Name { get; init; } = "";

    [StringLength(DeviceMetric.UnitMaxLength)]
    public string Unit { get; init; } = "";

    [Required]
    public double? Minimum { get; init; }

    [Required]
    public double? Maximum { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Minimum is { } min && Maximum is { } max && !(min < max && double.IsFinite(min) && double.IsFinite(max)))
        {
            yield return new ValidationResult("The minimum must be below the maximum.", [nameof(Minimum), nameof(Maximum)]);
        }
    }
}

public sealed record DeviceRequest : IValidatableObject
{
    [Required]
    [StringLength(Device.NameMaxLength, MinimumLength = 1)]
    public string Name { get; init; } = "";

    [Required]
    [StringLength(Device.SiteMaxLength, MinimumLength = 1)]
    public string Site { get; init; } = "";

    [Required]
    [StringLength(Device.KindMaxLength, MinimumLength = 1)]
    public string Kind { get; init; } = "";

    [Required]
    [MinLength(1)]
    [MaxLength(Device.MaxMetrics)]
    public IReadOnlyList<MetricInput> Metrics { get; init; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Metrics.Select(metric => metric.Name).Distinct(StringComparer.Ordinal).Count() != Metrics.Count)
        {
            yield return new ValidationResult("Each metric needs a name of its own.", [nameof(Metrics)]);
        }
    }
}

public sealed record MetricResponse(string Name, string Unit, double Minimum, double Maximum, LatestValue? Latest);

/// <summary>A device as the dashboard shows it.</summary>
/// <param name="Id">The device.</param>
/// <param name="Name">Its name.</param>
/// <param name="Site">Where it is.</param>
/// <param name="Kind">What it is.</param>
/// <param name="LastSeenAt">When its last batch arrived.</param>
/// <param name="Online">A batch arrived in the last <see cref="DeviceEndpoints.OnlineSeconds"/> seconds.</param>
/// <param name="RetiredAt">When it was retired, or null.</param>
/// <param name="KeyHint">What its current key starts with, or null when it has none.</param>
/// <param name="OpenAlerts">Alerts open on this device now.</param>
/// <param name="Metrics">What it measures, with each metric's latest value.</param>
public sealed record DeviceResponse(
    Guid Id,
    string Name,
    string Site,
    string Kind,
    DateTimeOffset? LastSeenAt,
    bool Online,
    DateTimeOffset? RetiredAt,
    string? KeyHint,
    int OpenAlerts,
    IReadOnlyList<MetricResponse> Metrics);

/// <summary>A device's key, shown this once. Put it in the device's configuration; it cannot be shown again.</summary>
public sealed record DeviceKeyResponse(string Key, DeviceResponse Device);

public sealed record SeriesQueryParameters : IValidatableObject
{
    [Required]
    [StringLength(DeviceMetric.NameMaxLength, MinimumLength = 1)]
    public string? Metric { get; init; }

    [Required]
    public DateTimeOffset? From { get; init; }

    [Required]
    public DateTimeOffset? To { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (From >= To)
        {
            yield return new ValidationResult("From must be before to.", [nameof(From), nameof(To)]);
        }
        else if (To - From > TimeSpan.FromDays(DeviceEndpoints.MaxRangeDays))
        {
            yield return new ValidationResult($"Ask for at most {DeviceEndpoints.MaxRangeDays} days at a time.", [nameof(From), nameof(To)]);
        }
    }
}
