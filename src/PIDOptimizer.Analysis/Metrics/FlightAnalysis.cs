// PIDOptimizer.Analysis — GPL-3.0-or-later. See LICENSE.

using BetaflightBlackbox;
using PIDOptimizer.Analysis.Tuning;

namespace PIDOptimizer.Analysis.Metrics;

/// <summary>How much weight the results deserve.</summary>
public enum ConfidenceLevel
{
    /// <summary>Not enough usable data; treat any recommendation as a guess.</summary>
    Low,

    /// <summary>Usable, but a longer or more varied flight would sharpen it.</summary>
    Moderate,

    /// <summary>Plenty of data across the range of stick movement.</summary>
    Good,
}

/// <summary>Confidence in an analysis, with the reasons behind it.</summary>
/// <param name="Level">Overall confidence.</param>
/// <param name="Reasons">Plain-language notes explaining the level.</param>
public sealed record AnalysisConfidence(ConfidenceLevel Level, IReadOnlyList<string> Reasons);

/// <summary>Everything measured from one recorded flight.</summary>
/// <param name="SourceFile">File the session came from.</param>
/// <param name="SessionIndex">1-based session index within the file.</param>
/// <param name="CraftName">Craft name from the header.</param>
/// <param name="DurationSeconds">Length of the session.</param>
/// <param name="Tune">The tuning configuration that was active.</param>
/// <param name="StepResponses">Per-axis response to commanded rate changes.</param>
/// <param name="Noise">Per-axis noise behaviour before and after filtering.</param>
/// <param name="Motors">Motor workload and saturation, when motor data was recorded.</param>
/// <param name="Tracking">Per-axis tracking error, including under prop wash.</param>
/// <param name="Confidence">How much the numbers can be trusted.</param>
public sealed record AnalysisResult(
    string SourceFile,
    int SessionIndex,
    string CraftName,
    double DurationSeconds,
    TuneState Tune,
    IReadOnlyList<AxisStepResponse> StepResponses,
    IReadOnlyList<AxisNoise> Noise,
    MotorMetrics? Motors,
    IReadOnlyList<AxisTracking> Tracking,
    AnalysisConfidence Confidence)
{
    /// <summary>A short label identifying this session.</summary>
    public string Label => $"{SourceFile} · session {SessionIndex}";

    /// <summary>
    /// An averaged response built from fewer windows than this is dominated by whatever the
    /// pilot happened to do in a few moments, and its figures are not comparable.
    /// </summary>
    public const int MinReliableWindows = 10;

    /// <summary>Step response for an axis, or null when that axis had too little movement.</summary>
    public AxisStepResponse? Axis(int axis) =>
        StepResponses.FirstOrDefault(s => s.Axis == axis);

    /// <summary>
    /// Axes whose step response rests on enough data to compare against another flight.
    /// </summary>
    /// <remarks>
    /// Everything below is null rather than zero when nothing qualifies. That distinction
    /// matters: a session that could not be measured must not be rankable, or it wins every
    /// "lower is better" metric by default and the tool ends up recommending the tune it
    /// learned the least about.
    /// </remarks>
    private IEnumerable<StepResponseMetrics> ReliableAxes => StepResponses
        .Where(s => s.Combined is not null && s.Combined.Metrics.SampleCount >= MinReliableWindows)
        .Select(s => s.Combined!.Metrics);

    /// <summary>True when at least one axis was measured reliably enough to compare.</summary>
    public bool HasReliableResponse => ReliableAxes.Any();

    /// <summary>Worst overshoot across reliably measured axes, or null if there were none.</summary>
    public double? WorstOvershootPercent => ReliableAxes
        .Select(m => (double?)m.OvershootPercent)
        .DefaultIfEmpty(null)
        .Max();

    /// <summary>Mean steady-state gain across reliably measured axes; below 1 means under-rotation.</summary>
    public double? MeanSteadyStateGain => ReliableAxes.Any()
        ? ReliableAxes.Average(m => m.SteadyStateGain)
        : null;

    /// <summary>Mean 10–90% rise time across reliably measured axes.</summary>
    public double? MeanRiseTimeSeconds => ReliableAxes.Any()
        ? ReliableAxes.Average(m => m.RiseTimeSeconds)
        : null;

    /// <summary>
    /// Mean RMS gyro noise in the motor band. Unlike the response metrics this needs no stick
    /// input, so it is measurable even on a session that was mostly hovering.
    /// </summary>
    public double? MotorBandNoiseRms
    {
        get
        {
            double[] values = [.. Noise.SelectMany(n => n.Bands.Where(b => b.Name == "motor")).Select(b => b.Rms)];
            return values.Length > 0 ? values.Average() : null;
        }
    }

    /// <summary>Mean D-term RMS across axes; high values mean D is chasing noise.</summary>
    public double? DTermRms => Noise.Count > 0 ? Noise.Average(n => n.DTermRms) : null;

    /// <summary>Mean tracking error across axes that saw meaningful stick input.</summary>
    public double? TrackingErrorRms
    {
        get
        {
            double[] values = [.. Tracking.Where(t => t.HasData).Select(t => t.ErrorRms)];
            return values.Length > 0 ? values.Average() : null;
        }
    }

    /// <summary>Mean prop-wash tracking error across axes that saw meaningful stick input.</summary>
    public double? PropWashErrorRms
    {
        get
        {
            double[] values = [.. Tracking.Where(t => t.HasData).Select(t => t.PropWashErrorRms)];
            return values.Length > 0 ? values.Average() : null;
        }
    }
}

/// <summary>Runs every measurement over a decoded flight.</summary>
public static class FlightAnalyzer
{
    /// <summary>Below this a flight is too short to say much.</summary>
    private const double ShortFlightSeconds = 25;

    /// <summary>Fewer averaged windows than this and the step response is unreliable.</summary>
    private const int MinConfidentWindows = 25;

    /// <summary>Measures a decoded session.</summary>
    public static AnalysisResult Analyze(FlightLog log, string sourceFile, int sessionIndex)
    {
        IReadOnlyList<AxisStepResponse> stepResponses = StepResponseAnalyzer.Analyze(log);
        IReadOnlyList<AxisNoise> noise = NoiseAnalyzer.Analyze(log);
        MotorMetrics? motors = MotorAnalyzer.Analyze(log);
        IReadOnlyList<AxisTracking> tracking = TrackingAnalyzer.Analyze(log);
        TuneState tune = TuneState.FromLog(log);

        return new AnalysisResult(
            sourceFile,
            sessionIndex,
            log.Headers.CraftName,
            log.DurationSeconds,
            tune,
            stepResponses,
            noise,
            motors,
            tracking,
            AssessConfidence(log, stepResponses, tune));
    }

    /// <summary>
    /// Judges how far the results can be trusted. Stating this plainly matters more than usual
    /// here, because the output leads to changes on a real aircraft — a recommendation drawn
    /// from thirty seconds of hovering should not look as authoritative as one from a proper
    /// flight.
    /// </summary>
    private static AnalysisConfidence AssessConfidence(FlightLog log,
                                                       IReadOnlyList<AxisStepResponse> stepResponses,
                                                       TuneState tune)
    {
        var reasons = new List<string>();
        var level = ConfidenceLevel.Good;

        if (log.DurationSeconds < ShortFlightSeconds)
        {
            reasons.Add($"The flight is only {log.DurationSeconds:F0} s long; "
                        + "a minute or more of varied flying gives much steadier numbers.");
            level = ConfidenceLevel.Low;
        }

        int usableAxes = stepResponses.Count(s => s.HasData);
        if (usableAxes == 0)
        {
            reasons.Add("No axis saw enough stick movement to measure a response. "
                        + "Fly some deliberate rolls, flips and stops.");
            level = ConfidenceLevel.Low;
        }
        else if (usableAxes < 3)
        {
            reasons.Add($"Only {usableAxes} of 3 axes had enough movement to measure.");
            level = ConfidenceLevel.Moderate;
        }

        int windows = stepResponses
            .Where(s => s.Combined is not null)
            .Select(s => s.Combined!.Metrics.SampleCount)
            .DefaultIfEmpty(0)
            .Min();

        if (usableAxes > 0 && windows < MinConfidentWindows)
        {
            reasons.Add($"The quietest axis contributed only {windows} usable segments.");
            if (level == ConfidenceLevel.Good)
            {
                level = ConfidenceLevel.Moderate;
            }
        }

        if (tune.ChangedDuringFlight)
        {
            reasons.Add($"The tune was changed {tune.Changes.Count} time(s) mid-flight, so these "
                        + "figures average more than one configuration.");
            level = ConfidenceLevel.Low;
        }

        if (log.Diagnostics.Truncated)
        {
            reasons.Add("The recording ends mid-frame, so the final moments are missing. "
                        + "Everything before that decoded normally.");
        }

        if (reasons.Count == 0)
        {
            reasons.Add("Good spread of stick movement across a flight of usable length.");
        }

        return new AnalysisConfidence(level, reasons);
    }
}
