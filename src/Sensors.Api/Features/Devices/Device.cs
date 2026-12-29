namespace Sensors.Api.Features.Devices;

/// <summary>
/// A sensor out in the field: a cold room probe, a power meter, a CO2 sensor. It sends readings on
/// its own with a key of its own (<see cref="DeviceKey"/>), never as a person.
/// </summary>
internal sealed class Device : IRecordMetadata, IAudited
{
    public const int NameMaxLength = 100;
    public const int SiteMaxLength = 100;
    public const int KindMaxLength = 50;
    public const int MaxMetrics = 10;

    public Guid Id { get; init; }

    public required string Name { get; set; }

    /// <summary>Where it is: a building, a room, a greenhouse.</summary>
    public required string Site { get; set; }

    /// <summary>What it is, for people: "Cold room probe", "Power meter".</summary>
    public required string Kind { get; set; }

    /// <summary>When the last batch arrived, by the server's clock. Written straight to the row, at most every few seconds, so it is not audited.</summary>
    public DateTimeOffset? LastSeenAt { get; set; }

    /// <summary>A retired device keeps its history but takes no more readings and raises no alerts.</summary>
    public DateTimeOffset? RetiredAt { get; set; }

    public List<DeviceMetric> Metrics { get; init; } = [];

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string? CreatedBy { get; set; }

    public string? UpdatedBy { get; set; }
}

/// <summary>Something a device measures, with its unit and the range a chart should show.</summary>
internal sealed class DeviceMetric
{
    public const int NameMaxLength = 32;
    public const int UnitMaxLength = 16;

    public Guid DeviceId { get; init; }

    /// <summary>The name the device sends, such as <c>temperature</c>: lowercase letters, digits and <c>_</c>.</summary>
    public required string Name { get; init; }

    public required string Unit { get; set; }

    /// <summary>The usual lowest value, for the chart's scale. Readings outside it are still stored; alerts are for judging them.</summary>
    public double Minimum { get; set; }

    public double Maximum { get; set; }
}

/// <summary>
/// A device's secret, stored as a hash. Kept apart from <see cref="Device"/> so the audit history never
/// records a hash, and so a rotated key leaves a trace of when it was replaced.
/// </summary>
internal sealed class DeviceKey
{
    public Guid Id { get; init; }

    public Guid DeviceId { get; init; }

    /// <summary>The public part of the key, used to find it.</summary>
    public required string LookupId { get; init; }

    public required byte[] SecretHash { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? RevokedAt { get; set; }
}
