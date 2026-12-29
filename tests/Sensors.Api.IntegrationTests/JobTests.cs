using Hangfire;
using Hangfire.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Sensors.Api.IntegrationTests;

public sealed class JobTests(ApiFactory api)
{
    [Fact]
    public void The_rollup_job_is_scheduled_in_hangfire()
    {
        using var connection = api.Services.GetRequiredService<JobStorage>().GetConnection();

        Assert.Contains(connection.GetRecurringJobs(), job => job.Id == ReadingRollupJob.Name && job.Cron == ReadingRollupJob.Cron);
    }
}
