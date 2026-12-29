using Microsoft.AspNetCore.SignalR;

namespace Sensors.Api.Features.Realtime;

/// <summary>
/// The SignalR hub at <see cref="RealtimeSetup.HubPath"/>. The server calls <see cref="EventMethod"/>
/// on clients with a <see cref="RealtimeMessage"/>; SignalR handles transports (WebSockets, then
/// server-sent events, then long polling), reconnects and its own keep-alives.
/// </summary>
/// <remarks>
/// Only signed-in users connect, and <c>Clients.User(id)</c> reaches every connection of that user,
/// matched on the <c>NameIdentifier</c> claim.
/// </remarks>
internal sealed class RealtimeHub(TimeProvider time, RealtimeAudience audience) : Hub
{
    public const string EventMethod = "event";

    public override async Task OnConnectedAsync()
    {
        if (audience.GroupOf(Context) is { } group)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, group);
        }

        await base.OnConnectedAsync();
    }

    /// <summary>A round trip clients can use to check the connection: returns the server's time.</summary>
    public DateTimeOffset Ping() => time.GetUtcNow();
}
