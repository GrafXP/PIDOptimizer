// PIDOptimizer.Analysis tests — GPL-3.0-or-later. See LICENSE.

using PIDOptimizer.Analysis.Metrics;
using PIDOptimizer.Analysis.Tuning;

namespace PIDOptimizer.Analysis.Tests;

/// <summary>
/// Tests the diagnosis and the CLI it produces.
/// </summary>
/// <remarks>
/// The output of this layer gets pasted into a flight controller and then flown, so the checks
/// here are about the things that would either ruin an experiment silently or produce a profile
/// that behaves differently from what was proposed.
/// </remarks>
public class TuningTests
{
    private static SliderSet Stock => new(
        SimplifiedPidsMode.RollPitchYaw,
        MasterMultiplier: 100, PiGain: 100, IGain: 100, DGain: 100, DMaxGain: 100,
        FeedforwardGain: 100, PitchPiGain: 100, PitchDGain: 100,
        GyroFilter: 1, GyroFilterMultiplier: 110, DtermFilter: 1, DtermFilterMultiplier: 100);

    private static StepResponseCurve Curve(double overshootPercent, double gain, double riseMs, int windows)
    {
        var metrics = new StepResponseMetrics(
            DelaySeconds: 0.003,
            RiseTimeSeconds: riseMs / 1000.0,
            OvershootPercent: overshootPercent,
            PeakTimeSeconds: 0.03,
            SettlingTimeSeconds: 0.2,
            SteadyStateGain: gain,
            ResidualRipple: 0.04,
            SampleCount: windows);

        return new StepResponseCurve("all inputs", [0, 1], [0, gain], metrics);
    }

    private static AnalysisResult BuildAnalysis(
        double overshoot = 10,
        double gain = 1.0,
        double motorBandNoise = 1.0,
        double dTermRms = 5,
        double saturationPercent = 0.3,
        double imbalancePercent = 4,
        SliderSet? sliders = null,
        ConfidenceLevel confidence = ConfidenceLevel.Good)
    {
        var responses = new List<AxisStepResponse>();
        foreach ((int axis, string name) in new[] { (0, "Roll"), (1, "Pitch"), (2, "Yaw") })
        {
            StepResponseCurve curve = Curve(overshoot, gain, 12, 90);
            responses.Add(new AxisStepResponse(axis, name, curve, curve, curve));
        }

        var noise = new List<AxisNoise>();
        foreach ((int axis, string name) in new[] { (0, "Roll"), (1, "Pitch"), (2, "Yaw") })
        {
            noise.Add(new AxisNoise(axis, name, null, null, null,
                [new NoiseBand("motor", 120, 400, motorBandNoise)], [], dTermRms));
        }

        var motors = new MotorMetrics(saturationPercent, 1060, 238, [1050, 1060, 1070, 1060],
            imbalancePercent, 2047);

        var tracking = new List<AxisTracking>
        {
            new(0, "Roll", 5.0, 0.07, 6.0, 20000),
            new(1, "Pitch", 4.3, 0.09, 4.3, 20000),
            new(2, "Yaw", 4.4, 0.05, 4.4, 20000),
        };

        var tune = new TuneState(sliders ?? Stock, true,
            [45, 80, 40], [47, 84, 46], [45, 80, 0], [120, 125, 120],
            37, 75, 150, 0, 3, []);

        return new AnalysisResult("test.bbl", 1, "Cine1", 120, tune, responses, noise, motors, tracking,
            new AnalysisConfidence(confidence, ["synthetic"]));
    }

    // ---- slider bounds -------------------------------------------------------------------

    [Theory]
    [InlineData(SliderName.MasterMultiplier, 250, 200)]
    [InlineData(SliderName.MasterMultiplier, -30, 0)]
    [InlineData(SliderName.DGain, 999, 200)]
    [InlineData(SliderName.DtermFilterMultiplier, 2, 10)]   // filter sliders bottom out at 10
    [InlineData(SliderName.GyroFilterMultiplier, 0, 10)]
    public void ClampsSlidersToFirmwareLimits(SliderName slider, int requested, int expected)
    {
        Assert.Equal(expected, Stock.With(slider, requested).Get(slider));
    }

    // ---- diagnosis -----------------------------------------------------------------------

    [Fact]
    public void DiagnosesAnOverGainedCraft()
    {
        Recommendation r = CandidateGenerator.Generate(BuildAnalysis(overshoot: 42));

        Assert.Equal(LimitingFactor.OverGained, r.Diagnosis.Factor);
        Assert.True(r.HasCandidates);
    }

    [Fact]
    public void DiagnosesAnUnderGainedCraft()
    {
        Recommendation r = CandidateGenerator.Generate(BuildAnalysis(overshoot: 4, gain: 0.72));

        Assert.Equal(LimitingFactor.UnderGained, r.Diagnosis.Factor);
        Assert.Equal(SliderName.MasterMultiplier, r.Diagnosis.Slider);
    }

    [Fact]
    public void SaturationOutranksOvershoot()
    {
        // A craft out of motor authority cannot be judged on its response, so saturation has to
        // win — otherwise the tool would recommend adding gain the motors cannot deliver.
        Recommendation r = CandidateGenerator.Generate(
            BuildAnalysis(overshoot: 42, saturationPercent: 18));

        Assert.Equal(LimitingFactor.AuthorityLimited, r.Diagnosis.Factor);
    }

    [Fact]
    public void NoiseOutranksOvershoot()
    {
        Recommendation r = CandidateGenerator.Generate(
            BuildAnalysis(overshoot: 42, motorBandNoise: 30, dTermRms: 60));

        Assert.Equal(LimitingFactor.NoiseLimited, r.Diagnosis.Factor);
        Assert.Equal(SliderName.DtermFilterMultiplier, r.Diagnosis.Slider);
    }

    [Fact]
    public void AddsDampingWhenThereIsNoiseHeadroomButBacksOffGainWhenThereIsNot()
    {
        // Both craft overshoot equally; only the quiet one can afford more D.
        Recommendation quiet = CandidateGenerator.Generate(BuildAnalysis(overshoot: 42, motorBandNoise: 1));
        Recommendation noisy = CandidateGenerator.Generate(BuildAnalysis(overshoot: 42, motorBandNoise: 6));

        Assert.Equal(SliderName.DGain, quiet.Diagnosis.Slider);
        Assert.Equal(SliderName.MasterMultiplier, noisy.Diagnosis.Slider);
    }

    [Fact]
    public void ReportsAHealthyTuneAsWellTuned()
    {
        Recommendation r = CandidateGenerator.Generate(BuildAnalysis(overshoot: 12, gain: 1.0));

        Assert.Equal(LimitingFactor.WellTuned, r.Diagnosis.Factor);
        Assert.False(r.HasCandidates);
    }

    [Fact]
    public void WarnsAboutMechanicalImbalanceRatherThanTuningAroundIt()
    {
        Recommendation r = CandidateGenerator.Generate(BuildAnalysis(imbalancePercent: 25));

        Assert.Contains(r.Warnings, w => w.Contains("harder than the others", StringComparison.Ordinal));
    }

    [Fact]
    public void RefusesSliderAdviceWhenSimplifiedTuningIsOff()
    {
        SliderSet off = Stock with { PidsMode = SimplifiedPidsMode.Off };
        Recommendation r = CandidateGenerator.Generate(BuildAnalysis(overshoot: 42, sliders: off));

        Assert.False(r.HasCandidates);
        Assert.Contains(r.Warnings, w => w.Contains("switched off", StringComparison.Ordinal));
    }

    // ---- candidates ----------------------------------------------------------------------

    [Fact]
    public void BracketsTheCurrentTuneInBothDirections()
    {
        Recommendation r = CandidateGenerator.Generate(BuildAnalysis(overshoot: 42));

        Assert.Equal(3, r.Candidates.Count);
        Assert.True(r.Candidates[0].IsControl);
        Assert.Empty(r.Candidates[0].Changes);

        int baseline = r.BaseTune.Get(r.Diagnosis.Slider);
        int lower = r.Candidates[1].Sliders.Get(r.Diagnosis.Slider);
        int upper = r.Candidates[2].Sliders.Get(r.Diagnosis.Slider);

        Assert.True(lower < baseline, "Second candidate should sit below the current tune.");
        Assert.True(upper > baseline, "Third candidate should sit above the current tune.");
    }

    [Fact]
    public void ControlCandidateIsIdenticalToTheCurrentTune()
    {
        AnalysisResult analysis = BuildAnalysis(overshoot: 42);
        Recommendation r = CandidateGenerator.Generate(analysis);

        Assert.Equal(analysis.Tune.Sliders, r.Candidates[0].Sliders);
    }

    [Fact]
    public void EveryGeneratedValueStaysWithinFirmwareBounds()
    {
        // Sweep from one end of the range to the other; nothing may escape the limits.
        for (int master = 0; master <= 200; master += 10)
        {
            SliderSet sliders = Stock with { MasterMultiplier = master, DGain = master };
            Recommendation r = CandidateGenerator.Generate(
                BuildAnalysis(overshoot: 42, sliders: sliders));

            foreach (Candidate candidate in r.Candidates)
            {
                foreach (SliderName slider in Enum.GetValues<SliderName>())
                {
                    int value = candidate.Sliders.Get(slider);
                    Assert.InRange(value, SliderSet.MinimumFor(slider), SliderSet.Max);
                }
            }
        }
    }

    // ---- generated CLI -------------------------------------------------------------------

    [Fact]
    public void GeneratedCliUsesZeroBasedProfileIndices()
    {
        // The CLI numbers profiles from zero while the configurator numbers them from one.
        // Getting this wrong would silently write every candidate to the wrong profile.
        Recommendation r = CandidateGenerator.Generate(BuildAnalysis(overshoot: 42));
        string script = CliScript.Build(r, "test.bbl session 1", "Cine1");

        string[] profileCommands = [.. script
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("profile ", StringComparison.Ordinal))];

        Assert.Contains("profile 0", profileCommands);
        Assert.Contains("profile 1", profileCommands);
        Assert.Contains("profile 2", profileCommands);
        Assert.DoesNotContain("profile 3", profileCommands);
    }

    [Fact]
    public void GeneratedCliAppliesSimplifiedTuningForEveryProfile()
    {
        // Setting the sliders alone stores them without recomputing the PIDs, so a script
        // missing this would appear to work and change nothing at all.
        Recommendation r = CandidateGenerator.Generate(BuildAnalysis(overshoot: 42));
        string script = CliScript.Build(r, "test.bbl session 1", "Cine1");

        int applyCount = script.Split("simplified_tuning apply").Length - 1;
        Assert.Equal(r.Candidates.Count, applyCount);
    }

    [Fact]
    public void GeneratedCliEndsBySavingOnTheControlProfile()
    {
        Recommendation r = CandidateGenerator.Generate(BuildAnalysis(overshoot: 42));
        string[] lines = [.. CliScript.Build(r, "test.bbl session 1", "Cine1")
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))];

        Assert.Equal("save", lines[^1]);
        Assert.Equal("profile 0", lines[^2]);
    }

    [Fact]
    public void GeneratedCliFullyDefinesEachProfile()
    {
        // Profiles may hold values from a previous experiment, so each block writes every
        // slider rather than only the ones that changed.
        Recommendation r = CandidateGenerator.Generate(BuildAnalysis(overshoot: 42));
        string script = CliScript.Build(r, "test.bbl session 1", "Cine1");

        foreach (SliderName slider in Enum.GetValues<SliderName>())
        {
            int occurrences = script.Split($"set {SliderSet.CliName(slider)} = ").Length - 1;
            Assert.Equal(r.Candidates.Count, occurrences);
        }
    }

    [Fact]
    public void GeneratedCliContainsOnlyRecognisableCommands()
    {
        Recommendation r = CandidateGenerator.Generate(BuildAnalysis(overshoot: 42));

        foreach (string line in CliScript.Build(r, "test.bbl session 1", "Cine1").Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            bool valid = trimmed.StartsWith("set ", StringComparison.Ordinal)
                         || trimmed.StartsWith("profile ", StringComparison.Ordinal)
                         || trimmed == "simplified_tuning apply"
                         || trimmed == "save";

            Assert.True(valid, $"Unrecognised CLI command in generated script: '{trimmed}'");
        }
    }
}
