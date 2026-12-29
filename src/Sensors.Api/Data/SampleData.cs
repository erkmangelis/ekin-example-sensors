using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Sensors.Api.Data;

/// <summary>A sample account, for the development seed and the demo's one-click sign-in.</summary>
public sealed record SampleAccount(string Email, string Role, string Description);

/// <summary>
/// How a sample metric moves: a daily wave plus noise, the same formula on the server (history) and in
/// the demo's simulated devices (live), so the live line carries on where the history ends.
/// </summary>
public sealed record MetricProfile(string Metric, double Base, double Amplitude, double PeriodMinutes, double Noise);

/// <summary>A sample device, its profile per metric, and whether it is sending now.</summary>
public sealed record SampleDevice(Guid Id, string Name, string Site, string Kind, IReadOnlyList<MetricProfile> Profiles, bool Silent);

/// <summary>
/// The sample monitoring setup: a small food distributor's cold rooms, server room, greenhouse and
/// office. The fixed part (accounts, devices, keys, rules) goes in once; the readings and alerts are
/// laid down relative to "now" by <see cref="FillHistoryAsync"/>, so the charts never show a gap.
/// </summary>
internal static class SampleData
{
    public const string AlertRecipient = "ops@example.com";

    public static readonly IReadOnlyList<SampleAccount> Accounts =
    [
        new("admin@example.com", Roles.Admin, "Adds devices, sets alert rules, adds people"),
        new("operator@example.com", Roles.Operator, "Watches the dashboard and acknowledges alerts"),
    ];

    public static readonly IReadOnlyList<SampleDevice> Devices =
    [
        new(Guid.Parse("0193f0a0-0000-7000-8000-000000000001"), "Cold room 1", "Warehouse", "Cold room probe",
            [new("temperature", 3.5, 0.8, 90, 0.15), new("humidity", 78, 4, 240, 0.8)], Silent: false),
        new(Guid.Parse("0193f0a0-0000-7000-8000-000000000002"), "Cold room 2", "Warehouse", "Cold room probe",
            [new("temperature", 4.2, 0.6, 75, 0.12)], Silent: false),
        new(Guid.Parse("0193f0a0-0000-7000-8000-000000000003"), "Freezer", "Warehouse", "Freezer probe",
            [new("temperature", -19, 0.7, 60, 0.2)], Silent: true),
        new(Guid.Parse("0193f0a0-0000-7000-8000-000000000004"), "Server room", "Office", "Climate sensor",
            [new("temperature", 22.5, 1.2, 1440, 0.2), new("humidity", 41, 3, 1440, 0.6)], Silent: false),
        new(Guid.Parse("0193f0a0-0000-7000-8000-000000000005"), "Meeting room", "Office", "Air quality sensor",
            [new("co2", 720, 260, 480, 25), new("temperature", 21.5, 1, 1440, 0.15)], Silent: false),
        new(Guid.Parse("0193f0a0-0000-7000-8000-000000000006"), "Main meter", "Warehouse", "Power meter",
            [new("power", 18, 7, 1440, 0.6)], Silent: false),
    ];

    private static readonly Dictionary<string, (string Unit, double Min, double Max)> _metricInfo = new(StringComparer.Ordinal)
    {
        ["temperature"] = ("°C", -25, 35),
        ["humidity"] = ("%", 0, 100),
        ["co2"] = ("ppm", 400, 2000),
        ["power"] = ("kW", 0, 40),
    };

    /// <summary>The value of a profile at a moment, without noise: the simulator adds its own.</summary>
    public static double Wave(MetricProfile profile, DateTimeOffset at) =>
        profile.Base + profile.Amplitude * Math.Sin(2 * Math.PI * (at.ToUnixTimeMilliseconds() / 60_000.0) / profile.PeriodMinutes);

    /// <summary>Accounts, devices, keys and rules. Returns each device's key, which only this run ever sees.</summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> SeedFixedAsync(AppDbContext db, UserManager<AppUser> users, string password, TimeProvider time, CancellationToken cancellationToken)
    {
        foreach (var account in Accounts)
        {
            if (await users.FindByEmailAsync(account.Email) is not null)
            {
                continue;
            }

            var user = new AppUser { UserName = account.Email, Email = account.Email, EmailConfirmed = true };
            var created = await users.CreateAsync(user, password);
            if (!created.Succeeded)
            {
                throw new InvalidOperationException($"Could not create {account.Email}: {string.Join("; ", created.Errors.Select(error => error.Description))}");
            }

            await users.AddToRoleAsync(user, account.Role);
        }

        var now = time.GetUtcNow();
        var keys = new Dictionary<Guid, string>();
        foreach (var sample in Devices)
        {
            var device = new Device { Id = sample.Id, Name = sample.Name, Site = sample.Site, Kind = sample.Kind, CreatedAt = now.AddDays(-30) };
            device.Metrics.AddRange(sample.Profiles.Select(profile => new DeviceMetric
            {
                DeviceId = sample.Id,
                Name = profile.Metric,
                Unit = _metricInfo[profile.Metric].Unit,
                Minimum = profile.Metric == "temperature" ? Math.Floor(profile.Base - 6) : _metricInfo[profile.Metric].Min,
                Maximum = profile.Metric == "temperature" ? Math.Ceiling(profile.Base + 6) : _metricInfo[profile.Metric].Max,
            }));
            db.Devices.Add(device);
            var (key, lookupId, hash) = DeviceKeyFormat.Generate();
            db.DeviceKeys.Add(new DeviceKey { Id = Guid.CreateVersion7(now), DeviceId = sample.Id, LookupId = lookupId, SecretHash = hash, CreatedAt = now.AddDays(-30) });
            keys[sample.Id] = key;
        }

        AddRule(Devices[0].Id, AlertKind.Above, "temperature", 6, 120);
        AddRule(Devices[1].Id, AlertKind.Above, "temperature", 6, 120);
        AddRule(Devices[2].Id, AlertKind.Above, "temperature", -15, 300);
        AddRule(Devices[2].Id, AlertKind.NoData, null, null, 600);
        AddRule(Devices[3].Id, AlertKind.Above, "temperature", 27, 60);
        AddRule(Devices[4].Id, AlertKind.Above, "co2", 1200, 300);
        AddRule(Devices[5].Id, AlertKind.NoData, null, null, 300);
        await db.SaveChangesAsync(cancellationToken);
        return keys;

        void AddRule(Guid deviceId, AlertKind kind, string? metric, double? threshold, int seconds) => db.AlertRules.Add(new AlertRule
        {
            Id = Guid.CreateVersion7(now),
            DeviceId = deviceId,
            Kind = kind,
            Metric = metric,
            Threshold = threshold,
            ForSeconds = seconds,
            Recipients = [AlertRecipient],
            CreatedAt = now.AddDays(-30),
        });
    }

    /// <summary>
    /// A day of readings, one a minute, up to <paramref name="now"/>, written by the database in one
    /// statement per metric; then the rollups, the devices' last-seen times and two past alerts. The
    /// silent freezer stopped three hours ago, so its no-data alert is open.
    /// </summary>
    public static async Task FillHistoryAsync(AppDbContext db, ReadingsDbContext readings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var end = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero);
        var start = end.AddDays(-1);
        foreach (var device in Devices)
        {
            var stop = device.Silent ? end.AddHours(-3) : end;
            foreach (var profile in device.Profiles)
            {
                // The same wave as Wave(), plus noise. Last night's cold room 1 door spike is laid on top.
                var spike = device.Id == Devices[0].Id && profile.Metric == "temperature";
                var spikeFrom = end.AddHours(-14);
                var spikeTo = spikeFrom.AddMinutes(25);
                var (metricBase, amplitude, period, noise) = (profile.Base, profile.Amplitude, profile.PeriodMinutes, profile.Noise);
                await readings.Database.ExecuteSqlAsync(
                    $"""
                    INSERT INTO "Readings" ("DeviceId", "Metric", "Time", "Value")
                    SELECT {device.Id}, {profile.Metric}, t,
                           round(({metricBase} + {amplitude} * sin(2 * pi() * (extract(epoch FROM t) / 60.0) / {period})
                                  + {noise} * (random() * 2 - 1)
                                  + CASE WHEN {spike} AND t >= {spikeFrom} AND t < {spikeTo} THEN 4.5 ELSE 0 END)::numeric, 2)::double precision
                    FROM generate_series({start}, {stop}, INTERVAL '1 minute') AS t
                    ON CONFLICT DO NOTHING
                    """,
                    cancellationToken);
            }

            await db.Devices.Where(item => item.Id == device.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.LastSeenAt, stop), cancellationToken);
        }

        // The rules have looked at the history already: without this, the first evaluation would
        // replay the whole day and raise last night's alert a second time, with its emails.
        foreach (var ruleId in await db.AlertRules.Where(rule => rule.Kind != AlertKind.NoData).Select(rule => rule.Id).ToListAsync(cancellationToken))
        {
            db.AlertRuleStates.Add(new AlertRuleState { RuleId = ruleId, EvaluatedUntil = end });
        }

        var coldRoomRule = await db.AlertRules.Where(rule => rule.DeviceId == Devices[0].Id).Select(rule => rule.Id).FirstAsync(cancellationToken);
        var freezerRule = await db.AlertRules.Where(rule => rule.DeviceId == Devices[2].Id && rule.Kind == AlertKind.NoData).Select(rule => rule.Id).FirstAsync(cancellationToken);
        var opened = end.AddHours(-14).AddMinutes(4);
        var admin = await db.Users.Where(user => user.Email == Accounts[0].Email).Select(user => user.Id).FirstOrDefaultAsync(cancellationToken);
        db.Alerts.Add(new Alert
        {
            Id = Guid.CreateVersion7(opened),
            RuleId = coldRoomRule,
            DeviceId = Devices[0].Id,
            Metric = "temperature",
            Kind = AlertKind.Above,
            Threshold = 6,
            ForSeconds = 120,
            OpenedAt = opened,
            OpeningValue = 7.9,
            ClosedAt = opened.AddMinutes(21),
            AcknowledgedAt = opened.AddMinutes(6),
            AcknowledgedBy = admin,
        });
        var silentFrom = end.AddHours(-3);
        db.Alerts.Add(new Alert
        {
            Id = Guid.CreateVersion7(silentFrom.AddSeconds(600)),
            RuleId = freezerRule,
            DeviceId = Devices[2].Id,
            Kind = AlertKind.NoData,
            ForSeconds = 600,
            OpenedAt = silentFrom.AddSeconds(600),
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>For log lines and tests: an invariant number.</summary>
    public static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
