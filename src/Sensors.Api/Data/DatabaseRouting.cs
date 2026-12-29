using System.Security.Cryptography;
using System.Text;

namespace Sensors.Api.Data;

/// <summary>
/// Which database this scope's contexts open. Null means the configured one. Only the demo sets it,
/// to give each visitor a database of their own; set it before anything in the scope asks for a context.
/// </summary>
internal sealed class DatabaseRouting
{
    public string? ConnectionString { get; set; }

    /// <summary>
    /// A short name for the database, for keys of things kept outside it (cache entries, rate limits),
    /// so two databases that hold the same ids never share them. Never the connection string itself.
    /// </summary>
    public string Key => ConnectionString is { } connection
        ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(connection)))[..16]
        : "main";
}
