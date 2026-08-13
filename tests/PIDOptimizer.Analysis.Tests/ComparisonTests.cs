// PIDOptimizer.Analysis tests — GPL-3.0-or-later. See LICENSE.

using PIDOptimizer.Analysis.Comparison;
using PIDOptimizer.Analysis.Metrics;
using PIDOptimizer.Analysis.Tuning;

namespace PIDOptimizer.Analysis.Tests;

/// <summary>
/// Tests the part of the loop that matches flown sessions back to what was proposed.
/// </summary>
/// <remarks>
/// This is what spares the pilot from keeping notes at the field, so it has to be exact. A
/// wrong match would attribute one tune's results to another and send the next round in the
/// wrong direction.
/// </remarks>
public class ComparisonTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "pidopt-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private static SliderSet Sliders(int master = 100, int dGain = 100) => new(
        SimplifiedPidsMode.RollPitchYaw,
        MasterMultiplier: master, PiGain: 100, IGain: 100, DGain: dGain, DMaxGain: 100,
        FeedforwardGain: 100, PitchPiGain: 100, PitchDGain: 100,
        GyroFilter: 1, GyroFilterMultiplier: 110, DtermFilter: 1, DtermFilterMultiplier: 100);

    private static AnalysisResult Analysis(int sessionIndex, SliderSet sliders,
                                           double overshoot, double trackingError,
                                           double duration = 120)
    {
        var metrics = new StepResponseMetrics(0.003, 0.012, overshoot, 0.03, 0.2, 1.0, 0.04, 90);
        var curve = new StepResponseCurve("all inputs", [0, 1], [0, 1], metrics);

        var responses = new List<AxisStepResponse>
        {
            new(0, "Roll", curve, curve, curve),
            new(1, "Pitch", curve, curve, curve),
            new(2, "Yaw", curve, curve, curve),
        };

        var noise = new List<AxisNoise>
        {
            new(0, "Roll", null, null, null, [new NoiseBand("motor", 120, 400, 1.0)], [], 5),
        };

        var tracking = new List<AxisTracking>
        {
            new(0, "Roll", trackingError, 0.07, trackingError, 20000),
        };

        var tune = new TuneState(sliders, true, [45, 80, 40], [47, 84, 46], [45, 80, 0],
            [120, 125, 120], 37, 75, 150, 0, 3, []);

        return new AnalysisResult("flight.bbl", sessionIndex, "Cine1", duration, tune, responses,
            noise, new MotorMetrics(0.3, 1060, 238, [1050, 1060, 1070, 1060], 4, 2047), tracking,
            new AnalysisConfidence(ConfidenceLevel.Good, ["synthetic"]));
    }

    private Recommendation StoredProposal()
    {
        var baseline = Sliders();
        var candidates = new List<Candidate>
        {
            new(1, "Control", "baseline", baseline, true, []),
            new(2, "D gain 85", "softer", baseline.With(SliderName.DGain, 85), false,
                [(SliderName.DGain, 100, 85)]),
            new(3, "D gain 115", "stronger", baseline.With(SliderName.DGain, 115), false,
                [(SliderName.DGain, 100, 115)]),
        };

        var diagnosis = new Diagnosis(LimitingFactor.OverGained, SliderName.DGain, 15,
            "overshoots", ["42% overshoot"]);

        return new Recommendation(diagnosis, candidates, [], baseline);
    }

    [Fact]
    public void StoresAndReloadsAProposal()
    {
        var store = new ExperimentStore(_directory);
        Experiment saved = store.Save(StoredProposal(), "Cine1", "btfl_004.bbl");

        IReadOnlyList<Experiment> loaded = store.LoadAll();

        Assert.Single(loaded);
        Assert.Equal(saved.Id, loaded[0].Id);
        Assert.Equal(3, loaded[0].Candidates.Count);
        Assert.Equal(LimitingFactor.OverGained, loaded[0].Factor);
        Assert.Equal(115, loaded[0].Candidates[2].Sliders.DGain);
    }

    [Fact]
    public void MatchesAFlownSessionToTheCandidateItWasFlying()
    {
        var store = new ExperimentStore(_directory);
        store.Save(StoredProposal(), "Cine1", "btfl_004.bbl");

        var match = store.FindMatch(Sliders(dGain: 115));

        Assert.NotNull(match);
        Assert.Equal("D gain 115", match.Value.Candidate.Name);
        Assert.False(match.Value.Candidate.IsControl);
    }

    [Fact]
    public void DoesNotMatchATuneThatWasNeverProposed()
    {
        // Near-misses must not match: a session flying something else entirely would otherwise
        // be silently credited to a candidate it never used.
        var store = new ExperimentStore(_directory);
        store.Save(StoredProposal(), "Cine1", "btfl_004.bbl");

        Assert.Null(store.FindMatch(Sliders(dGain: 114)));
        Assert.Null(store.FindMatch(Sliders(master: 88)));
    }

    [Fact]
    public void IdentifiesTheCandidatesInAReturningFlight()
    {
        var store = new ExperimentStore(_directory);
        store.Save(StoredProposal(), "Cine1", "btfl_004.bbl");

        // Three arms in one file, flown in profile order.
        var analyses = new List<AnalysisResult>
        {
            Analysis(1, Sliders(), overshoot: 42, trackingError: 5.0),
            Analysis(2, Sliders(dGain: 85), overshoot: 55, trackingError: 6.4),
            Analysis(3, Sliders(dGain: 115), overshoot: 21, trackingError: 3.9),
        };

        ComparisonReport report = SessionComparer.Compare(analyses, store);

        Assert.True(report.IsMeaningful);
        Assert.Equal("Control", report.Sessions[0].CandidateName);
        Assert.Equal("D gain 85", report.Sessions[1].CandidateName);
        Assert.Equal("D gain 115", report.Sessions[2].CandidateName);
        Assert.True(report.Sessions[0].IsControl);
    }

    [Fact]
    public void PicksTheSessionThatActuallyPerformedBest()
    {
        var store = new ExperimentStore(_directory);
        store.Save(StoredProposal(), "Cine1", "btfl_004.bbl");

        var analyses = new List<AnalysisResult>
        {
            Analysis(1, Sliders(), overshoot: 42, trackingError: 5.0),
            Analysis(2, Sliders(dGain: 85), overshoot: 55, trackingError: 6.4),
            Analysis(3, Sliders(dGain: 115), overshoot: 21, trackingError: 3.9),
        };

        ComparisonReport report = SessionComparer.Compare(analyses, store);

        Assert.Equal(2, report.WinnerIndex);
        Assert.Contains("D gain 115", report.Verdict, StringComparison.Ordinal);
    }

    [Fact]
    public void SaysSoWhenTheControlWins()
    {
        var store = new ExperimentStore(_directory);
        store.Save(StoredProposal(), "Cine1", "btfl_004.bbl");

        var analyses = new List<AnalysisResult>
        {
            Analysis(1, Sliders(), overshoot: 12, trackingError: 3.0),
            Analysis(2, Sliders(dGain: 85), overshoot: 40, trackingError: 6.0),
            Analysis(3, Sliders(dGain: 115), overshoot: 35, trackingError: 5.5),
        };

        ComparisonReport report = SessionComparer.Compare(analyses, store);

        Assert.Equal(0, report.WinnerIndex);
        Assert.Contains("current tune came out best", report.Verdict, StringComparison.Ordinal);
    }

    [Fact]
    public void FlagsWhenEverySessionFlewTheSameTune()
    {
        var analyses = new List<AnalysisResult>
        {
            Analysis(1, Sliders(), overshoot: 42, trackingError: 5.0),
            Analysis(2, Sliders(), overshoot: 44, trackingError: 5.2),
        };

        ComparisonReport report = SessionComparer.Compare(analyses);

        Assert.Contains(report.Caveats,
            c => c.Contains("same tune", StringComparison.Ordinal));
    }

    [Fact]
    public void FlagsWildlyDifferentFlightLengths()
    {
        var analyses = new List<AnalysisResult>
        {
            Analysis(1, Sliders(), 42, 5.0, duration: 150),
            Analysis(2, Sliders(dGain: 115), 21, 3.9, duration: 20),
        };

        ComparisonReport report = SessionComparer.Compare(analyses);

        Assert.Contains(report.Caveats,
            c => c.Contains("Flight lengths vary", StringComparison.Ordinal));
    }

    [Fact]
    public void ComparesWithoutAStoreByFallingBackToSessionNumbers()
    {
        var analyses = new List<AnalysisResult>
        {
            Analysis(1, Sliders(), overshoot: 42, trackingError: 5.0),
            Analysis(2, Sliders(dGain: 115), overshoot: 21, trackingError: 3.9),
        };

        ComparisonReport report = SessionComparer.Compare(analyses);

        Assert.Equal("Session 1", report.Sessions[0].Label);
        Assert.Contains(report.Caveats, c => c.Contains("do not match any proposal", StringComparison.Ordinal));
    }
}
