using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity.Data;

namespace Sensors.Api.IntegrationTests;

/// <summary>Sign-up is closed; admins add people, who set their own password with an emailed code.</summary>
public sealed partial class TeamTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sign_up_is_closed_unless_the_setting_opens_it()
    {
        using var closed = api.WithWebHostBuilder(builder => builder.UseSetting("Identity:AllowRegistration", "false"));
        using var client = closed.CreateClient();

        var response = await client.PostAsJsonAsync("/v1/auth/register", new RegisterRequest { Email = $"x-{Guid.NewGuid():N}@example.com", Password = TestUsers.Password }, Token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task An_added_member_sets_a_password_with_the_emailed_code_and_has_their_role()
    {
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var email = $"new-{Guid.NewGuid():N}@example.com";

        var added = await admin.Client.PostAsJsonAsync("/v1/admin/team", new { email, role = Roles.Operator }, Token);
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var code = CodePattern().Match(api.Emails.LastMessageTo(email).TextBody).Groups[1].Value;
        using var client = api.CreateClient();
        var reset = await client.PostAsJsonAsync("/v1/auth/resetPassword", new ResetPasswordRequest { Email = email, ResetCode = code, NewPassword = TestUsers.Password }, Token);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);

        var token = await TestUsers.LoginAsync(client, email, TestUsers.Password, Token);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1/devices", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/v1/admin/team", new { email = $"x-{Guid.NewGuid():N}@example.com", role = Roles.Admin }, Token)).StatusCode);
    }

    [Fact]
    public async Task Adding_someone_twice_or_with_an_unknown_role_is_refused()
    {
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var email = $"new-{Guid.NewGuid():N}@example.com";
        (await admin.Client.PostAsJsonAsync("/v1/admin/team", new { email, role = Roles.Operator }, Token)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Conflict, (await admin.Client.PostAsJsonAsync("/v1/admin/team", new { email, role = Roles.Operator }, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Client.PostAsJsonAsync("/v1/admin/team", new { email = $"y-{Guid.NewGuid():N}@example.com", role = "owner" }, Token)).StatusCode);
    }

    [GeneratedRegex(@"the code (\S+)\.")]
    private static partial Regex CodePattern();
}
