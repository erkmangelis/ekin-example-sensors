using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Sensors.Api.IntegrationTests;

public sealed class LocalizationTests(ApiFactory api) : IAsyncLifetime
{
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync() => _client = (await TestUsers.SignInNewUserAsync(api, Roles.Admin)).Client;

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Validation_errors_are_in_the_language_the_caller_asks_for()
    {
        var response = await PutInvalidProfileAsync("tr-TR,tr;q=0.9,en;q=0.5");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        // tr-TR falls back to tr; the header says which language the body is in.
        Assert.Equal("tr", Assert.Single(response.Content.Headers.ContentLanguage));
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("Bir veya daha fazla doğrulama hatası oluştu.", problem.GetProperty("title").GetString());
        Assert.Equal("TimeZone alanı zorunludur.", problem.GetProperty("errors").GetProperty("TimeZone")[0].GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("de-DE")]
    public async Task Callers_without_a_supported_language_get_english(string? acceptLanguage)
    {
        var response = await PutInvalidProfileAsync(acceptLanguage);

        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("One or more validation errors occurred.", problem.GetProperty("title").GetString());
        Assert.Equal("The TimeZone field is required.", problem.GetProperty("errors").GetProperty("TimeZone")[0].GetString());
    }

    [Fact]
    public async Task Problems_the_framework_writes_are_translated_too()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/devices/{Guid.NewGuid()}");
        request.Headers.AcceptLanguage.ParseAdd("tr");

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("Bulunamadı", problem.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Turkish_callers_still_get_numbers_with_a_decimal_point()
    {
        // Only messages change language. With a Turkish culture, 4.25 would be written 4,25 and break the CSV.
        var created = await Monitoring.Monitoring.CreateDeviceAsync(_client);
        using var device = Monitoring.Monitoring.DeviceClient(api, created.Key);
        var now = Monitoring.Monitoring.Now();
        await Monitoring.Monitoring.IngestAsync(device, ("temperature", now, 4.25));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/devices/{created.Device.Id}/export?metric=temperature&from={Uri.EscapeDataString(now.AddMinutes(-1).ToString("O"))}&to={Uri.EscapeDataString(now.AddMinutes(1).ToString("O"))}");
        request.Headers.AcceptLanguage.ParseAdd("tr");

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.EndsWith(",4.25", (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).TrimEnd(), StringComparison.Ordinal);
    }

    private async Task<HttpResponseMessage> PutInvalidProfileAsync(string? acceptLanguage)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/v1/me/profile") { Content = JsonContent.Create(new { timeZone = (string?)null, locale = "en", theme = "system" }) };
        if (acceptLanguage is not null)
        {
            request.Headers.AcceptLanguage.ParseAdd(acceptLanguage);
        }

        return await _client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
