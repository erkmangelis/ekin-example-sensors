using System.Net;
using System.Net.Http.Json;
using static Sensors.Api.IntegrationTests.Monitoring.Monitoring;

namespace Sensors.Api.IntegrationTests.Monitoring;

/// <summary>Who may see and manage devices, and how device keys behave.</summary>
public sealed class DeviceTests(ApiFactory api) : IAsyncLifetime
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
    public async Task Operators_see_devices_but_cannot_change_them_and_people_without_a_role_see_nothing()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        var operatorUser = await TestUsers.SignInNewUserAsync(api, Roles.Operator);
        var nobody = await TestUsers.SignInNewUserAsync(api);
        var change = new { name = "Renamed", site = "Lab", kind = "Probe", metrics = new[] { new { name = "temperature", unit = "°C", minimum = 0, maximum = 10 } } };

        var seen = await operatorUser.Client.GetFromJsonAsync<List<DeviceResponse>>("/v1/devices", Token);
        Assert.Contains(seen!, device => device.Id == created.Device.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorUser.Client.PutAsJsonAsync($"/v1/devices/{created.Device.Id}", change, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorUser.Client.PostAsync($"/v1/devices/{created.Device.Id}/key", null, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.Client.GetAsync("/v1/devices", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.Client.GetAsync($"/v1/devices/{created.Device.Id}/series?metric=temperature&from=2026-01-01T00:00:00Z&to=2026-01-02T00:00:00Z", Token)).StatusCode);
    }

    [Fact]
    public async Task The_key_is_shown_once_and_lists_show_only_its_hint()
    {
        var created = await CreateDeviceAsync(_admin.Client);

        var read = await _admin.Client.GetStringAsync($"/v1/devices/{created.Device.Id}", Token);

        Assert.StartsWith("dk_", created.Key, StringComparison.Ordinal);
        Assert.DoesNotContain(created.Key, read, StringComparison.Ordinal);
        Assert.Contains(created.Key[..15], read, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rotated_key_replaces_the_old_one_at_once()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        using var oldDevice = DeviceClient(api, created.Key);
        await IngestAsync(oldDevice, ("temperature", Now(), 4));

        var rotated = await (await _admin.Client.PostAsync($"/v1/devices/{created.Device.Id}/key", null, Token)).Content.ReadFromJsonAsync<DeviceKeyResponse>(Token);
        using var newDevice = DeviceClient(api, rotated!.Key);

        Assert.Equal(HttpStatusCode.Unauthorized, (await oldDevice.PostAsJsonAsync("/v1/ingest", Batch(("temperature", Now(), 4)), Token)).StatusCode);
        Assert.Equal(1, (await IngestAsync(newDevice, ("temperature", Now().AddSeconds(1), 5))).Stored);
    }

    [Fact]
    public async Task A_retired_device_keeps_its_history_but_takes_no_readings()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        using var device = DeviceClient(api, created.Key);
        await IngestAsync(device, ("temperature", Now(), 4));

        var retired = await (await _admin.Client.PostAsync($"/v1/devices/{created.Device.Id}/retire", null, Token)).Content.ReadFromJsonAsync<DeviceResponse>(Token);
        var listed = await _admin.Client.GetFromJsonAsync<List<DeviceResponse>>("/v1/devices", Token);
        var withRetired = await _admin.Client.GetFromJsonAsync<List<DeviceResponse>>("/v1/devices?includeRetired=true", Token);

        Assert.NotNull(retired!.RetiredAt);
        Assert.Equal(HttpStatusCode.Unauthorized, (await device.PostAsJsonAsync("/v1/ingest", Batch(("temperature", Now(), 4)), Token)).StatusCode);
        Assert.DoesNotContain(listed!, item => item.Id == created.Device.Id);
        Assert.Contains(withRetired!, item => item.Id == created.Device.Id && item.Metrics[0].Latest!.Value == 4);
    }

    [Fact]
    public async Task A_removed_metric_stops_taking_readings_at_once()
    {
        var created = await CreateDeviceAsync(_admin.Client, "temperature", "humidity");
        using var device = DeviceClient(api, created.Key);
        await IngestAsync(device, ("humidity", Now(), 60));

        var change = new { name = created.Device.Name, site = "Lab", kind = "Probe", metrics = new[] { new { name = "temperature", unit = "°C", minimum = 0, maximum = 10 } } };
        (await _admin.Client.PutAsJsonAsync($"/v1/devices/{created.Device.Id}", change, Token)).EnsureSuccessStatusCode();

        var answer = await IngestAsync(device, ("humidity", Now().AddSeconds(1), 61));
        Assert.Equal(RejectedReason.UnknownMetric, Assert.Single(answer.Rejected).Reason);
    }

    [Fact]
    public async Task Two_devices_cannot_share_a_name_and_bad_metrics_are_refused()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        var metric = new { name = "temperature", unit = "°C", minimum = 0, maximum = 10 };

        var duplicate = await _admin.Client.PostAsJsonAsync("/v1/devices", new { name = created.Device.Name, site = "Lab", kind = "Probe", metrics = new[] { metric } }, Token);
        var badName = await _admin.Client.PostAsJsonAsync("/v1/devices", new { name = $"P {Guid.NewGuid():N}", site = "Lab", kind = "Probe", metrics = new[] { metric with { name = "Temp C" } } }, Token);
        var twice = await _admin.Client.PostAsJsonAsync("/v1/devices", new { name = $"P {Guid.NewGuid():N}", site = "Lab", kind = "Probe", metrics = new[] { metric, metric } }, Token);

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badName.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, twice.StatusCode);
    }

    [Fact]
    public async Task An_api_key_with_the_monitoring_scope_reads_devices_but_changes_nothing()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        var keyResponse = await _admin.Client.PostAsJsonAsync("/v1/api-keys", new { name = "report", scopes = new[] { ApiKeyScopes.MonitoringRead }, expiresInDays = 30 }, Token);
        keyResponse.EnsureSuccessStatusCode();
        var key = (await keyResponse.Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Token))!.Key;
        using var script = api.CreateClient();
        script.DefaultRequestHeaders.Add(ApiKeyAuthenticationHandler.HeaderName, key);

        Assert.Equal(HttpStatusCode.OK, (await script.GetAsync($"/v1/devices/{created.Device.Id}", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await script.PostAsync($"/v1/devices/{created.Device.Id}/retire", null, Token)).StatusCode);
    }
}
