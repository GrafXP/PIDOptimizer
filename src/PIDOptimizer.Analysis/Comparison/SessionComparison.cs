// PIDOptimizer.Analysis — GPL-3.0-or-later. See LICENSE.

using PIDOptimizer.Analysis.Metrics;
using PIDOptimizer.Analysis.Tuning;

namespace PIDOptimizer.Analysis.Comparison;

/// <summary>One flown session, with the candidate it turned out to be.</summary>
/// <param name="SessionIndex">1-based session index within the file.</param>
/// <param name="Analysis">Everything measured from it.</param>
/// <param name="CandidateName">The proposal it matches, or null if it matches none.</param>
/// <param name="IsControl">True when this was the unchanged baseline.</param>
public sealed record ComparedSession(
    int SessionIndex,
    AnalysisResult Analysis,
    string? CandidateName,
    bool IsControl)
{
    /// <summary>Label for display: the candidate name if known, otherwise the session number.</summary>
    public string Label => CandidateName ?? $"Session {SessionIndex}";
}

/// <summary>One metric measured across every compared session.</summary>
/// <param name="Metric">What is being measured.</param>
/// <param name="Unit">Its unit, for display.</param>
/// <param name="Values">One value per session, in session order; null where not measurable.</param>
/// <param name="BestIndex">Index of the best session for this metric, or null if undecidable.</param>
/// <param name="Explanation">What the metric means and why better is better.</param>
public sealed record ComparisonRow(
    string Metric,
    string Unit,
    IReadOnlyList<double?> Values,
    int? BestIndex,
    string Explanation);

/// <summary>The outcome of flying a set of candidates.</summary>
/// <param name="Sessions">The sessions compared, in file order.</param>
/// <param name="Rows">Metric-by-metric comparison.</param>
/// <param name="WinnerIndex">The session that came out best overall, if one did.</param>
/// <param name="Verdict">Plain-language summary of the outcome.</param>
/// <param name="Caveats">Reasons to be careful about the conclusion.</param>
public sealed record ComparisonReport(
    IReadOnlyList<ComparedSession> Sessions,
    IReadOnlyList<ComparisonRow> Rows,
    int? WinnerIndex,
    string Verdict,
    IReadOnlyList<string> Caveats)
{
    /// <summary>True when there is more than one session to compare.</summary>
    public bool IsMeaningful => Sessions.Count > 1;
}

/// <summary>
/// Compares several flown sessions and says which tune came out best.
/// </summary>
/// <remarks>
/// Sessions are matched to the candidates that produced them by their recorded slider values,
/// so the pilot does not have to track which arm was which. Metrics are ranked individually
/// rather than collapsed into a single number alone, because "best" depends on what you want
/// — a tune with less overshoot but hotter motors is a real trade-off, not a worse result.
/// </remarks>
public static class SessionComparer
{
    /// <summary>Metrics that decide the overall winner, and how much each counts.</summary>
    private static readonly (string Metric, double Weight)[] Weights =
    [
        ("Overshoot", 1.0),
        ("Tracking error", 1.0),
        ("Prop wash error", 0.7),
        ("Rise time", 0.5),
        ("Motor-band noise", 0.5),
        ("D-term activity", 0.4),
        ("Motor saturation", 0.6),
    ];

    /// <summary>Compares analysed sessions, matching each to a stored candidate where possible.</summary>
    public static ComparisonReport Compare(IReadOnlyList<AnalysisResult> analyses, ExperimentStore? store = null)
    {
        var sessions = new List<ComparedSession>();

        foreach (AnalysisResult analysis in analyses)
        {
            (Experiment, StoredCandidate)? match = analysis.Tune.SlidersRecorded
                ? store?.FindMatch(analysis.Tune.Sliders)
                : null;

            sessions.Add(new ComparedSession(
                analysis.SessionIndex,
                analysis,
                match?.Item2.Name,
                match?.Item2.IsControl ?? false));
        }

        List<ComparisonRow> rows = BuildRows(sessions);
        int? winner = PickWinner(sessions, rows);

        return new ComparisonReport(sessions, rows, winner,
            BuildVerdict(sessions, rows, winner), BuildCaveats(sessions));
    }

    private static List<ComparisonRow> BuildRows(List<ComparedSession> sessions)
    {
        var rows = new List<ComparisonRow>
        {
            Row(sessions, "Overshoot", "%", a => a.WorstOvershootPercent, lowerIsBetter: true,
                "How far past the commanded rate the craft swings. Lower is tighter, but too "
                + "low usually means a sluggish tune."),

            Row(sessions, "Rise time", "ms", a => a.MeanRiseTimeSeconds * 1000, lowerIsBetter: true,
                "How quickly the craft reaches the commanded rate. Lower feels sharper."),

            Row(sessions, "Rate accuracy", "×", a => a.MeanSteadyStateGain, lowerIsBetter: false,
                "How much of the commanded rate the craft actually delivers; 1.00 is exact.",
                closestTo: 1.0),

            Row(sessions, "Tracking error", "deg/s", a => a.TrackingErrorRms, lowerIsBetter: true,
                "Average difference between what was asked for and what happened."),

            Row(sessions, "Prop wash error", "deg/s", a => a.PropWashErrorRms, lowerIsBetter: true,
                "Tracking error during throttle chops, when descending through disturbed air."),

            Row(sessions, "Motor-band noise", "deg/s", a => a.MotorBandNoiseRms, lowerIsBetter: true,
                "Gyro noise where motors live. High values cap how much D the craft can use."),

            Row(sessions, "D-term activity", "", a => a.DTermRms, lowerIsBetter: true,
                "How hard the D term is working. Much of this becomes motor heat rather than control."),

            Row(sessions, "Motor saturation", "%", a => a.Motors?.SaturationPercent, lowerIsBetter: true,
                "Share of the flight with a motor at its limit. Above a few percent the "
                + "controller has no authority left."),

            Row(sessions, "Motor workload", "", a => a.Motors?.OutputRms, lowerIsBetter: true,
                "How much the motor outputs move about — a proxy for how hot they run."),
        };

        return rows;
    }

    private static ComparisonRow Row(List<ComparedSession> sessions, string metric, string unit,
                                     Func<AnalysisResult, double?> select, bool lowerIsBetter,
                                     string explanation, double? closestTo = null)
    {
        var values = new List<double?>();
        foreach (ComparedSession session in sessions)
        {
            double? value = select(session.Analysis);
            values.Add(value is { } v && double.IsFinite(v) ? v : null);
        }

        int? best = null;
        double bestScore = double.MaxValue;
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] is not { } value)
            {
                continue;
            }

            double score = closestTo is { } target
                ? Math.Abs(value - target)
                : lowerIsBetter ? value : -value;

            if (score < bestScore)
            {
                bestScore = score;
                best = i;
            }
        }

        return new ComparisonRow(metric, unit, values, best, explanation);
    }

    /// <summary>
    /// Picks an overall winner by averaging each session's rank across the weighted metrics.
    /// Ranking rather than averaging raw values keeps a single wildly different metric from
    /// dominating, since the metrics have unrelated units and scales.
    /// </summary>
    private static int? PickWinner(List<ComparedSession> sessions, List<ComparisonRow> rows)
    {
        if (sessions.Count < 2)
        {
            return null;
        }

        var score = new double[sessions.Count];
        var weightUsed = new double[sessions.Count];

        foreach ((string metric, double weight) in Weights)
        {
            ComparisonRow? row = rows.FirstOrDefault(r => r.Metric == metric);
            if (row is null)
            {
                continue;
            }

            var ranked = row.Values
                .Select((v, i) => (Value: v, Index: i))
                .Where(x => x.Value.HasValue)
                .OrderBy(x => x.Value!.Value)
                .ToList();

            if (ranked.Count < 2)
            {
                continue;
            }

            // Equal values must share a rank. Ranking them in list order instead would hand the
            // earliest session a free win on every metric the candidates happen to tie on,
            // which quietly biases the whole comparison toward whichever arm was flown first.
            for (int start = 0; start < ranked.Count;)
            {
                int end = start + 1;
                while (end < ranked.Count && AreTied(ranked[end].Value!.Value, ranked[start].Value!.Value))
                {
                    end++;
                }

                double sharedRank = (start + end - 1) / 2.0;
                for (int i = start; i < end; i++)
                {
                    score[ranked[i].Index] += weight * sharedRank;
                    weightUsed[ranked[i].Index] += weight;
                }

                start = end;
            }
        }

        int? best = null;
        double bestScore = double.MaxValue;
        for (int i = 0; i < score.Length; i++)
        {
            if (weightUsed[i] <= 0)
            {
                continue;
            }

            double normalised = score[i] / weightUsed[i];
            if (normalised < bestScore)
            {
                bestScore = normalised;
                best = i;
            }
        }

        return best;
    }

    /// <summary>Two measurements count as tied when they differ by less than a part in a million.</summary>
    private static bool AreTied(double a, double b) =>
        Math.Abs(a - b) <= 1e-6 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)));

    private static string BuildVerdict(List<ComparedSession> sessions, List<ComparisonRow> rows, int? winner)
    {
        if (sessions.Count < 2)
        {
            return "Only one session was loaded, so there is nothing to compare it against.";
        }

        if (winner is not { } index)
        {
            return "The sessions could not be separated on the measured metrics.";
        }

        ComparedSession best = sessions[index];
        ComparedSession? control = sessions.FirstOrDefault(s => s.IsControl);

        if (control is not null && ReferenceEquals(control, best))
        {
            return "Your current tune came out best. Neither bracket improved on it, so the tune "
                   + "is at or near a local optimum for the things measured here.";
        }

        string overshoot = Describe(rows, "Overshoot", index, sessions);
        string tracking = Describe(rows, "Tracking error", index, sessions);

        return $"{best.Label} came out best overall. {overshoot} {tracking} "
               + "If the improvement is real, move the tune that way and run another round.";
    }

    private static string Describe(List<ComparisonRow> rows, string metric, int index,
                                   List<ComparedSession> sessions)
    {
        ComparisonRow? row = rows.FirstOrDefault(r => r.Metric == metric);
        ComparedSession? control = sessions.FirstOrDefault(s => s.IsControl);

        if (row is null || control is null || row.Values[index] is not { } value)
        {
            return "";
        }

        int controlIndex = sessions.IndexOf(control);
        if (row.Values[controlIndex] is not { } baseline || Math.Abs(baseline) < 1e-9)
        {
            return "";
        }

        double change = (value - baseline) / Math.Abs(baseline) * 100;
        string direction = change < 0 ? "down" : "up";
        return $"{metric} is {direction} {Math.Abs(change):F0}% against the control.";
    }

    private static IReadOnlyList<string> BuildCaveats(List<ComparedSession> sessions)
    {
        var caveats = new List<string>();

        if (sessions.Any(s => s.CandidateName is null))
        {
            caveats.Add("Some sessions do not match any proposal on record, so they are compared "
                        + "by session number rather than by candidate name.");
        }

        int unmeasured = sessions.Count(s => !s.Analysis.HasReliableResponse);
        if (unmeasured > 0)
        {
            caveats.Add($"{unmeasured} of {sessions.Count} sessions had too little stick movement to "
                        + "measure a response, so they are excluded from those comparisons rather "
                        + "than counted as zero.");
        }

        if (sessions.Any(s => s.Analysis.Confidence.Level == ConfidenceLevel.Low))
        {
            caveats.Add("At least one session was too short or too gentle to measure reliably. "
                        + "Differences involving it may be noise.");
        }

        double shortest = sessions.Min(s => s.Analysis.DurationSeconds);
        double longest = sessions.Max(s => s.Analysis.DurationSeconds);
        if (longest > shortest * 3 && shortest > 0)
        {
            caveats.Add($"Flight lengths vary a lot ({shortest:F0} s to {longest:F0} s). "
                        + "Similar flights compare more fairly.");
        }

        if (sessions.Select(s => s.Analysis.Tune.Sliders).Distinct().Count() == 1)
        {
            caveats.Add("Every session flew the same tune, so any differences are down to "
                        + "conditions and flying rather than to tuning.");
        }

        return caveats;
    }
}
