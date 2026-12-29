using System.Globalization;
using System.Text.Encodings.Web;
using Microsoft.Extensions.Options;

namespace Sensors.Api.Features.Alerts;

/// <summary>
/// The alert emails. <see cref="EmailTemplates"/> renders one paragraph per line, and an alert needs a
/// short table of facts and a button, so these have a layout of their own. Every value is HTML-encoded.
/// </summary>
internal sealed class AlertEmailTemplates(IOptions<EmailOptions> email, IOptions<AlertsOptions> alerts)
{
    public EmailMessage AlertOpened(string to, Alert alert, Device device, string? unit) => Render(
        to,
        subject: $"Alert: {device.Name} {Describe(alert, unit)}",
        heading: $"{device.Name} {Describe(alert, unit)}",
        accent: "#c2410c",
        facts:
        [
            ("Device", device.Name),
            ("Site", device.Site),
            ("Since", Time(alert.OpenedAt)),
            .. alert.OpeningValue is { } value ? [("Reading", Value(value, unit))] : Array.Empty<(string, string)>(),
        ]);

    public EmailMessage AlertCleared(string to, Alert alert, Device device, string? unit) => Render(
        to,
        subject: $"Cleared: {device.Name} {Describe(alert, unit)}",
        heading: $"{device.Name} is back to normal",
        accent: "#15803d",
        facts:
        [
            ("Device", device.Name),
            ("Site", device.Site),
            ("Alert", Describe(alert, unit)),
            ("Opened", Time(alert.OpenedAt)),
            ("Cleared", Time(alert.ClosedAt ?? alert.OpenedAt)),
        ]);

    /// <summary>"temperature above 8 °C for 5 min", "sent nothing for 10 min".</summary>
    public static string Describe(Alert alert, string? unit)
    {
        var duration = alert.ForSeconds switch
        {
            0 => "",
            < 120 => $" for {alert.ForSeconds} s",
            < 7200 => $" for {alert.ForSeconds / 60} min",
            _ => $" for {alert.ForSeconds / 3600} h",
        };
        return alert.Kind switch
        {
            AlertKind.Above => $"{alert.Metric} above {Value(alert.Threshold ?? 0, unit)}{duration}",
            AlertKind.Below => $"{alert.Metric} below {Value(alert.Threshold ?? 0, unit)}{duration}",
            _ => $"sent nothing{duration}",
        };
    }

    private static string Value(double value, string? unit) =>
        string.IsNullOrEmpty(unit) ? value.ToString("0.##", CultureInfo.InvariantCulture) : $"{value.ToString("0.##", CultureInfo.InvariantCulture)} {unit}";

    // Sensors have no business time zone, so emails say UTC; the dashboard shows the viewer's own time.
    private static string Time(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    private EmailMessage Render(string to, string subject, string heading, string accent, (string Label, string Value)[] facts)
    {
        var html = HtmlEncoder.Default;
        var link = alerts.Value.DashboardUrl is { Length: > 0 } url ? $"{url.TrimEnd('/')}/alerts" : null;
        var text = heading + "\n\n" + string.Join("\n", facts.Select(fact => $"{fact.Label}: {fact.Value}"));
        if (link is not null)
        {
            text += $"\n\nOpen the dashboard: {link}";
        }

        var rows = string.Concat(facts.Select(fact =>
            $"<tr><td style=\"padding:4px 16px 4px 0;color:#6b7280\">{html.Encode(fact.Label)}</td><td style=\"padding:4px 0;font-weight:600\">{html.Encode(fact.Value)}</td></tr>"));
        var button = link is null ? "" :
            $"<p style=\"margin:24px 0 0\"><a href=\"{html.Encode(link)}\" style=\"background:#111827;color:#fff;padding:10px 16px;border-radius:6px;text-decoration:none\">Open the dashboard</a></p>";
        var htmlBody = $"""
            <!doctype html>
            <html>
            <body style="font-family:system-ui,sans-serif;line-height:1.5;max-width:560px;color:#111827">
            <p style="margin:0 0 4px;font-size:13px;color:#6b7280">{html.Encode(email.Value.FromName)}</p>
            <h1 style="margin:0 0 16px;font-size:20px;border-left:4px solid {accent};padding-left:12px">{html.Encode(heading)}</h1>
            <table style="border-collapse:collapse;font-size:14px">{rows}</table>
            {button}
            </body>
            </html>
            """;
        return new EmailMessage(to, subject, text, htmlBody);
    }
}
