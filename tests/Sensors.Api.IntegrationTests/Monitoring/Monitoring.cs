using System.Net.Http.Json;

namespace Sensors.Api.IntegrationTests.Monitoring;

/// <summary>Devices and readings for tests: each device has a unique name, so tests never meet each other's.</summary>
internal static class Monitoring
{
    public static async Task<DeviceKeyResponse> CreateDeviceAsync(HttpClient admin, params string[] metrics)
    {
        metrics = metrics.Length == 0 ? ["temperature"] : metrics;
        var response = await admin.PostAsJsonAsync("/v1/devices", new
        {
            name = $"Probe {Guid.NewGuid():N}",
            site = "Lab",
            kind = "Test probe",
            metrics = metrics.Select(metric => new { name = metric, unit = "°C", minimum = 0, maximum = 10 }),
        }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<DeviceKeyResponse>(TestContext.Current.CancellationToken))!;
    }

    /// <summary>A client that sends readings with a device key, and no person's sign-in.</summary>
    public static HttpClient DeviceClient(ApiFactory api, string key)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add(DeviceAuthenticationHandler.HeaderName, key);
        return client;
    }

    public static async Task<IngestResponse> IngestAsync(HttpClient device, params (string Metric, DateTimeOffset Time, double Value)[] readings)
    {
        var response = await device.PostAsJsonAsync("/v1/ingest", Batch(readings), TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<IngestResponse>(TestContext.Current.CancellationToken))!;
    }

    public static object Batch(params (string Metric, DateTimeOffset Time, double Value)[] readings) =>
        new { readings = readings.Select(reading => new { metric = reading.Metric, time = reading.Time, value = reading.Value }) };

    /// <summary>Now, to the whole second, so readings land on clean times.</summary>
    public static DateTimeOffset Now()
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
    }
}
