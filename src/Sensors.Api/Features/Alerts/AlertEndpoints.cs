using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Sensors.Api.Features.Alerts;

/// <summary>Alerts across every device, under <c>/v1/alerts</c>.</summary>
internal static class AlertEndpoints
{
    public static IEndpointRouteBuilder MapAlertEndpoints(this IEndpointRouteBuilder routes)
    {
        var alerts = routes.MapGroup("/alerts").WithTags("Alerts");
        alerts.MapGet("/", ListAsync).RequireAuthorization(DeviceEndpoints.MonitoringReaders).WithName("ListAlerts").WithSummary("Open alerts, or every alert, newest first");
        alerts.MapPost("/{id:guid}/acknowledge", AcknowledgeAsync).RequirePermission(Permissions.AlertsAcknowledge).WithName("AcknowledgeAlert")
            .WithSummary("Say someone is on it. Acknowledging twice keeps the first");
        return routes;
    }

    private static async Task<Ok<List<AlertResponse>>> ListAsync([AsParameters] AlertListQuery query, AppDbContext db, AlertService alerts, CancellationToken cancellationToken)
    {
        var filtered = db.Alerts.AsNoTracking();
        if (query.Open ?? true)
        {
            filtered = filtered.Where(alert => alert.ClosedAt == null);
        }

        if (query.DeviceId is { } deviceId)
        {
            filtered = filtered.Where(alert => alert.DeviceId == deviceId);
        }

        return TypedResults.Ok(await alerts.ListAsync(filtered, query.Limit ?? 100, cancellationToken));
    }

    private static async Task<Results<Ok<AlertResponse>, NotFound>> AcknowledgeAsync(
        Guid id, ClaimsPrincipal principal, AppDbContext db, AlertService alerts, TimeProvider time, CancellationToken cancellationToken)
    {
        var alert = await db.Alerts.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (alert is null)
        {
            return TypedResults.NotFound();
        }

        if (alert.AcknowledgedAt is null)
        {
            alert.AcknowledgedAt = time.GetUtcNow();
            alert.AcknowledgedBy = principal.GetUserId();
            await db.SaveChangesAsync(cancellationToken);
            await alerts.PublishAsync(id, AppEventTypes.AlertAcknowledged, cancellationToken);
        }

        return TypedResults.Ok((await alerts.FindAsync(id, cancellationToken))!);
    }
}
