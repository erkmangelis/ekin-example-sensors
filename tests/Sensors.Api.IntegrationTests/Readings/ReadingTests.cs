using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static Sensors.Api.IntegrationTests.Monitoring.Monitoring;

namespace Sensors.Api.IntegrationTests.Readings;

/// <summary>Devices send readings with their own key; charts read them back at the right detail.</summary>
public sealed class ReadingTests(ApiFactory api) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private TestUser _admin = null!;

    public async ValueTask InitializeAsync() => _admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);

    public ValueTask DisposeAsync()
    {
        _admin.Client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_batch_is_stored_once_even_when_it_is_sent_again()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        using var device = DeviceClient(api, created.Key);
        var now = Now();
        (string, DateTimeOffset, double)[] batch = [("temperature", now.AddSeconds(-2), 4.1), ("temperature", now.AddSeconds(-1), 4.2)];

        var first = await IngestAsync(device, batch);
        var again = await IngestAsync(device, batch);

        Assert.Equal((2, 2), (first.Received, first.Stored));
        Assert.Equal((2, 0), (again.Received, again.Stored));
    }

    [Fact]
    public async Task Unknown_metrics_and_readings_from_the_future_or_too_long_ago_are_refused_one_by_one()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        using var device = DeviceClient(api, created.Key);
        var now = Now();

        var answer = await IngestAsync(device, ("temperature", now, 4), ("pressure", now, 1), ("temperature", now.AddHours(1), 4), ("temperature", now.AddDays(-30), 4));

        Assert.Equal(1, answer.Stored);
        Assert.Equal([(1, RejectedReason.UnknownMetric), (2, RejectedReason.InFuture), (3, RejectedReason.TooOld)], answer.Rejected.Select(item => (item.Index, item.Reason)));
    }

    [Fact]
    public async Task Only_a_device_key_sends_readings()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        using var anonymous = api.CreateClient();
        using var wrongKey = DeviceClient(api, created.Key[..^4] + "AAAA");
        var batch = Batch(("temperature", Now(), 4));

        // A person's sign-in, even an admin's, is not a device.
        Assert.Equal(HttpStatusCode.Unauthorized, (await _admin.Client.PostAsJsonAsync("/v1/ingest", batch, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/v1/ingest", batch, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await wrongKey.PostAsJsonAsync("/v1/ingest", batch, Token)).StatusCode);
    }

    [Fact]
    public async Task A_device_key_reaches_nothing_but_ingestion()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        using var device = DeviceClient(api, created.Key);

        Assert.Equal(HttpStatusCode.Unauthorized, (await device.GetAsync("/v1/devices", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await device.GetAsync("/v1/alerts", Token)).StatusCode);
    }

    [Fact]
    public async Task An_empty_or_oversized_batch_is_refused()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        using var device = DeviceClient(api, created.Key);
        var now = Now();

        var empty = await device.PostAsJsonAsync("/v1/ingest", new { readings = Array.Empty<object>() }, Token);
        var oversized = await device.PostAsJsonAsync("/v1/ingest", Batch([.. Enumerable.Range(0, IngestRequest.MaxReadings + 1).Select(i => ("temperature", now.AddSeconds(-i), 1.0))]), Token);

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, oversized.StatusCode);
    }

    [Fact]
    public async Task A_device_that_sends_shows_its_latest_values_and_is_online()
    {
        var created = await CreateDeviceAsync(_admin.Client, "temperature", "humidity");
        using var device = DeviceClient(api, created.Key);
        var now = Now();
        await IngestAsync(device, ("temperature", now.AddSeconds(-5), 3.0), ("temperature", now, 3.5), ("humidity", now, 70));

        var read = await _admin.Client.GetFromJsonAsync<DeviceResponse>($"/v1/devices/{created.Device.Id}", Token);

        Assert.True(read!.Online);
        Assert.Equal([("humidity", 70.0), ("temperature", 3.5)], read.Metrics.Select(metric => (metric.Name, metric.Latest!.Value)));
    }

    [Fact]
    public async Task A_short_chart_reads_raw_readings_in_buckets()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        using var device = DeviceClient(api, created.Key);
        var start = Now().AddMinutes(-30);
        await IngestAsync(device, [.. Enumerable.Range(0, 30).Select(minute => ("temperature", start.AddMinutes(minute), (double)minute))]);

        var series = await SeriesAsync(created.Device.Id, start, start.AddMinutes(30));

        Assert.Equal(SeriesSource.Raw, series.Source);
        Assert.Equal(6, series.StepSeconds);
        Assert.Equal(30, series.Points.Sum(point => point.Count));
        Assert.Equal((0, 29), (series.Points.Min(point => point.Minimum), series.Points.Max(point => point.Maximum)));
    }

    [Fact]
    public async Task A_long_chart_reads_minute_summaries_that_the_rollup_made_and_running_it_again_changes_nothing()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        using var device = DeviceClient(api, created.Key);
        var start = Now().AddHours(-2);
        start = new DateTimeOffset(start.UtcTicks - (start.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero);
        // Two readings a minute for an hour: 10 and 20, so each minute averages 15.
        await IngestAsync(device, [.. Enumerable.Range(0, 60).SelectMany(minute => new[] { ("temperature", start.AddMinutes(minute), 10.0), ("temperature", start.AddMinutes(minute).AddSeconds(30), 20.0) })]);

        await RollUpAsync();
        await RollUpAsync();
        var series = await SeriesAsync(created.Device.Id, start.AddDays(-1), start.AddHours(1));

        Assert.Equal(SeriesSource.Minute, series.Source);
        Assert.Equal(120, series.Points.Sum(point => point.Count));
        Assert.All(series.Points, point => Assert.Equal(15, point.Average, 6));
        Assert.Equal((10, 20), (series.Points.Min(point => point.Minimum), series.Points.Max(point => point.Maximum)));
    }

    [Fact]
    public async Task Exported_csv_has_one_line_per_reading()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        using var device = DeviceClient(api, created.Key);
        var now = Now();
        await IngestAsync(device, ("temperature", now.AddSeconds(-1), 4.25), ("temperature", now, 4.5));

        var response = await _admin.Client.GetAsync($"/v1/devices/{created.Device.Id}/export?metric=temperature&{Range(now.AddMinutes(-1), now.AddMinutes(1))}", Token);

        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        var lines = (await response.Content.ReadAsStringAsync(Token)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("time,value", lines[0]);
        Assert.Equal(["4.25", "4.5"], lines.Skip(1).Select(line => line.Split(',')[1]));
    }

    [Theory]
    [InlineData("from=2026-01-02T00:00:00Z&to=2026-01-01T00:00:00Z")]
    [InlineData("from=2024-01-01T00:00:00Z&to=2026-01-01T00:00:00Z")]
    [InlineData("from=2026-01-01T00:00:00Z")]
    public async Task A_backwards_too_long_or_open_range_is_refused(string range)
    {
        var created = await CreateDeviceAsync(_admin.Client);

        var response = await _admin.Client.GetAsync($"/v1/devices/{created.Device.Id}/series?metric=temperature&{range}", Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Retention_drops_each_table_after_its_own_period()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        var id = created.Device.Id;
        var now = DateTimeOffset.UtcNow;
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ReadingsDbContext>();
            // Ingestion refuses readings this old, so they are written straight to the table.
            db.Readings.AddRange(new Reading { DeviceId = id, Metric = "temperature", Time = now.AddDays(-10), Value = 1 }, new Reading { DeviceId = id, Metric = "temperature", Time = now.AddMinutes(-5), Value = 2 });
            await db.SaveChangesAsync(Token);
            var retention = api.Services.GetServices<IHostedService>().OfType<ReadingsRetentionLoop>().Single();
            await retention.DropExpiredAsync(db, Token);
        }

        await using var check = api.Services.CreateAsyncScope();
        var left = await check.ServiceProvider.GetRequiredService<ReadingsDbContext>().Readings
            .Where(reading => reading.DeviceId == id && reading.Time > now.AddDays(-30)).Select(reading => reading.Value).ToListAsync(Token);
        Assert.Equal([2.0], left);
    }

    private async Task RollUpAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ReadingRollupJob>().RollUpAsync(scope.ServiceProvider.GetRequiredService<ReadingsDbContext>(), Token);
    }

    private async Task<SeriesResponse> SeriesAsync(Guid deviceId, DateTimeOffset from, DateTimeOffset to) =>
        (await _admin.Client.GetFromJsonAsync<SeriesResponse>($"/v1/devices/{deviceId}/series?metric=temperature&{Range(from, to)}", Token))!;

    private static string Range(DateTimeOffset from, DateTimeOffset to) =>
        $"from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}";
}
