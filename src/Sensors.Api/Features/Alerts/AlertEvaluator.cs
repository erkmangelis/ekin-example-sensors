namespace Sensors.Api.Features.Alerts;

/// <summary>One reading of the watched metric.</summary>
public readonly record struct Sample(DateTimeOffset Time, double Value);

/// <summary>A rule's alert opens or closes.</summary>
/// <param name="Opens">True when it opens, false when it closes.</param>
/// <param name="Time">When: the reading that crossed the line, or the moment the silence was long enough.</param>
/// <param name="Value">The reading that opened it; null when it closes, or for a silent device.</param>
public sealed record AlertChange(bool Opens, DateTimeOffset Time, double? Value);

/// <summary>Where a rule stands after looking at new readings, and what changed on the way.</summary>
public sealed record Evaluation(DateTimeOffset? EvaluatedUntil, DateTimeOffset? ConditionSince, bool IsOpen, IReadOnlyList<AlertChange> Changes);

/// <summary>
/// Decides when alerts open and close. Pure functions of a rule, its last state and the new readings,
/// so every edge (a single spike, a gap, a reading exactly at the threshold) is unit tested without a
/// database. Nothing else decides it: the evaluation loop only loads, calls this and saves.
/// </summary>
public static class AlertEvaluator
{
    /// <summary>
    /// Above and below rules. The condition must hold on every reading from the first breaching one
    /// until one at least <paramref name="duration"/> later; a reading on the right side clears it at
    /// once. A reading exactly at the threshold does not breach. The duration is measured between
    /// readings, so a device that reports every minute opens a 30 second rule at its second breaching reading.
    /// </summary>
    public static Evaluation Threshold(
        AlertKind kind,
        double threshold,
        TimeSpan duration,
        DateTimeOffset? evaluatedUntil,
        DateTimeOffset? conditionSince,
        bool isOpen,
        IReadOnlyList<Sample> samples)
    {
        if (kind is not (AlertKind.Above or AlertKind.Below))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Only above and below rules have a threshold.");
        }

        var changes = new List<AlertChange>();
        foreach (var sample in samples)
        {
            if (evaluatedUntil is { } until && sample.Time <= until)
            {
                continue;
            }

            evaluatedUntil = sample.Time;
            var breaches = kind == AlertKind.Above ? sample.Value > threshold : sample.Value < threshold;
            if (breaches)
            {
                conditionSince ??= sample.Time;
                if (!isOpen && sample.Time - conditionSince >= duration)
                {
                    isOpen = true;
                    changes.Add(new AlertChange(Opens: true, sample.Time, sample.Value));
                }
            }
            else
            {
                conditionSince = null;
                if (isOpen)
                {
                    isOpen = false;
                    changes.Add(new AlertChange(Opens: false, sample.Time, Value: null));
                }
            }
        }

        return new Evaluation(evaluatedUntil, conditionSince, isOpen, changes);
    }

    /// <summary>
    /// "No data" rules. The device is silent from the last batch that arrived (by the server's clock, so a
    /// device's wrong clock cannot hide it), or from when the rule was made if it never sent anything.
    /// The alert opens at the moment the silence reached <paramref name="duration"/>, and closes as soon
    /// as a batch arrives.
    /// </summary>
    public static Evaluation NoData(TimeSpan duration, DateTimeOffset? lastSeenAt, DateTimeOffset ruleCreatedAt, DateTimeOffset now, bool isOpen)
    {
        var silentSince = lastSeenAt is { } seen && seen > ruleCreatedAt ? seen : ruleCreatedAt;
        var silent = now - silentSince >= duration;
        var changes = new List<AlertChange>();
        if (silent && !isOpen)
        {
            changes.Add(new AlertChange(Opens: true, silentSince + duration, Value: null));
        }
        else if (!silent && isOpen)
        {
            changes.Add(new AlertChange(Opens: false, lastSeenAt ?? now, Value: null));
        }

        return new Evaluation(now, silent ? silentSince : null, silent, changes);
    }
}
