using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;

namespace Sensors.Api.Demo;

/// <summary>The visitor whose copy the current request or job works on, for the parts that run outside DI scopes.</summary>
internal static class DemoSession
{
    private static readonly AsyncLocal<string?> _current = new();

    public static string? Current
    {
        get => _current.Value;
        set => _current.Value = value;
    }
}

/// <summary>An email the demo caught instead of sending.</summary>
internal sealed record DemoEmail(Guid Id, DateTimeOffset SentAt, string To, string Subject, string TextBody, string HtmlBody);

/// <summary>
/// Catches every email the app sends, per visitor, so the demo can show them in the page and nothing
/// leaves the machine. Keeps the last 40 per visitor, in memory.
/// </summary>
internal sealed class DemoEmailTransport(TimeProvider time) : IEmailTransport
{
    private const int Keep = 40;
    private readonly ConcurrentDictionary<string, List<DemoEmail>> _inboxes = new(StringComparer.Ordinal);

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        if (DemoSession.Current is { } session)
        {
            var inbox = _inboxes.GetOrAdd(session, _ => []);
            lock (inbox)
            {
                inbox.Insert(0, new DemoEmail(Guid.NewGuid(), time.GetUtcNow(), message.To, message.Subject, message.TextBody, message.HtmlBody));
                if (inbox.Count > Keep)
                {
                    inbox.RemoveRange(Keep, inbox.Count - Keep);
                }
            }
        }

        return Task.CompletedTask;
    }

    public IReadOnlyList<DemoEmail> InboxOf(string session)
    {
        if (!_inboxes.TryGetValue(session, out var inbox))
        {
            return [];
        }

        lock (inbox)
        {
            return [.. inbox];
        }
    }

    public void Forget(IEnumerable<string> liveSessions)
    {
        var live = liveSessions.ToHashSet(StringComparer.Ordinal);
        foreach (var session in _inboxes.Keys.Where(id => !live.Contains(id)))
        {
            _inboxes.TryRemove(session, out _);
        }
    }
}

/// <summary>
/// Every visitor's copy has the same sample users and devices, with the same ids, so a user id alone
/// would reach every visitor signed in as the operator, and a message for everyone would reach every
/// visitor. In the demo an audience is the visitor's session: a user's key starts with it, and
/// messages for everyone go only to connections of the same session.
/// </summary>
internal sealed class DemoRealtimeAudience : RealtimeAudience
{
    public override string? Key(string? userId) =>
        userId is null ? null : $"{DemoSession.Current ?? "none"}:{userId}";

    public override bool Reaches(string? subscriberKey) =>
        DemoSession.Current is { } session && subscriberKey is not null && subscriberKey.StartsWith($"{session}:", StringComparison.Ordinal);

    public override IClientProxy Everyone(IHubClients clients) =>
        clients.Group(GroupFor(DemoSession.Current ?? "none"));

    public override string? GroupOf(HubCallerContext connection) =>
        connection.GetHttpContext()?.Request.Query[DemoSetup.QueryName].ToString() is { Length: > 0 } session ? GroupFor(session) : null;

    private static string GroupFor(string session) => $"demo:{session}";
}

/// <summary>The same for SignalR, which names a connection's user once, when it connects.</summary>
internal sealed class DemoHubUserIds : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection)
    {
        var userId = connection.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var session = connection.GetHttpContext()?.Request.Query[DemoSetup.QueryName].ToString();
        return userId is null ? null : $"{(string.IsNullOrEmpty(session) ? "none" : session)}:{userId}";
    }
}

/// <summary>
/// Runs each job at once, in a scope that works on the visitor's copy. Hangfire's server works on the
/// main database and would never find the visitor's rows; running in place also puts the email in the
/// visitor's inbox before the page asks for it.
/// </summary>
internal sealed partial class DemoJobQueue(IServiceScopeFactory scopes, DemoDatabases databases, ILogger<DemoJobQueue> logger) : IJobQueue
{
    public async Task<string> EnqueueAsync<TJob, TArgs>(TArgs args, CancellationToken cancellationToken)
        where TJob : class, IJob<TArgs>
    {
        var id = Guid.NewGuid().ToString("N");
        if (DemoSession.Current is not { } session)
        {
            return id;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<DatabaseRouting>().ConnectionString = databases.ConnectionStringForSession(session);
            await scope.ServiceProvider.GetRequiredService<TJob>().RunAsync(args, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogJobFailed(logger, typeof(TJob).Name, exception);
        }

        return id;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Demo job {Job} failed.")]
    private static partial void LogJobFailed(ILogger logger, string job, Exception exception);
}

/// <summary>
/// Runs the rollups, the alert rules and retention in every visitor's copy, each in a scope routed
/// to it, with the session set so alert emails land in that visitor's inbox and events reach only them.
/// </summary>
internal sealed partial class DemoMonitoringScopes(IServiceScopeFactory scopes, DemoDatabases databases, ILogger<DemoMonitoringScopes> logger) : MonitoringScopes(scopes)
{
    public override async Task RunInEachAsync(Func<IServiceProvider, CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        foreach (var session in databases.ActiveSessions.ToList())
        {
            var previous = DemoSession.Current;
            DemoSession.Current = session;
            try
            {
                await using var scope = databases.ScopeFor(databases.ConnectionStringForSession(session));
                await work(scope.ServiceProvider, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A copy dropped while it was being worked on; the others go on.
                LogCopyFailed(logger, exception);
            }
            finally
            {
                DemoSession.Current = previous;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Monitoring work in one demo copy failed.")]
    private static partial void LogCopyFailed(ILogger logger, Exception exception);
}
