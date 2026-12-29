using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Sensors.Api.Demo;

/// <summary>
/// One PostgreSQL database per visitor, made with <c>CREATE DATABASE ... TEMPLATE</c> from a template
/// that holds the migrated schema (TimescaleDB hypertables included), the sample accounts, devices and
/// rules. PostgreSQL copies the template's files, which takes well under a second; then the copy gets
/// a day of readings that ends now, so its charts never start hours in the past. No visitor can see or
/// change another's data because they never share a database. The main database keeps Hangfire, the
/// data protection keys and nothing else.
/// </summary>
internal sealed partial class DemoDatabases(
    IOptions<DemoOptions> options,
    IOptions<DatabaseOptions> database,
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<DemoDatabases> logger) : IDisposable
{
    private const string Prefix = "demo_";
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastSeen = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly TaskCompletionSource _reset = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _template;
    private DateTimeOffset _templateBuiltAt;
    private IReadOnlyDictionary<Guid, string> _deviceKeys = new Dictionary<Guid, string>();

    private DemoOptions Options => options.Value;

    public void Dispose() => _lock.Dispose();

    public IEnumerable<string> ActiveSessions => _lastSeen.Keys;

    /// <summary>
    /// The sample devices' keys. Every copy has the same ones, which is safe: a key only works together
    /// with the visitor's session, and the copy behind it is theirs alone.
    /// </summary>
    public IReadOnlyDictionary<Guid, string> DeviceKeys => _deviceKeys;

    /// <summary>
    /// Drops every copy left from an earlier run and builds a fresh template. Runs once, at start;
    /// visitors who arrive meanwhile wait for it, so it never drops a copy just made for them.
    /// </summary>
    public async Task ResetAsync(CancellationToken cancellationToken)
    {
        try
        {
            foreach (var name in await ListAsync(cancellationToken))
            {
                await DropAsync(name, cancellationToken);
            }

            _template = null;
            await BuildTemplateAsync(cancellationToken);
        }
        finally
        {
            _reset.TrySetResult();
        }
    }

    /// <summary>A new private copy, or null when the demo is full.</summary>
    public async Task<string?> CreateAsync(CancellationToken cancellationToken)
    {
        await _reset.Task.WaitAsync(cancellationToken);
        if (_lastSeen.Count >= Options.MaxSessions)
        {
            return null;
        }

        if (_template is null || time.GetUtcNow() - _templateBuiltAt > TimeSpan.FromHours(Options.TemplateMaxAgeHours))
        {
            await BuildTemplateAsync(cancellationToken);
        }

        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        // PostgreSQL refuses to copy a template that another command is copying at the same moment.
        await _lock.WaitAsync(cancellationToken);
        try
        {
            await ExecuteAsync($"CREATE DATABASE \"{NameFor(id)}\" TEMPLATE \"{_template}\"", cancellationToken);
        }
        finally
        {
            _lock.Release();
        }

        await using (var scope = ScopeFor(ConnectionStringForSession(id)))
        {
            var services = scope.ServiceProvider;
            var readings = services.GetRequiredService<ReadingsDbContext>();
            await SampleData.FillHistoryAsync(services.GetRequiredService<AppDbContext>(), readings, time.GetUtcNow(), cancellationToken);
            await services.GetRequiredService<ReadingRollupJob>().RollUpAsync(readings, cancellationToken);
        }

        _lastSeen[id] = time.GetUtcNow();
        return id;
    }

    /// <summary>True, and the copy's idle timer starts again, when <paramref name="id"/> names a live copy.</summary>
    public bool TryTouch(string id)
    {
        if (!IsWellFormed(id) || !_lastSeen.ContainsKey(id))
        {
            return false;
        }

        _lastSeen[id] = time.GetUtcNow();
        return true;
    }

    public string ConnectionStringForSession(string id) => ConnectionStringFor(NameFor(id));

    /// <summary>A scope whose contexts open <paramref name="connectionString"/>. The caller disposes it.</summary>
    public AsyncServiceScope ScopeFor(string connectionString)
    {
        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<DatabaseRouting>().ConnectionString = connectionString;
        return scope;
    }

    /// <summary>Drops the copies nobody has used for <see cref="DemoOptions.IdleMinutes"/>.</summary>
    public async Task RemoveIdleAsync(CancellationToken cancellationToken)
    {
        var cutoff = time.GetUtcNow().AddMinutes(-Options.IdleMinutes);
        foreach (var (id, seen) in _lastSeen)
        {
            if (seen < cutoff && _lastSeen.TryRemove(id, out _))
            {
                await DropAsync(NameFor(id), cancellationToken);
            }
        }
    }

    public static bool IsWellFormed(string id) => id.Length == 32 && id.All(char.IsAsciiHexDigitLower);

    private static string NameFor(string id) => $"{Prefix}{id}";

    private string ConnectionStringFor(string databaseName) =>
        new NpgsqlConnectionStringBuilder(database.Value.ConnectionString) { Database = databaseName }.ToString();

    private async Task BuildTemplateAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            // Another request may have built it while this one waited.
            if (_template is not null && time.GetUtcNow() - _templateBuiltAt < TimeSpan.FromHours(Options.TemplateMaxAgeHours))
            {
                return;
            }

            var previous = _template;
            var name = $"{Prefix}template_{time.GetUtcNow():yyyyMMddHHmmss}";
            await DropAsync(name, cancellationToken);
            await ExecuteAsync($"CREATE DATABASE \"{name}\"", cancellationToken);
            var connectionString = ConnectionStringFor(name);
            IReadOnlyDictionary<Guid, string> keys;
            await using (var scope = ScopeFor(connectionString))
            {
                var services = scope.ServiceProvider;
                await services.GetRequiredService<AppDbContext>().Database.MigrateAsync(cancellationToken);
                foreach (var module in services.GetServices<ModuleDatabase>())
                {
                    await ((DbContext)services.GetRequiredService(module.ContextType)).Database.MigrateAsync(cancellationToken);
                }

                keys = await SampleData.SeedFixedAsync(
                    services.GetRequiredService<AppDbContext>(), services.GetRequiredService<UserManager<AppUser>>(), Options.SamplePassword, time, cancellationToken);
            }

            // A template must have no open connections when it is copied. Marking it a template also
            // keeps TimescaleDB's background worker launcher from connecting to it.
            await using (var connection = new NpgsqlConnection(connectionString))
            {
                NpgsqlConnection.ClearPool(connection);
            }

            await ExecuteAsync($"ALTER DATABASE \"{name}\" WITH IS_TEMPLATE true", cancellationToken);
            await ExecuteAsync($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{name}' AND pid <> pg_backend_pid()", cancellationToken);

            _template = name;
            _deviceKeys = keys;
            _templateBuiltAt = time.GetUtcNow();
            if (previous is not null)
            {
                await DropAsync(previous, cancellationToken);
            }

            LogTemplateBuilt(logger, name);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<List<string>> ListAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(database.Value.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT datname FROM pg_database WHERE datname LIKE 'demo\\_%'", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var names = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private async Task DropAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            await using (var connection = new NpgsqlConnection(ConnectionStringFor(name)))
            {
                NpgsqlConnection.ClearPool(connection);
            }

            // A template cannot be dropped until it is an ordinary database again.
            try
            {
                await ExecuteAsync($"ALTER DATABASE \"{name}\" WITH IS_TEMPLATE false", cancellationToken);
            }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InvalidCatalogName)
            {
                return;
            }

            await ExecuteAsync($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", cancellationToken);
        }
        catch (NpgsqlException exception)
        {
            LogDropFailed(logger, exception, name);
        }
    }

    /// <summary>Runs a command on the main database. Names here are made by this class only, never from a request.</summary>
    private async Task ExecuteAsync(string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(database.Value.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Demo template database {Name} built.")]
    private static partial void LogTemplateBuilt(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not drop demo database {Name}; the next start removes it.")]
    private static partial void LogDropFailed(ILogger logger, Exception exception, string name);
}
