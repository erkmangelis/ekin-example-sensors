using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using static Sensors.Api.IntegrationTests.Monitoring.Monitoring;

namespace Sensors.Api.IntegrationTests;

/// <summary>Changes to devices and alert rules are in the audit history; device keys never are.</summary>
public sealed class AuditTests(ApiFactory api) : IAsyncLifetime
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
    public async Task A_devices_history_records_each_change_with_its_values_before_and_after()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        var site = $"Site {Guid.NewGuid():N}";
        var change = new { name = created.Device.Name, site, kind = "Test probe", metrics = new[] { new { name = "temperature", unit = "°C", minimum = 0, maximum = 10 } } };
        (await _admin.Client.PutAsJsonAsync($"/v1/devices/{created.Device.Id}", change, Token)).EnsureSuccessStatusCode();

        var history = await HistoryAsync(_admin.Client, nameof(Device), created.Device.Id);

        Assert.Equal(["Updated", "Created"], history.Select(entry => entry.Action));
        var moved = history[0].Changes.GetProperty("Site");
        Assert.Equal(("Lab", site), (moved.GetProperty("from").GetString(), moved.GetProperty("to").GetString()));
        Assert.Equal(_admin.Email, await EmailOfAsync(history[0].ActorId));
    }

    [Fact]
    public async Task Rotating_a_key_leaves_no_hash_or_key_in_the_history()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        var rotated = await (await _admin.Client.PostAsync($"/v1/devices/{created.Device.Id}/key", null, Token)).Content.ReadFromJsonAsync<DeviceKeyResponse>(Token);

        var all = await _admin.Client.GetStringAsync($"/v1/admin/audit?entityId={created.Device.Id}", Token);
        var keys = await _admin.Client.GetFromJsonAsync<PagedResult<AdminAuditEntryResponse>>($"/v1/admin/audit?entityType={nameof(DeviceKey)}", Token);

        Assert.DoesNotContain(rotated!.Key[3..15], all, StringComparison.Ordinal);
        Assert.Empty(keys!.Items);
    }

    [Fact]
    public async Task Auditors_read_the_whole_history_and_operators_cannot()
    {
        var created = await CreateDeviceAsync(_admin.Client);
        var auditor = await TestUsers.SignInNewUserAsync(api, Roles.Auditor);
        var operatorUser = await TestUsers.SignInNewUserAsync(api, Roles.Operator);

        var entries = await HistoryAsync(auditor.Client, nameof(Device), created.Device.Id);
        var forbidden = await operatorUser.Client.GetAsync("/v1/admin/audit", Token);

        Assert.Equal(["Created"], entries.Select(entry => entry.Action));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    private static async Task<IReadOnlyList<AdminAuditEntryResponse>> HistoryAsync(HttpClient client, string type, Guid id) =>
        (await client.GetFromJsonAsync<PagedResult<AdminAuditEntryResponse>>($"/v1/admin/audit?entityType={type}&entityId={id}", Token))!.Items;

    private async Task<string?> EmailOfAsync(string? userId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<AppUser>>();
        return (await users.FindByIdAsync(userId!))?.Email;
    }
}
