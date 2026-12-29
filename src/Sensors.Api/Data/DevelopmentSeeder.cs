using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Sensors.Api.Data;

/// <summary>Sample data for local development. Never runs outside the Development environment.</summary>
internal sealed partial class DevelopmentSeeder(
    AppDbContext db,
    ReadingsDbContext readings,
    UserManager<AppUser> users,
    ReadingRollupJob rollups,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<DevelopmentSeeder> logger)
{
    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        if (await db.Devices.AnyAsync(cancellationToken))
        {
            return;
        }

        // The password comes from user secrets: dotnet user-secrets set DevelopmentSeed:UserPassword "<password>"
        var password = configuration["DevelopmentSeed:UserPassword"];
        if (string.IsNullOrEmpty(password))
        {
            LogSeedSkipped(logger);
            return;
        }

        // The keys are not kept or logged: rotate a device's key on its page to get one.
        await SampleData.SeedFixedAsync(db, users, password, time, cancellationToken);
        await SampleData.FillHistoryAsync(db, readings, time.GetUtcNow(), cancellationToken);
        await rollups.RollUpAsync(readings, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Development seed skipped: set DevelopmentSeed:UserPassword in user secrets to create the sample accounts, devices and a day of readings.")]
    private static partial void LogSeedSkipped(ILogger logger);
}
