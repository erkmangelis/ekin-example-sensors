using Microsoft.EntityFrameworkCore;

namespace Sensors.Api.Features.Alerts;

/// <summary>Reads alerts as responses, and tells connected clients when one changes.</summary>
internal sealed class AlertService(AppDbContext db, AppEvents events)
{
    public async Task<List<AlertResponse>> ListAsync(IQueryable<Alert> alerts, int limit, CancellationToken cancellationToken)
    {
        var rows = await alerts
            .Join(db.Devices, alert => alert.DeviceId, device => device.Id, (alert, device) => new { Alert = alert, device.Name, device.Site })
            .OrderByDescending(row => row.Alert.OpenedAt)
            .Take(limit)
            .Select(row => new
            {
                row.Alert,
                row.Name,
                row.Site,
                Unit = db.Set<DeviceMetric>().Where(metric => metric.DeviceId == row.Alert.DeviceId && metric.Name == row.Alert.Metric).Select(metric => metric.Unit).FirstOrDefault(),
                AcknowledgedBy = db.Users.Where(user => user.Id == row.Alert.AcknowledgedBy).Select(user => user.Email).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(row => new AlertResponse(
            row.Alert.Id,
            row.Alert.RuleId,
            row.Alert.DeviceId,
            row.Name,
            row.Site,
            row.Alert.Kind,
            row.Alert.Metric,
            row.Unit,
            row.Alert.Threshold,
            row.Alert.ForSeconds,
            row.Alert.OpenedAt,
            row.Alert.OpeningValue,
            row.Alert.ClosedAt,
            row.Alert.AcknowledgedAt,
            row.AcknowledgedBy))];
    }

    public async Task<AlertResponse?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        (await ListAsync(db.Alerts.AsNoTracking().Where(alert => alert.Id == id), 1, cancellationToken)).FirstOrDefault();

    /// <summary>Publishes the alert's current state to every connected client, after it was saved.</summary>
    public async Task PublishAsync(Guid id, string type, CancellationToken cancellationToken)
    {
        if (await FindAsync(id, cancellationToken) is { } alert)
        {
            await events.PublishAsync(new AppEvent(type, UserId: null, alert), cancellationToken);
        }
    }

    /// <summary>Closes the open alerts of a rule or a device at once, when it is disabled, deleted or retired.</summary>
    public static async Task<List<Guid>> CloseOpenAsync(IQueryable<Alert> alerts, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var open = await alerts.Where(alert => alert.ClosedAt == null).ToListAsync(cancellationToken);
        foreach (var alert in open)
        {
            alert.ClosedAt = now;
        }

        return [.. open.Select(alert => alert.Id)];
    }
}
