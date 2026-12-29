using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Sensors.Api.IntegrationTests.Monitoring.Monitoring;

namespace Sensors.Api.IntegrationTests;

public sealed class RecordMetadataTests(ApiFactory api)
{
    [Fact]
    public async Task Saves_record_who_created_and_who_last_changed_a_device()
    {
        var first = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var second = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var created = await CreateDeviceAsync(first.Client);
        var change = new { name = created.Device.Name, site = "Changed", kind = "Probe", metrics = new[] { new { name = "temperature", unit = "°C", minimum = 0, maximum = 10 } } };
        (await System.Net.Http.Json.HttpClientJsonExtensions.PutAsJsonAsync(second.Client, $"/v1/devices/{created.Device.Id}", change, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.Devices.AsNoTracking().SingleAsync(row => row.Id == created.Device.Id, TestContext.Current.CancellationToken);
        var ids = await db.Users.Where(user => user.Email == first.Email || user.Email == second.Email).ToDictionaryAsync(user => user.Email!, user => user.Id, TestContext.Current.CancellationToken);

        Assert.Equal(ids[first.Email], stored.CreatedBy);
        Assert.Equal(ids[second.Email], stored.UpdatedBy);
        Assert.True(stored.UpdatedAt > stored.CreatedAt);
    }
}
