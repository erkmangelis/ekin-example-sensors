using System.ComponentModel.DataAnnotations;
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace Sensors.Api.Features.Auth;

public sealed record AddTeamMemberRequest
{
    [Required]
    [EmailAddress]
    [StringLength(254)]
    public string Email { get; init; } = "";

    /// <summary>One of <see cref="Roles.All"/>.</summary>
    [Required]
    public string Role { get; init; } = "";
}

/// <summary>
/// Adding people when sign-up is closed (see <see cref="ClosedRegistration"/>). Without organizations Ekin
/// has no invitations, so an admin makes the account here, with a role and no password, and the person
/// gets an email with a code that sets one through Identity's own <c>/v1/auth/resetPassword</c>.
/// </summary>
internal static class TeamEndpoints
{
    public static RouteGroupBuilder MapTeamEndpoints(this IEndpointRouteBuilder admin)
    {
        var team = admin.MapGroup("/team");
        team.MapPost("/", AddAsync)
            .RequirePermission(Permissions.UsersManageRoles)
            .WithName("AddTeamMember")
            .WithSummary("Make an account with a role and email the person a code to set their password");
        return team;
    }

    private static async Task<Results<Created<AdminUserResponse>, ValidationProblem, ProblemHttpResult>> AddAsync(
        AddTeamMemberRequest request,
        HttpContext http,
        UserManager<AppUser> users,
        EmailTemplates templates,
        IEmailTransport email,
        CancellationToken cancellationToken)
    {
        if (!Roles.All.Contains(request.Role, StringComparer.Ordinal))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(AddTeamMemberRequest.Role)] = [$"Unknown role. Known roles: {string.Join(", ", Roles.All)}."],
            });
        }

        var address = request.Email.Trim();
        if (await users.FindByEmailAsync(address) is not null)
        {
            return TypedResults.Problem(
                "Someone with this email is already on the team.",
                statusCode: StatusCodes.Status409Conflict,
                title: "Already on the team",
                extensions: new Dictionary<string, object?> { ["code"] = "member_exists" });
        }

        // The admin typed the address and the person proves it by using the emailed code, so it counts as confirmed.
        var user = new AppUser { UserName = address, Email = address, EmailConfirmed = true };
        var created = await users.CreateAsync(user);
        if (!created.Succeeded)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(AddTeamMemberRequest.Email)] = [.. created.Errors.Select(error => error.Description)],
            });
        }

        await users.AddToRoleAsync(user, request.Role);
        // The same code format Identity's forgotPassword sends, so resetPassword accepts it.
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        await email.SendAsync(templates.TeamInvitation(address, request.Role, code), cancellationToken);

        return TypedResults.Created(
            ApiVersions.PathFor(http, "admin/users"),
            new AdminUserResponse(user.Id, user.Email, user.EmailConfirmed, LockedOut: false, [request.Role]));
    }
}
