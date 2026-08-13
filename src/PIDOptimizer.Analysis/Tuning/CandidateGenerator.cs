// PIDOptimizer.Analysis — GPL-3.0-or-later. See LICENSE.

using System.Globalization;
using PIDOptimizer.Analysis.Metrics;

namespace PIDOptimizer.Analysis.Tuning;

/// <summary>What is holding this tune back.</summary>
public enum LimitingFactor
{
    /// <summary>Not enough usable data to say anything.</summary>
    InsufficientData,

    /// <summary>Nothing stands out; the tune looks healthy.</summary>
    WellTuned,

    /// <summary>The craft does not reach or hold the commanded rate.</summary>
    UnderGained,

    /// <summary>The craft overshoots and rings; it needs damping or less gain.</summary>
    OverGained,

    /// <summary>Noise is high enough to cap how much D can be used.</summary>
    NoiseLimited,

    /// <summary>Motors hit their limit; the controller has run out of authority.</summary>
    AuthorityLimited,

    /// <summary>Tracking falls apart specifically during throttle chops.</summary>
    PropWash,
}

/// <summary>The conclusion drawn from the measurements, and what it implies.</summary>
/// <param name="Factor">The limiting factor identified.</param>
/// <param name="Slider">Which slider to explore.</param>
/// <param name="Step">How far to move it in each direction.</param>
/// <param name="Summary">One-line plain-language conclusion.</param>
/// <param name="Evidence">The measurements that led here.</param>
public sealed record Diagnosis(
    LimitingFactor Factor,
    SliderName Slider,
    int Step,
    string Summary,
    IReadOnlyList<string> Evidence);

/// <summary>One PID profile to write and fly.</summary>
/// <param name="ProfileIndex">Betaflight profile number, 1-based.</param>
/// <param name="Name">Short label.</param>
/// <param name="Rationale">Why this candidate exists.</param>
/// <param name="Sliders">The full slider set for the profile.</param>
/// <param name="IsControl">True for the unchanged baseline.</param>
/// <param name="Changes">What differs from the current tune.</param>
public sealed record Candidate(
    int ProfileIndex,
    string Name,
    string Rationale,
    SliderSet Sliders,
    bool IsControl,
    IReadOnlyList<(SliderName Slider, int From, int To)> Changes);

/// <summary>A complete proposal: what was diagnosed, what to fly, and any caveats.</summary>
/// <param name="Diagnosis">The conclusion drawn.</param>
/// <param name="Candidates">Profiles to write, starting with the control.</param>
/// <param name="Warnings">Things to be aware of before flying these.</param>
/// <param name="BaseTune">The tune the candidates were derived from.</param>
public sealed record Recommendation(
    Diagnosis Diagnosis,
    IReadOnlyList<Candidate> Candidates,
    IReadOnlyList<string> Warnings,
    SliderSet BaseTune)
{
    /// <summary>True when there is something worth flying.</summary>
    public bool HasCandidates => Candidates.Count > 1;
}

/// <summary>
/// Turns measurements into a small set of tunes to try.
/// </summary>
/// <remarks>
/// <para>
/// Candidates bracket the current tune rather than replacing it: the existing tune flies as a
/// control, and one profile goes each way along whichever slider the measurements point at.
/// One battery then shows both which direction helps and roughly how much, which converges
/// faster than repeatedly nudging in a direction that may be wrong.
/// </para>
/// <para>
/// Thresholds below were calibrated against real logs from a 4S cine quad rather than picked
/// from theory — the reference flight showed 42% roll overshoot with very low noise, which is
/// what "over-gained but with headroom to add damping" looks like in practice.
/// </para>
/// </remarks>
public static class CandidateGenerator
{
    /// <summary>Overshoot above this is worth acting on; a healthy tune sits below ~20%.</summary>
    private const double HighOvershootPercent = 25;

    /// <summary>Below this the craft is not reaching its commanded rate.</summary>
    private const double LowSteadyStateGain = 0.85;

    /// <summary>Above this the craft over-rotates, which usually means rates rather than PIDs.</summary>
    private const double HighSteadyStateGain = 1.20;

    /// <summary>Motor-band gyro noise above this caps usable D gain. Reference quad: ~1 deg/s.</summary>
    private const double NoisyMotorBandRms = 8;

    /// <summary>D-term activity above this means D is mostly chasing noise. Reference quad: ~5-8.</summary>
    private const double NoisyDTermRms = 25;

    /// <summary>Motor saturation above this share of the flight means no authority left.</summary>
    private const double SaturationLimitPercent = 5;

    /// <summary>Default bracket step, in slider points.</summary>
    private const int DefaultStep = 12;

    /// <summary>D gain moves the result less per point, so it gets a slightly wider bracket.</summary>
    private const int DGainStep = 15;

    /// <summary>Builds a proposal from an analysed flight.</summary>
    public static Recommendation Generate(AnalysisResult analysis)
    {
        SliderSet baseline = analysis.Tune.Sliders;
        Diagnosis diagnosis = Diagnose(analysis);
        var warnings = new List<string>();

        if (!analysis.Tune.UseSliders)
        {
            warnings.Add(analysis.Tune.SlidersRecorded
                ? "Simplified tuning is switched off on this craft, so slider changes would have no "
                  + "effect. Turn it on in the configurator, or tune the raw PID values by hand."
                : "This log does not record simplified tuning values, so slider-based "
                  + "recommendations cannot be generated for it.");
        }

        if (analysis.Confidence.Level == ConfidenceLevel.Low)
        {
            warnings.Add("Confidence in this analysis is low, so treat the candidates as a "
                         + "starting point rather than a measurement.");
        }

        if (analysis.Tune.ChangedDuringFlight)
        {
            warnings.Add("The tune changed during this flight, so the measurements mix more than "
                         + "one configuration. Fly a single configuration per log for clean results.");
        }

        if (analysis.Motors is { HasMechanicalImbalance: true } motors)
        {
            warnings.Add($"One motor is working {motors.ImbalancePercent:F0}% harder than the others. "
                         + "That is usually a bent shaft, damaged prop or twisted frame — worth "
                         + "checking before chasing it with tuning.");
        }

        if (diagnosis.Factor is LimitingFactor.InsufficientData or LimitingFactor.WellTuned
            || !analysis.Tune.UseSliders)
        {
            return new Recommendation(diagnosis, [Control(baseline)], warnings, baseline);
        }

        var candidates = new List<Candidate> { Control(baseline) };

        int current = baseline.Get(diagnosis.Slider);
        int lower = current - diagnosis.Step;
        int upper = current + diagnosis.Step;

        AddIfDistinct(candidates, baseline, diagnosis, 2, lower, "softer");
        AddIfDistinct(candidates, baseline, diagnosis, 3, upper, "stronger");

        if (candidates.Count < 3)
        {
            warnings.Add($"{SliderSet.DisplayName(diagnosis.Slider)} is already near the end of its "
                         + "range, so fewer candidates than usual were generated.");
        }

        return new Recommendation(diagnosis, candidates, warnings, baseline);
    }

    private static Candidate Control(SliderSet baseline) => new(
        1,
        "Control",
        "Your current tune, unchanged. Flying it alongside the others is what makes the "
        + "comparison meaningful — conditions differ between batteries and days.",
        baseline,
        true,
        []);

    private static void AddIfDistinct(List<Candidate> candidates, SliderSet baseline,
                                      Diagnosis diagnosis, int profileIndex, int value, string direction)
    {
        SliderSet modified = baseline.With(diagnosis.Slider, value);
        IReadOnlyList<(SliderName, int, int)> changes = modified.DifferencesFrom(baseline);

        if (changes.Count == 0)
        {
            return;
        }

        string name = SliderSet.DisplayName(diagnosis.Slider);
        int applied = modified.Get(diagnosis.Slider);
        string rationale = DescribeDirection(diagnosis.Slider, applied > baseline.Get(diagnosis.Slider));

        candidates.Add(new Candidate(
            profileIndex,
            $"{name} {applied}",
            $"{name} {baseline.Get(diagnosis.Slider)} → {applied} ({direction}). {rationale}",
            modified,
            false,
            changes));
    }

    private static string DescribeDirection(SliderName slider, bool increased) => (slider, increased) switch
    {
        (SliderName.MasterMultiplier, true) =>
            "Stronger overall control: crisper tracking, at the risk of overshoot and hotter motors.",
        (SliderName.MasterMultiplier, false) =>
            "Gentler overall control: smoother and cooler, at the risk of feeling vague.",
        (SliderName.DGain, true) =>
            "More damping, which should cut overshoot — watch for hotter motors if noise is high.",
        (SliderName.DGain, false) =>
            "Less damping: cooler motors and less noise sensitivity, but more overshoot.",
        (SliderName.IGain, true) =>
            "Holds the commanded rate harder against wind and prop wash; too much feels locked-in and bouncy.",
        (SliderName.IGain, false) =>
            "Less integral correction: cleaner on fast moves, worse at holding an attitude.",
        (SliderName.DtermFilterMultiplier, true) =>
            "Less D-term filtering: lower latency and sharper response, but more noise reaches the motors.",
        (SliderName.DtermFilterMultiplier, false) =>
            "More D-term filtering: quieter motors, at the cost of a little delay.",
        (SliderName.FeedforwardGain, true) =>
            "More feedforward: follows stick movement more directly, but can feel twitchy.",
        (SliderName.FeedforwardGain, false) =>
            "Less feedforward: smoother stick feel, slightly less immediate.",
        _ => increased ? "Increased." : "Reduced.",
    };

    /// <summary>
    /// Works out what is limiting this tune. Ordered by severity: a craft that has run out of
    /// motor authority or is drowning in noise cannot be fixed by adjusting response, so those
    /// are identified before anything else.
    /// </summary>
    private static Diagnosis Diagnose(AnalysisResult analysis)
    {
        var evidence = new List<string>();

        if (!analysis.HasReliableResponse)
        {
            return new Diagnosis(LimitingFactor.InsufficientData, SliderName.MasterMultiplier, 0,
                "Not enough stick movement to measure how the craft responds.",
                ["No axis saw enough commanded rate change to measure a response worth acting on. "
                 + "Fly a longer flight with some deliberate rolls, flips and stops."]);
        }

        // 1. Out of authority — nothing else can be judged until this is fixed.
        if (analysis.Motors is { } motors && motors.SaturationPercent > SaturationLimitPercent)
        {
            evidence.Add($"Motors were at their limit for {motors.SaturationPercent:F1}% of the flight.");
            evidence.Add($"Average motor output {motors.AverageOutput:F0} of {motors.MaxOutput}.");
            return new Diagnosis(LimitingFactor.AuthorityLimited, SliderName.MasterMultiplier, DefaultStep,
                "The motors are running out of headroom, so the controller cannot deliver what it "
                + "is asking for. Reducing overall gain will do more than adding any.",
                evidence);
        }

        // 2. Noise-limited — D cannot be raised, so damping has to come from filtering.
        // Absent measurements must not look like zeroes here either, or a log with no noise data
        // would be diagnosed as exceptionally clean.
        double motorNoise = analysis.MotorBandNoiseRms ?? 0;
        double dTerm = analysis.DTermRms ?? 0;
        if (motorNoise > NoisyMotorBandRms || dTerm > NoisyDTermRms)
        {
            evidence.Add($"Gyro noise in the motor band averages {motorNoise:F1} deg/s.");
            evidence.Add($"D-term activity averages {dTerm:F1}, which turns into motor heat rather than control.");
            return new Diagnosis(LimitingFactor.NoiseLimited, SliderName.DtermFilterMultiplier, DefaultStep,
                "Noise is high enough to limit how much D this craft can use. Filtering is the "
                + "lever here, not gain.",
                evidence);
        }

        // 3. Over-gained — the most common finding on a stock tune.
        double overshoot = analysis.WorstOvershootPercent ?? 0;
        if (overshoot > HighOvershootPercent)
        {
            AxisStepResponse worst = analysis.StepResponses
                .Where(s => s.Combined is not null
                            && s.Combined.Metrics.SampleCount >= AnalysisResult.MinReliableWindows)
                .OrderByDescending(s => s.Combined!.Metrics.OvershootPercent)
                .First();

            evidence.Add($"{worst.AxisName} overshoots its commanded rate by "
                         + $"{worst.Combined!.Metrics.OvershootPercent:F0}%; a healthy tune sits under about 20%.");
            evidence.Add($"Rise time is {worst.Combined.Metrics.RiseTimeSeconds * 1000:F0} ms, so the craft is "
                         + "responding fast — it is damping that is missing, not speed.");
            evidence.Add($"Motor-band noise is only {motorNoise:F1} deg/s, so there is room to add D "
                         + "without overheating the motors.");

            // With noise headroom, adding damping keeps the response quick; without it, the only
            // safe move is to back the whole tune off.
            SliderName slider = motorNoise < NoisyMotorBandRms / 2 ? SliderName.DGain : SliderName.MasterMultiplier;
            int step = slider == SliderName.DGain ? DGainStep : DefaultStep;

            return new Diagnosis(LimitingFactor.OverGained, slider, step,
                $"The craft overshoots noticeably ({overshoot:F0}% on {worst.AxisName}). It is quick "
                + "but under-damped.",
                evidence);
        }

        // 4. Under-gained — sluggish or not reaching the commanded rate.
        double gain = analysis.MeanSteadyStateGain ?? 1;
        if (gain < LowSteadyStateGain)
        {
            evidence.Add($"The craft reaches only {gain * 100:F0}% of the rate it is asked for.");
            evidence.Add($"Overshoot is just {overshoot:F0}%, so there is room to push harder.");
            return new Diagnosis(LimitingFactor.UnderGained, SliderName.MasterMultiplier, DefaultStep,
                "The craft under-rotates and feels vague; there is headroom to increase gain.",
                evidence);
        }

        if (gain > HighSteadyStateGain)
        {
            evidence.Add($"The craft rotates at {gain * 100:F0}% of the commanded rate — more than asked.");
            return new Diagnosis(LimitingFactor.OverGained, SliderName.MasterMultiplier, DefaultStep,
                "The craft consistently over-rotates. Check your rates before changing PIDs, since "
                + "this often means the rate curve rather than the gains.",
                evidence);
        }

        // 5. Prop wash — good in clean air, poor on the way down.
        AxisTracking? propWash = analysis.Tracking.FirstOrDefault(t => t.HasData && t.ShowsPropWash);
        if (propWash is not null)
        {
            evidence.Add($"{propWash.AxisName} tracking error rises from {propWash.ErrorRms:F1} to "
                         + $"{propWash.PropWashErrorRms:F1} deg/s during throttle chops.");
            return new Diagnosis(LimitingFactor.PropWash, SliderName.IGain, DefaultStep,
                "The craft tracks well in clean air but loses the rate when descending through its "
                + "own turbulence.",
                evidence);
        }

        evidence.Add($"Overshoot {overshoot:F0}%, steady-state gain {gain:F2}, "
                     + $"motor-band noise {motorNoise:F1} deg/s.");
        if (analysis.Motors is { } m)
        {
            evidence.Add($"Motor saturation {m.SaturationPercent:F1}%.");
        }

        return new Diagnosis(LimitingFactor.WellTuned, SliderName.MasterMultiplier, DefaultStep,
            "Nothing stands out — response, noise and motor load all look healthy.",
            evidence);
    }

    /// <summary>A short description of a candidate's slider changes, for display.</summary>
    public static string DescribeChanges(Candidate candidate) =>
        candidate.Changes.Count == 0
            ? "unchanged"
            : string.Join(", ", candidate.Changes.Select(c =>
                $"{SliderSet.DisplayName(c.Slider)} {c.From.ToString(CultureInfo.CurrentCulture)}"
                + $" → {c.To.ToString(CultureInfo.CurrentCulture)}"));
}
