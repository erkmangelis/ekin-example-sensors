namespace Sensors.Api.UnitTests.Features.Readings;

public sealed class SeriesPlanTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly ReadingsOptions _retention = new();

    private static SeriesPlan Last(TimeSpan span) => SeriesPlan.For(_now - span, _now, _now, _retention);

    [Fact]
    public void An_hour_reads_raw_readings_in_whole_seconds()
    {
        var plan = Last(TimeSpan.FromHours(1));

        Assert.Equal(SeriesSource.Raw, plan.Source);
        Assert.Equal(TimeSpan.FromSeconds(12), plan.Step);
    }

    [Fact]
    public void A_day_reads_minutes()
    {
        var plan = Last(TimeSpan.FromDays(1));

        Assert.Equal(SeriesSource.Minute, plan.Source);
        Assert.Equal(TimeSpan.FromMinutes(5), plan.Step);
    }

    [Fact]
    public void A_month_reads_hours()
    {
        var plan = Last(TimeSpan.FromDays(30));

        Assert.Equal(SeriesSource.Hour, plan.Source);
        Assert.Equal(TimeSpan.FromHours(3), plan.Step);
    }

    [Fact]
    public void A_short_range_older_than_raw_retention_reads_minutes()
    {
        var from = _now.AddDays(-_retention.RawRetentionDays - 1);

        Assert.Equal(SeriesSource.Minute, SeriesPlan.For(from, from.AddHours(1), _now, _retention).Source);
    }

    [Fact]
    public void A_short_range_older_than_minute_retention_reads_hours()
    {
        var from = _now.AddDays(-_retention.MinuteRetentionDays - 1);

        Assert.Equal(SeriesSource.Hour, SeriesPlan.For(from, from.AddHours(1), _now, _retention).Source);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(37)]
    [InlineData(6 * 60)]
    [InlineData(3 * 24 * 60)]
    [InlineData(400 * 24 * 60)]
    public void Steps_are_whole_slices_and_give_at_most_about_300_points(int minutes)
    {
        var span = TimeSpan.FromMinutes(minutes);
        var plan = Last(span);
        var slice = plan.Source switch
        {
            SeriesSource.Raw => TimeSpan.FromSeconds(1),
            SeriesSource.Minute => TimeSpan.FromMinutes(1),
            _ => TimeSpan.FromHours(1),
        };

        Assert.Equal(0, plan.Step.Ticks % slice.Ticks);
        Assert.True(span / plan.Step <= SeriesPlan.TargetPoints);
    }
}
