using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using static Sensors.Api.IntegrationTests.Monitoring.Monitoring;

namespace Sensors.Api.IntegrationTests.Monitoring;

/// <summary>Rules open alerts from stored readings, tell the recipients once, and close them when the condition clears.</summary>
public sealed class AlertTests(ApiFactory api) : IAsyncLifetime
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
    public async Task A_breach_that_lasts_opens_one_alert_emails_once_and_clears_when_the_value_comes_back()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        var recipient = $"ops-{Guid.NewGuid():N}@example.com";
        await CreateRuleAsync(created.Device.Id, new { kind = "Above", metric = "temperature", threshold = 8, forSeconds = 30, recipients = new[] { recipient } });
        using var device = DeviceClient(api, created.Key);
        var start = Now().AddSeconds(-50);

        // A single short spike does not open it; 40 seconds above 8 does.
        await IngestAsync(device, ("temperature", start, 9), ("temperature", start.AddSeconds(10), 5), ("temperature", start.AddSeconds(20), 9), ("temperature", start.AddSeconds(40), 9.5), ("temperature", start.AddSeconds(60), 9.8));

        var open = await Eventually.HoldsAsync(() => AlertsAsync(created.Device.Id, open: true), alerts => alerts.Count == 1);
        Assert.Equal((start.AddSeconds(60), 9.8), (open[0].OpenedAt, open[0].OpeningValue));
        await Eventually.HoldsAsync(() => Task.FromResult(api.Emails.To(recipient)), emails => emails.Count == 1);
        Assert.StartsWith("Alert: ", api.Emails.To(recipient)[0].Subject, StringComparison.Ordinal);

        await IngestAsync(device, ("temperature", start.AddSeconds(70), 4));

        var all = await Eventually.HoldsAsync(() => AlertsAsync(created.Device.Id, open: false), alerts => alerts.Count == 1 && alerts[0].ClosedAt is not null);
        Assert.Equal(start.AddSeconds(70), all[0].ClosedAt);
        var emails = await Eventually.HoldsAsync(() => Task.FromResult(api.Emails.To(recipient)), items => items.Count == 2);
        Assert.StartsWith("Cleared: ", emails[1].Subject, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_silent_device_opens_a_no_data_alert()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        var rule = await CreateRuleAsync(created.Device.Id, new { kind = "NoData", forSeconds = 60 });
        // The rule was made an hour ago, and the device has never sent anything.
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await db.AlertRules.FindAsync([rule.Id], Token);
            stored!.CreatedAt = DateTimeOffset.UtcNow.AddHours(-1);
            await db.SaveChangesAsync(Token);
        }

        var open = await Eventually.HoldsAsync(() => AlertsAsync(created.Device.Id, open: true), alerts => alerts.Count == 1);
        Assert.Equal(AlertKind.NoData, open[0].Kind);

        using var device = DeviceClient(api, created.Key);
        await IngestAsync(device, ("temperature", Now(), 4));
        await Eventually.HoldsAsync(() => AlertsAsync(created.Device.Id, open: true), alerts => alerts.Count == 0);
    }

    [Fact]
    public async Task Operators_acknowledge_alerts_and_the_first_acknowledgement_stays()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        await CreateRuleAsync(created.Device.Id, new { kind = "Below", metric = "temperature", threshold = 1, forSeconds = 0 });
        using var device = DeviceClient(api, created.Key);
        await IngestAsync(device, ("temperature", Now(), -2));
        var alert = (await Eventually.HoldsAsync(() => AlertsAsync(created.Device.Id, open: true), alerts => alerts.Count == 1))[0];
        var operatorUser = await TestUsers.SignInNewUserAsync(api, Roles.Operator);
        var auditor = await TestUsers.SignInNewUserAsync(api, Roles.Auditor);

        var first = await operatorUser.Client.PostAsync($"/v1/alerts/{alert.Id}/acknowledge", null, Token);
        var second = await _admin.Client.PostAsync($"/v1/alerts/{alert.Id}/acknowledge", null, Token);
        var refused = await auditor.Client.PostAsync($"/v1/alerts/{alert.Id}/acknowledge", null, Token);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(operatorUser.Email, (await second.Content.ReadFromJsonAsync<AlertResponse>(Token))!.AcknowledgedBy);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task Disabling_a_rule_closes_its_open_alert()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        var rule = await CreateRuleAsync(created.Device.Id, new { kind = "Above", metric = "temperature", threshold = 5, forSeconds = 0 });
        using var device = DeviceClient(api, created.Key);
        await IngestAsync(device, ("temperature", Now(), 9));
        await Eventually.HoldsAsync(() => AlertsAsync(created.Device.Id, open: true), alerts => alerts.Count == 1);

        (await _admin.Client.PutAsJsonAsync($"/v1/alert-rules/{rule.Id}", new { kind = "Above", metric = "temperature", threshold = 5, forSeconds = 0, enabled = false }, Token)).EnsureSuccessStatusCode();

        Assert.Empty(await AlertsAsync(created.Device.Id, open: true));
    }

    [Theory]
    [InlineData("{\"kind\":\"Above\",\"forSeconds\":10}")]
    [InlineData("{\"kind\":\"Above\",\"metric\":\"pressure\",\"threshold\":1}")]
    [InlineData("{\"kind\":\"NoData\",\"forSeconds\":10}")]
    [InlineData("{\"kind\":\"Below\",\"metric\":\"temperature\",\"threshold\":1,\"recipients\":[\"not an email\"]}")]
    public async Task Incomplete_rules_are_refused(string body)
    {
        var created = await CreateDeviceAsync(_admin.Client);

        var response = await _admin.Client.PostAsync($"/v1/devices/{created.Device.Id}/rules", new StringContent(body, System.Text.Encoding.UTF8, "application/json"), Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Sending_the_same_alert_email_twice_sends_it_once()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        var recipient = $"ops-{Guid.NewGuid():N}@example.com";
        await CreateRuleAsync(created.Device.Id, new { kind = "Above", metric = "temperature", threshold = 5, forSeconds = 0, recipients = new[] { recipient } });
        using var device = DeviceClient(api, created.Key);
        await IngestAsync(device, ("temperature", Now(), 9));
        var alert = (await Eventually.HoldsAsync(() => AlertsAsync(created.Device.Id, open: true), alerts => alerts.Count == 1))[0];
        await Eventually.HoldsAsync(() => Task.FromResult(api.Emails.To(recipient)), emails => emails.Count == 1);

        // A second delivery of the job, as after a crash.
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AlertEmailJob>().RunAsync(new AlertEmailArgs(alert.Id, Opened: true), Token);
        }

        Assert.Single(api.Emails.To(recipient));
    }

    private async Task<AlertRuleResponse> CreateRuleAsync(Guid deviceId, object rule)
    {
        var response = await _admin.Client.PostAsJsonAsync($"/v1/devices/{deviceId}/rules", rule, Token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AlertRuleResponse>(Token))!;
    }

    private async Task<List<AlertResponse>> AlertsAsync(Guid deviceId, bool open) =>
        (await _admin.Client.GetFromJsonAsync<List<AlertResponse>>($"/v1/alerts?deviceId={deviceId}&open={open}", Token))!;
}
