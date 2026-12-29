using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Sensors.Api.IntegrationTests.Caching;

public sealed class CachingTests(ApiFactory api) : IAsyncLifetime
{
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync() => _client = (await TestUsers.SignInNewUserAsync(api, Roles.Admin)).Client;

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_device_key_is_cached_but_revoking_it_takes_effect_at_once()
    {
        var created = await Sensors.Api.IntegrationTests.Monitoring.Monitoring.CreateDeviceAsync(_client);
        using var device = Sensors.Api.IntegrationTests.Monitoring.Monitoring.DeviceClient(api, created.Key);
        var now = Sensors.Api.IntegrationTests.Monitoring.Monitoring.Now();
        await Sensors.Api.IntegrationTests.Monitoring.Monitoring.IngestAsync(device, ("temperature", now, 4));

        // The key's row changes behind the cache's back: the cached entry still lets the device in.
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.DeviceKeys.Where(key => key.DeviceId == created.Device.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(key => key.RevokedAt, DateTimeOffset.UtcNow), TestContext.Current.CancellationToken);
        }

        var cached = await device.PostAsJsonAsync("/v1/ingest", Sensors.Api.IntegrationTests.Monitoring.Monitoring.Batch(("temperature", now.AddSeconds(1), 4)), TestContext.Current.CancellationToken);
        (await _client.PostAsync($"/v1/devices/{created.Device.Id}/retire", null, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        var revoked = await device.PostAsJsonAsync("/v1/ingest", Sensors.Api.IntegrationTests.Monitoring.Monitoring.Batch(("temperature", now.AddSeconds(2), 4)), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, cached.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    [Fact]
    public async Task The_openapi_document_is_output_cached()
    {
        await using var factory = api.WithWebHostBuilder(builder => builder.UseSetting("Api:ExposeOpenApi", "true"));
        using var client = factory.CreateClient();

        var first = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
        var second = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

        first.EnsureSuccessStatusCode();
        Assert.Null(first.Headers.Age);
        // Age is set only on a response served from the output cache.
        Assert.NotNull(second.Headers.Age);
        Assert.Equal(await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}
