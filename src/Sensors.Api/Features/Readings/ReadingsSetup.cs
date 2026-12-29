using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Sensors.Api.Features.Readings;

internal static class ReadingsSetup
{
    public static WebApplicationBuilder AddReadings(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<ReadingsOptions>()
            .BindConfiguration(ReadingsOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(options => options.RawRetentionDays <= options.MinuteRetentionDays && options.MinuteRetentionDays <= options.HourRetentionDays,
                "Readings: raw retention must not exceed minute retention, nor minute retention hour retention.")
            .ValidateOnStart();
        ModuleDatabase.Add<ReadingsDbContext>(builder.Services, ReadingsDbContext.HistoryTable);
        builder.Services.TryAddScoped<MonitoringScopes>();
        builder.Services.AddReadingIngestion();
        builder.Services.AddRecurringJob<ReadingRollupJob>(ReadingRollupJob.Name, ReadingRollupJob.Cron);
        builder.Services.AddHostedService<ReadingsRetentionLoop>();
        return builder;
    }
}
