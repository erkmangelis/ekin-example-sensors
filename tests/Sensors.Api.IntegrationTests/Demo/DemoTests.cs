using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Sensors.Api.IntegrationTests.Demo;

/// <summary>The public demo: each visitor's copy is theirs alone, and the sample devices work in it.</summary>
public sealed class DemoTests(ApiFactory api) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private WebApplicationFactory<Program> _demo = null!;

    public ValueTask InitializeAsync()
    {
        _demo = api.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Demo:Enabled", "true");
            builder.UseSetting("Demo:MaxSessions", "5");
        });
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _demo.DisposeAsync();

    [Fact]
    public async Task Each_visitor_works_on_a_copy_of_their_own()
    {
        var first = await StartAsync();
        var second = await StartAsync();
        using var firstAdmin = await SignInAsync(first, "admin@example.com");
        using var secondAdmin = await SignInAsync(second, "admin@example.com");

        var created = await firstAdmin.PostAsJsonAsync("/v1/devices", new { name = "Only in the first copy", site = "Lab", kind = "Probe", metrics = new[] { new { name = "temperature", unit = "°C", minimum = 0, maximum = 10 } } }, Token);
        created.EnsureSuccessStatusCode();

        var firstNames = await NamesAsync(firstAdmin);
        var secondNames = await NamesAsync(secondAdmin);
        Assert.Contains("Only in the first copy", firstNames);
        Assert.DoesNotContain("Only in the first copy", secondNames);
        Assert.Contains("Cold room 1", secondNames);
    }

    [Fact]
    public async Task The_sample_devices_send_with_their_keys_into_the_visitors_copy()
    {
        var session = await StartAsync();
        var coldRoom = session.Devices.First(device => device.Name == "Cold room 2");
        using var device = _demo.CreateClient();
        device.DefaultRequestHeaders.Add("X-Demo-Session", session.Id);
        device.DefaultRequestHeaders.Add("X-Device-Key", coldRoom.Key);

        var sent = await device.PostAsJsonAsync("/v1/ingest", Monitoring.Monitoring.Batch(("temperature", Monitoring.Monitoring.Now(), 4.4)), Token);

        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal(1, (await sent.Content.ReadFromJsonAsync<IngestResponse>(Token))!.Stored);
    }

    [Fact]
    public async Task A_copy_starts_with_a_day_of_readings_and_an_open_alert()
    {
        var session = await StartAsync();
        using var admin = await SignInAsync(session, "operator@example.com");

        var alerts = await admin.GetFromJsonAsync<List<AlertResponse>>("/v1/alerts?open=true", Token);
        var now = DateTimeOffset.UtcNow;
        var coldRoom = session.Devices[0].Id;
        var series = await admin.GetFromJsonAsync<SeriesResponse>(
            $"/v1/devices/{coldRoom}/series?metric=temperature&from={Uri.EscapeDataString(now.AddHours(-23).ToString("O"))}&to={Uri.EscapeDataString(now.ToString("O"))}", Token);

        Assert.Contains(alerts!, alert => alert.Kind == AlertKind.NoData);
        Assert.True(series!.Points.Count > 100);
    }

    [Fact]
    public async Task A_request_without_a_live_session_is_refused()
    {
        using var client = _demo.CreateClient();
        client.DefaultRequestHeaders.Add("X-Demo-Session", new string('a', 32));

        var response = await client.GetAsync("/v1/devices", Token);

        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
    }

    private async Task<DemoSession> StartAsync()
    {
        using var client = _demo.CreateClient();
        var response = await client.PostAsync("/v1/demo/sessions", content: null, Token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<DemoSession>(Token))!;
    }

    private async Task<HttpClient> SignInAsync(DemoSession session, string email)
    {
        var client = _demo.CreateClient();
        client.DefaultRequestHeaders.Add("X-Demo-Session", session.Id);
        var login = await client.PostAsJsonAsync("/v1/auth/login", new LoginRequest { Email = email, Password = session.Password }, Token);
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<List<string>> NamesAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<List<DeviceResponse>>("/v1/devices", Token))!.Select(device => device.Name)];

    private sealed record DemoDevice(Guid Id, string Name, string Key);

    private sealed record DemoSession(string Id, string Password, List<DemoDevice> Devices);
}
