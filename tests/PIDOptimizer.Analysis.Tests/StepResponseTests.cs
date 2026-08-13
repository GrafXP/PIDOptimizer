// PIDOptimizer.Analysis tests — GPL-3.0-or-later. See LICENSE.

using PIDOptimizer.Analysis.Metrics;

namespace PIDOptimizer.Analysis.Tests;

/// <summary>
/// Validates the deconvolution against systems whose true response is known analytically.
/// </summary>
/// <remarks>
/// This is the one algorithm in the project that could be badly wrong while still producing a
/// plausible-looking curve, and every tuning recommendation rests on it. So rather than
/// freezing its output as a golden file — which would only prove it still does whatever it did
/// first — it is driven with a second-order system whose overshoot and peak time follow closed
/// forms, and checked against those.
/// </remarks>
public class StepResponseTests
{
    private const double SampleRateHz = 1008.0;

    /// <summary>
    /// A damped second-order system, the standard model of a rate-controlled axis.
    /// Overshoot and peak time depend only on the damping ratio and natural frequency:
    ///   overshoot = 100·exp(−πζ/√(1−ζ²)),  peak time = π/(ωn·√(1−ζ²)).
    /// </summary>
    private static double[] SimulateSecondOrder(double[] input, double dampingRatio,
                                                double naturalFrequencyHz, double sampleRateHz)
    {
        double dt = 1.0 / sampleRateHz;
        double wn = 2 * Math.PI * naturalFrequencyHz;
        var output = new double[input.Length];

        double position = 0;
        double velocity = 0;
        for (int i = 0; i < input.Length; i++)
        {
            // Semi-implicit Euler: stable and accurate at these step sizes.
            double acceleration = (wn * wn * (input[i] - position)) - (2 * dampingRatio * wn * velocity);
            velocity += acceleration * dt;
            position += velocity * dt;
            output[i] = position;
        }

        return output;
    }

    private static double AnalyticOvershootPercent(double zeta) =>
        100 * Math.Exp(-Math.PI * zeta / Math.Sqrt(1 - (zeta * zeta)));

    private static double AnalyticPeakTimeSeconds(double zeta, double naturalFrequencyHz) =>
        Math.PI / (2 * Math.PI * naturalFrequencyHz * Math.Sqrt(1 - (zeta * zeta)));

    /// <summary>
    /// Stick input resembling real flying: sustained holds at varying rates with sharp
    /// transitions, rather than a clean impulse train the method could exploit.
    /// </summary>
    private static double[] SyntheticStickInput(int sampleCount, int seed = 12345)
    {
        var random = new Random(seed);
        var input = new double[sampleCount];
        double target = 0;
        double current = 0;
        int holdRemaining = 0;

        for (int i = 0; i < sampleCount; i++)
        {
            if (holdRemaining-- <= 0)
            {
                target = (random.NextDouble() * 600) - 300;
                holdRemaining = random.Next((int)(0.15 * SampleRateHz), (int)(0.8 * SampleRateHz));
            }

            // Sticks move fast but not instantly; this keeps the input physically reasonable.
            current += Math.Clamp(target - current, -25, 25);
            input[i] = current;
        }

        return input;
    }

    [Theory]
    [InlineData(0.4, 8.0)]
    [InlineData(0.5, 8.0)]
    [InlineData(0.6, 10.0)]
    public void RecoversOvershootOfAKnownSystem(double zeta, double naturalFrequencyHz)
    {
        double[] input = SyntheticStickInput((int)(60 * SampleRateHz));
        double[] output = SimulateSecondOrder(input, zeta, naturalFrequencyHz, SampleRateHz);

        AxisStepResponse result = StepResponseAnalyzer.Analyze(input, output, SampleRateHz);

        Assert.True(result.HasData, "No usable windows were found in the synthetic flight.");
        StepResponseMetrics metrics = result.Combined!.Metrics;

        double expected = AnalyticOvershootPercent(zeta);
        Assert.True(Math.Abs(metrics.OvershootPercent - expected) < 6.0,
            $"Overshoot for zeta={zeta}: expected ~{expected:F1}%, measured {metrics.OvershootPercent:F1}%. "
            + "The deconvolution is not recovering the system's real behaviour.");
    }

    [Fact]
    public void RecoversPeakTimeOfAKnownSystem()
    {
        const double zeta = 0.5;
        const double naturalFrequencyHz = 8.0;

        double[] input = SyntheticStickInput((int)(60 * SampleRateHz));
        double[] output = SimulateSecondOrder(input, zeta, naturalFrequencyHz, SampleRateHz);

        AxisStepResponse result = StepResponseAnalyzer.Analyze(input, output, SampleRateHz);
        StepResponseMetrics metrics = result.Combined!.Metrics;

        double expected = AnalyticPeakTimeSeconds(zeta, naturalFrequencyHz);
        Assert.True(Math.Abs(metrics.PeakTimeSeconds - expected) < 0.3 * expected,
            $"Peak time: expected ~{expected * 1000:F0} ms, measured {metrics.PeakTimeSeconds * 1000:F0} ms.");
    }

    [Theory]
    [InlineData(0.5, 8.0)]
    [InlineData(0.7, 12.0)]
    public void RecoversRiseTimeOfAKnownSystem(double zeta, double naturalFrequencyHz)
    {
        // Rise time drives the "is this craft sluggish" judgement, so it has to be measured and
        // not merely smoothed into something plausible. The standard approximation for a
        // second-order system is t(10-90%) ~ (2.16*zeta + 0.60) / wn for 0.3 <= zeta <= 0.8.
        double[] input = SyntheticStickInput((int)(60 * SampleRateHz));
        double[] output = SimulateSecondOrder(input, zeta, naturalFrequencyHz, SampleRateHz);

        AxisStepResponse result = StepResponseAnalyzer.Analyze(input, output, SampleRateHz);
        double measured = result.Combined!.Metrics.RiseTimeSeconds;

        double wn = 2 * Math.PI * naturalFrequencyHz;
        double expected = ((2.16 * zeta) + 0.60) / wn;

        Assert.True(Math.Abs(measured - expected) < 0.4 * expected,
            $"Rise time for zeta={zeta}, fn={naturalFrequencyHz}Hz: expected ~{expected * 1000:F0} ms, "
            + $"measured {measured * 1000:F0} ms.");
    }

    [Fact]
    public void DistinguishesWellDampedFromUnderDamped()
    {
        // The discriminating case for tuning: a well-damped craft must not be reported as
        // overshooting, or the tool would recommend reducing gains that are already correct.
        double[] input = SyntheticStickInput((int)(60 * SampleRateHz));

        double[] underDamped = SimulateSecondOrder(input, 0.35, 8.0, SampleRateHz);
        double[] wellDamped = SimulateSecondOrder(input, 0.95, 8.0, SampleRateHz);

        double under = StepResponseAnalyzer.Analyze(input, underDamped, SampleRateHz).Combined!.Metrics.OvershootPercent;
        double well = StepResponseAnalyzer.Analyze(input, wellDamped, SampleRateHz).Combined!.Metrics.OvershootPercent;

        Assert.True(well < 6.0, $"Well-damped system reported {well:F1}% overshoot; expected almost none.");
        Assert.True(under > well + 8.0,
            $"Under-damped ({under:F1}%) and well-damped ({well:F1}%) are not clearly distinguished.");
    }

    [Fact]
    public void ReportsUnitGainWhenTheCraftFollowsExactly()
    {
        double[] input = SyntheticStickInput((int)(60 * SampleRateHz));
        double[] output = SimulateSecondOrder(input, 0.7, 10.0, SampleRateHz);

        AxisStepResponse result = StepResponseAnalyzer.Analyze(input, output, SampleRateHz);

        // The simulated system has unity DC gain, so the recovered response must settle at 1.
        Assert.InRange(result.Combined!.Metrics.SteadyStateGain, 0.85, 1.15);
    }

    [Fact]
    public void DetectsAnAxisThatUnderShootsItsCommandedRate()
    {
        // A craft that only ever reaches 70% of the commanded rate must be reported as such;
        // this is what a badly under-gained tune looks like.
        double[] input = SyntheticStickInput((int)(60 * SampleRateHz));
        double[] output = SimulateSecondOrder(input, 0.7, 10.0, SampleRateHz);
        for (int i = 0; i < output.Length; i++)
        {
            output[i] *= 0.7;
        }

        AxisStepResponse result = StepResponseAnalyzer.Analyze(input, output, SampleRateHz);
        Assert.InRange(result.Combined!.Metrics.SteadyStateGain, 0.6, 0.8);
    }

    [Fact]
    public void ReportsNoDataWhenTheSticksNeverMoved()
    {
        var input = new double[(int)(30 * SampleRateHz)];
        double[] output = SimulateSecondOrder(input, 0.5, 8.0, SampleRateHz);

        AxisStepResponse result = StepResponseAnalyzer.Analyze(input, output, SampleRateHz);

        Assert.False(result.HasData);
    }
}
