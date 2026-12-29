using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Sensors.Api.IntegrationTests;

public sealed class FeatureFlagTests(ApiFactory api)
{
    private string _export = "";

    [Fact]
    public async Task The_export_is_on_by_default()
    {
        using var client = await ClientAsync(api);

        var response = await client.GetAsync(_export, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Turning_the_flag_off_hides_the_export()
    {
        await using var factory = api.WithWebHostBuilder(builder => builder.UseSetting($"FeatureManagement:{FeatureFlags.ReadingExport}", "false"));
        using var client = await ClientAsync(factory);

        var response = await client.GetAsync(_export, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>A signed-in client of <paramref name="app"/>; its token comes from the shared test app.</summary>
    private async Task<HttpClient> ClientAsync(WebApplicationFactory<Program> app)
    {
        var user = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var device = await Monitoring.Monitoring.CreateDeviceAsync(user.Client);
        _export = $"/v1/devices/{device.Device.Id}/export?metric=temperature&from=2026-01-01T00:00:00Z&to=2026-01-02T00:00:00Z";
        user.Client.Dispose();
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user.AccessToken);
        return client;
    }
}
