using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Options;

namespace Sensors.Api.Features.Devices;

/// <summary>
/// Device keys look like <c>dk_3f9c0e5a7b1d_&lt;43 characters&gt;</c>: a prefix secret scanners can
/// spot, a public lookup id and 256 random bits. Only the hash of the secret is stored.
/// </summary>
internal static class DeviceKeyFormat
{
    public const string Prefix = "dk";
    private const int LookupIdLength = 12;

    public static (string Key, string LookupId, byte[] SecretHash) Generate()
    {
        var lookupId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(LookupIdLength / 2));
        var secret = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        return ($"{Prefix}_{lookupId}_{secret}", lookupId, ApiKeyFormat.Hash(secret));
    }

    public static bool TryParse(string key, out string lookupId, out string secret)
    {
        lookupId = secret = "";
        var parts = key.Split('_', 3);
        if (parts.Length != 3 || parts[0] != Prefix || parts[1].Length != LookupIdLength || parts[2].Length < 32)
        {
            return false;
        }

        (lookupId, secret) = (parts[1], parts[2]);
        return true;
    }

    public static string Hint(string lookupId) => $"{Prefix}_{lookupId}_…";
}

/// <summary>
/// The <c>Device</c> scheme, reading the <c>X-Device-Key</c> header. It is not the default scheme:
/// only the ingestion endpoint names it, so a device key reaches nothing else, and a person's
/// sign-in or API key never sends readings.
/// </summary>
/// <remarks>
/// Every reading batch needs this check, so the key's hash and device are cached for a few seconds.
/// Rotating or revoking a key removes its entry on this instance; other instances notice within
/// <see cref="CacheSeconds"/>.
/// </remarks>
internal sealed partial class DeviceAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggers,
    UrlEncoder encoder,
    AppDbContext db,
    HybridCache cache,
    DatabaseRouting routing)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggers, encoder)
{
    public const string SchemeName = "Device";
    public const string HeaderName = "X-Device-Key";
    public const string DeviceIdClaimType = "device_id";
    public const string PolicyName = "device";
    public const int CacheSeconds = 30;

    private static readonly HybridCacheEntryOptions _entry = new()
    {
        Expiration = TimeSpan.FromSeconds(CacheSeconds),
        LocalCacheExpiration = TimeSpan.FromSeconds(CacheSeconds),
    };

    /// <summary>The cache key for a lookup id. It names the database too, since a scope may be routed to another one.</summary>
    public static string CacheKey(DatabaseRouting routing, string lookupId) =>
        $"device-key:{routing.Key}:{lookupId}";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderName, out var header))
        {
            return AuthenticateResult.NoResult();
        }

        if (header.Count != 1 || !DeviceKeyFormat.TryParse(header[0]!, out var lookupId, out var secret))
        {
            return AuthenticateResult.Fail("Malformed device key.");
        }

        var key = await cache.GetOrCreateAsync(
            CacheKey(routing, lookupId),
            async cancellationToken => await db.DeviceKeys.AsNoTracking()
                .Where(candidate => candidate.LookupId == lookupId && candidate.RevokedAt == null)
                .Join(db.Devices.Where(device => device.RetiredAt == null), candidate => candidate.DeviceId, device => device.Id, (candidate, device) => new CachedDeviceKey(candidate.DeviceId, candidate.SecretHash))
                .FirstOrDefaultAsync(cancellationToken),
            _entry,
            cancellationToken: Context.RequestAborted);

        if (key is null || !CryptographicOperations.FixedTimeEquals(ApiKeyFormat.Hash(secret), key.SecretHash))
        {
            LogRejected(Logger, lookupId);
            return AuthenticateResult.Fail("Invalid device key.");
        }

        var identity = new ClaimsIdentity([new Claim(DeviceIdClaimType, key.DeviceId.ToString())], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Device key {LookupId} was refused")]
    private static partial void LogRejected(ILogger logger, string lookupId);

    /// <summary>What the cache keeps for a key. A null entry (unknown or revoked key) is cached too, so a flood of bad keys costs no queries.</summary>
    internal sealed record CachedDeviceKey(Guid DeviceId, byte[] SecretHash);
}

internal static class DeviceClaims
{
    public static Guid GetDeviceId(this ClaimsPrincipal principal) =>
        Guid.Parse(principal.FindFirstValue(DeviceAuthenticationHandler.DeviceIdClaimType)
            ?? throw new InvalidOperationException("Not a device."));
}
