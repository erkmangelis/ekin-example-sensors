namespace Sensors.Api.Features.Auth;

/// <summary>
/// The team is made by an admin (see TeamEndpoints), so nobody may sign up through
/// <c>POST /v1/auth/register</c>. Identity's endpoint group maps it with the others, so this answers
/// 404 for it before routing. Set <c>Identity:AllowRegistration</c> to true to open it again.
/// </summary>
internal static class ClosedRegistration
{
    public static IApplicationBuilder UseClosedRegistration(this WebApplication app)
    {
        if (app.Configuration.GetValue<bool>("Identity:AllowRegistration"))
        {
            return app;
        }

        return app.Use(async (context, next) =>
        {
            if (HttpMethods.IsPost(context.Request.Method)
                && context.Request.Path.StartsWithSegments("/v1/auth/register", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await next(context);
        });
    }
}
