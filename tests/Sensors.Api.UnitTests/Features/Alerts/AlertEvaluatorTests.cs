namespace Sensors.Api.UnitTests.Features.Alerts;

public sealed class AlertEvaluatorTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);

    private static Sample At(int seconds, double value) => new(_t0.AddSeconds(seconds), value);

    private static Evaluation Above(int forSeconds, params Sample[] samples) =>
        AlertEvaluator.Threshold(AlertKind.Above, 5, TimeSpan.FromSeconds(forSeconds), evaluatedUntil: null, conditionSince: null, isOpen: false, samples);

    [Fact]
    public void A_single_spike_opens_a_rule_without_a_duration()
    {
        var result = Above(0, At(0, 4), At(10, 9));

        var change = Assert.Single(result.Changes);
        Assert.True(change.Opens);
        Assert.Equal(_t0.AddSeconds(10), change.Time);
        Assert.Equal(9, change.Value);
        Assert.True(result.IsOpen);
    }

    [Fact]
    public void A_single_spike_does_not_open_a_rule_with_a_duration()
    {
        var result = Above(60, At(0, 9), At(30, 4));

        Assert.Empty(result.Changes);
        Assert.False(result.IsOpen);
        Assert.Null(result.ConditionSince);
    }

    [Fact]
    public void A_breach_that_lasts_the_duration_opens_at_the_reading_that_reaches_it()
    {
        var result = Above(60, At(0, 9), At(30, 9), At(60, 9), At(90, 9));

        var change = Assert.Single(result.Changes);
        Assert.Equal(_t0.AddSeconds(60), change.Time);
    }

    [Fact]
    public void A_reading_exactly_at_the_threshold_does_not_breach()
    {
        Assert.Empty(Above(0, At(0, 5)).Changes);
    }

    [Fact]
    public void The_condition_carries_over_between_runs()
    {
        var first = Above(60, At(0, 9), At(30, 9));
        var second = AlertEvaluator.Threshold(AlertKind.Above, 5, TimeSpan.FromSeconds(60), first.EvaluatedUntil, first.ConditionSince, first.IsOpen, [At(60, 9)]);

        Assert.Equal(_t0, first.ConditionSince);
        Assert.True(Assert.Single(second.Changes).Opens);
    }

    [Fact]
    public void A_good_reading_closes_an_open_alert_at_once()
    {
        var result = AlertEvaluator.Threshold(AlertKind.Above, 5, TimeSpan.FromMinutes(5), evaluatedUntil: null, conditionSince: _t0, isOpen: true, [At(10, 9), At(20, 3)]);

        var change = Assert.Single(result.Changes);
        Assert.False(change.Opens);
        Assert.Equal(_t0.AddSeconds(20), change.Time);
        Assert.False(result.IsOpen);
    }

    [Fact]
    public void Readings_already_looked_at_are_skipped()
    {
        var result = AlertEvaluator.Threshold(AlertKind.Above, 5, TimeSpan.Zero, evaluatedUntil: _t0.AddSeconds(10), conditionSince: null, isOpen: false, [At(5, 9), At(10, 9)]);

        Assert.Empty(result.Changes);
        Assert.Equal(_t0.AddSeconds(10), result.EvaluatedUntil);
    }

    [Fact]
    public void Below_rules_breach_under_the_threshold()
    {
        var result = AlertEvaluator.Threshold(AlertKind.Below, 5, TimeSpan.Zero, null, null, false, [At(0, 6), At(10, 4.9)]);

        Assert.True(Assert.Single(result.Changes).Opens);
    }

    [Fact]
    public void No_data_rules_have_no_threshold()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AlertEvaluator.Threshold(AlertKind.NoData, 5, TimeSpan.Zero, null, null, false, []));
    }

    [Fact]
    public void Silence_opens_at_the_moment_it_reached_the_duration()
    {
        var result = AlertEvaluator.NoData(TimeSpan.FromMinutes(5), lastSeenAt: _t0, ruleCreatedAt: _t0.AddHours(-1), now: _t0.AddMinutes(7), isOpen: false);

        var change = Assert.Single(result.Changes);
        Assert.True(change.Opens);
        Assert.Equal(_t0.AddMinutes(5), change.Time);
    }

    [Fact]
    public void A_device_that_never_reported_is_silent_from_when_the_rule_was_made()
    {
        Assert.Empty(AlertEvaluator.NoData(TimeSpan.FromMinutes(5), lastSeenAt: null, ruleCreatedAt: _t0, now: _t0.AddMinutes(4), isOpen: false).Changes);
        Assert.True(AlertEvaluator.NoData(TimeSpan.FromMinutes(5), lastSeenAt: null, ruleCreatedAt: _t0, now: _t0.AddMinutes(5), isOpen: false).IsOpen);
    }

    [Fact]
    public void A_batch_after_silence_closes_the_alert()
    {
        var result = AlertEvaluator.NoData(TimeSpan.FromMinutes(5), lastSeenAt: _t0.AddMinutes(10), ruleCreatedAt: _t0, now: _t0.AddMinutes(10).AddSeconds(5), isOpen: true);

        var change = Assert.Single(result.Changes);
        Assert.False(change.Opens);
        Assert.Equal(_t0.AddMinutes(10), change.Time);
    }
}
