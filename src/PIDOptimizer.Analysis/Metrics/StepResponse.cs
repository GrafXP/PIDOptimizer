// PIDOptimizer.Analysis — GPL-3.0-or-later. See LICENSE.

using System.Numerics;
using BetaflightBlackbox;

namespace PIDOptimizer.Analysis.Metrics;

/// <summary>How the craft answered a commanded change in rotation rate.</summary>
/// <param name="DelaySeconds">Time before the response reaches 10% of its final value.</param>
/// <param name="RiseTimeSeconds">Time from 10% to 90% of the final value.</param>
/// <param name="OvershootPercent">How far past the target the response peaked, as a percentage.</param>
/// <param name="PeakTimeSeconds">When that peak occurred.</param>
/// <param name="SettlingTimeSeconds">
/// Time to settle near the final value and stay there, or null when it never settled within
/// the measured window.
/// </param>
/// <param name="SteadyStateGain">Final value relative to the commanded value; 1.0 is perfect.</param>
/// <param name="ResidualRipple">
/// Amplitude of the remaining wobble in the tail, relative to the final value. This is the
/// measurement's own noise floor, and settling is only claimed outside it.
/// </param>
/// <param name="SampleCount">Number of averaged windows; low counts mean low confidence.</param>
public sealed record StepResponseMetrics(
    double DelaySeconds,
    double RiseTimeSeconds,
    double OvershootPercent,
    double PeakTimeSeconds,
    double? SettlingTimeSeconds,
    double SteadyStateGain,
    double ResidualRipple,
    int SampleCount);

/// <summary>An averaged step response curve and the metrics read from it.</summary>
/// <param name="Label">Which input band this curve covers.</param>
/// <param name="TimeSeconds">Time axis, starting at the step.</param>
/// <param name="Response">Response amplitude, normalised so 1.0 means "followed exactly".</param>
/// <param name="Metrics">Metrics extracted from the curve.</param>
public sealed record StepResponseCurve(
    string Label,
    double[] TimeSeconds,
    double[] Response,
    StepResponseMetrics Metrics);

/// <summary>Step response for one axis, split by how hard the stick was moved.</summary>
/// <param name="Axis">0 roll, 1 pitch, 2 yaw.</param>
/// <param name="AxisName">Human-readable axis name.</param>
/// <param name="Combined">All usable windows averaged together, or null if there were none.</param>
/// <param name="SmallInput">Gentle stick movement only.</param>
/// <param name="LargeInput">Hard stick movement only.</param>
public sealed record AxisStepResponse(
    int Axis,
    string AxisName,
    StepResponseCurve? Combined,
    StepResponseCurve? SmallInput,
    StepResponseCurve? LargeInput)
{
    /// <summary>True when there was enough stick movement on this axis to measure anything.</summary>
    public bool HasData => Combined is not null;
}

/// <summary>
/// Measures how the craft responds to a commanded rate change, by deconvolving the gyro
/// signal with the setpoint that produced it.
/// </summary>
/// <remarks>
/// <para>
/// A step response is normally measured by commanding an actual step, which is not something
/// you can ask a pilot to fly accurately. Deconvolution recovers the same information from
/// ordinary flying: the setpoint is the input to an unknown system and the gyro is its output,
/// so dividing one spectrum by the other estimates the system itself, whatever the pilot
/// happened to do with the sticks.
/// </para>
/// <para>
/// Straight division is useless in practice because it explodes wherever the input has no
/// energy. Wiener deconvolution damps those bins in proportion to how little signal they
/// carry, which is what makes the estimate usable on real flight data. The method follows
/// Plasmatree's PID-Analyzer.
/// </para>
/// </remarks>
public static class StepResponseAnalyzer
{
    /// <summary>Length of each analysed segment. Long enough to contain a full response.</summary>
    private const double WindowSeconds = 2.0;

    /// <summary>How much of the response to keep; beyond this the craft has settled.</summary>
    private const double ResponseSeconds = 0.5;

    /// <summary>Deconvolution is trusted up to here; above it the pilot puts in no real energy.</summary>
    private const double CutoffHz = 25.0;

    /// <summary>Windows quieter than this contain no usable excitation.</summary>
    private const double MinExcitationDegPerSec = 40.0;

    /// <summary>Boundary between "gentle" and "hard" stick movement.</summary>
    private const double LargeInputDegPerSec = 200.0;

    /// <summary>
    /// A split-out input band needs at least this many windows to be worth reporting. Below it
    /// the average is dominated by whatever the pilot happened to do in a handful of moments,
    /// and it plots as violent ringing that looks like a real problem but is only noise.
    /// </summary>
    private const int MinBinWindows = 8;

    /// <summary>Responses settling outside this band are physically implausible; discard them.</summary>
    private const double MinPlausibleGain = 0.3;

    private const double MaxPlausibleGain = 2.5;

    private static readonly string[] AxisNames = ["Roll", "Pitch", "Yaw"];

    /// <summary>Analyses all three axes of a log.</summary>
    public static IReadOnlyList<AxisStepResponse> Analyze(FlightLog log)
    {
        var results = new List<AxisStepResponse>(3);
        for (int axis = 0; axis < 3; axis++)
        {
            results.Add(AnalyzeAxis(log, axis));
        }

        return results;
    }

    /// <summary>Analyses one axis of a decoded log.</summary>
    public static AxisStepResponse AnalyzeAxis(FlightLog log, int axis)
    {
        string name = AxisNames[axis];

        if (!log.TryGetField($"setpoint[{axis}]", out double[]? setpoint)
            || !log.TryGetField($"gyroADC[{axis}]", out double[]? gyro)
            || log.SampleRateHz <= 0)
        {
            return new AxisStepResponse(axis, name, null, null, null);
        }

        return Analyze(setpoint, gyro, log.SampleRateHz, axis, name);
    }

    /// <summary>
    /// Analyses a commanded/measured rate pair directly. Exposed separately from the log so the
    /// method can be run against a system whose true response is known.
    /// </summary>
    /// <param name="setpoint">Commanded rate in deg/s.</param>
    /// <param name="gyro">Measured rate in deg/s.</param>
    /// <param name="sampleRateHz">Sample rate of both signals.</param>
    /// <param name="axis">Axis index, carried through to the result.</param>
    /// <param name="axisName">Axis name, carried through to the result.</param>
    public static AxisStepResponse Analyze(double[] setpoint, double[] gyro, double sampleRateHz,
                                           int axis = 0, string axisName = "axis")
    {
        string name = axisName;
        if (sampleRateHz <= 0 || setpoint.Length != gyro.Length)
        {
            return new AxisStepResponse(axis, name, null, null, null);
        }

        double sampleRate = sampleRateHz;
        double dt = 1.0 / sampleRate;
        int windowLength = (int)(WindowSeconds * sampleRate);
        int responseLength = (int)(ResponseSeconds * sampleRate);

        if (windowLength < 64 || setpoint.Length < windowLength)
        {
            return new AxisStepResponse(axis, name, null, null, null);
        }

        int fftLength = Dsp.NextPowerOfTwo(windowLength);
        double[] window = Dsp.TukeyWindow(windowLength);
        double[] frequencies = Dsp.FftFrequencies(fftLength, sampleRate);
        double[] weighting = Dsp.WienerNoiseWeighting(frequencies, CutoffHz);

        var responses = new List<double[]>();
        var peakInputs = new List<double>();

        int stride = Math.Max(1, windowLength / 2);
        var input = new double[windowLength];
        var output = new double[windowLength];

        for (int start = 0; start + windowLength <= setpoint.Length; start += stride)
        {
            double peak = 0;
            for (int i = 0; i < windowLength; i++)
            {
                peak = Math.Max(peak, Math.Abs(setpoint[start + i]));
            }

            if (peak < MinExcitationDegPerSec)
            {
                continue;
            }

            for (int i = 0; i < windowLength; i++)
            {
                input[i] = setpoint[start + i] * window[i];
                output[i] = gyro[start + i] * window[i];
            }

            double[] response = Deconvolve(input, output, fftLength, weighting, responseLength);
            if (IsPlausible(response))
            {
                responses.Add(response);
                peakInputs.Add(peak);
            }
        }

        if (responses.Count == 0)
        {
            return new AxisStepResponse(axis, name, null, null, null);
        }

        var time = new double[responseLength];
        for (int i = 0; i < responseLength; i++)
        {
            time[i] = i * dt;
        }

        StepResponseCurve? combined = Average("all inputs", time, responses, _ => true, peakInputs);
        StepResponseCurve? small = Average("gentle", time, responses,
            i => peakInputs[i] < LargeInputDegPerSec, peakInputs);
        StepResponseCurve? large = Average("hard", time, responses,
            i => peakInputs[i] >= LargeInputDegPerSec, peakInputs);

        // Only keep the split when both halves are actually populated; otherwise it either
        // duplicates the combined curve or is too thin to mean anything.
        small = Usable(small, combined);
        large = Usable(large, combined);

        return new AxisStepResponse(axis, name, combined, small, large);
    }

    /// <summary>Drops a binned curve that is under-sampled or merely a copy of the combined one.</summary>
    private static StepResponseCurve? Usable(StepResponseCurve? bin, StepResponseCurve? combined)
    {
        if (bin is null || bin.Metrics.SampleCount < MinBinWindows)
        {
            return null;
        }

        return combined is not null && bin.Metrics.SampleCount == combined.Metrics.SampleCount ? null : bin;
    }

    /// <summary>
    /// Wiener deconvolution of one window: estimates the system response that turns
    /// <paramref name="input"/> into <paramref name="output"/>, then integrates the resulting
    /// impulse response into a step response.
    /// </summary>
    private static double[] Deconvolve(double[] input, double[] output, int fftLength,
                                       double[] weighting, int responseLength)
    {
        Complex[] h = Dsp.Forward(input, fftLength);
        Complex[] g = Dsp.Forward(output, fftLength);

        var deconvolved = new Complex[fftLength];
        for (int i = 0; i < fftLength; i++)
        {
            Complex conjugate = Complex.Conjugate(h[i]);
            double power = (h[i] * conjugate).Real;
            // Adding the inverse weighting is the regularisation: where the input carries
            // little energy this term dominates and the result is damped toward zero rather
            // than blowing up.
            double regularisation = weighting[i] > 1e-12 ? 1.0 / weighting[i] : 1e12;
            deconvolved[i] = g[i] * conjugate / (power + regularisation);
        }

        double[] impulse = Dsp.InverseReal(deconvolved);

        // The step response is the running integral of the impulse response.
        var step = new double[responseLength];
        double sum = 0;
        for (int i = 0; i < responseLength && i < impulse.Length; i++)
        {
            sum += impulse[i];
            step[i] = sum;
        }

        return step;
    }

    /// <summary>
    /// Rejects windows whose response settles somewhere impossible. These come from segments
    /// where the pilot's input did not actually drive the axis being measured — coupling from
    /// another axis, or noise — and averaging them in would corrupt the result.
    /// </summary>
    private static bool IsPlausible(double[] response)
    {
        if (response.Length < 8)
        {
            return false;
        }

        double tail = Dsp.Mean(response.AsSpan(response.Length * 3 / 4));
        return double.IsFinite(tail) && tail is > MinPlausibleGain and < MaxPlausibleGain;
    }

    private static StepResponseCurve? Average(string label, double[] time, List<double[]> responses,
                                              Func<int, bool> include, List<double> peakInputs)
    {
        var mean = new double[time.Length];
        int count = 0;

        for (int r = 0; r < responses.Count; r++)
        {
            if (!include(r))
            {
                continue;
            }

            double[] response = responses[r];
            for (int i = 0; i < mean.Length; i++)
            {
                mean[i] += response[i];
            }

            count++;
        }

        if (count == 0)
        {
            return null;
        }

        for (int i = 0; i < mean.Length; i++)
        {
            mean[i] /= count;
        }

        return new StepResponseCurve(label, time, mean, ExtractMetrics(time, mean, count));
    }

    /// <summary>
    /// Reads the standard control-response figures off an averaged curve. Everything is
    /// measured relative to where the response actually settles, not to 1.0, so a craft that
    /// under- or over-shoots its commanded rate still yields meaningful rise and settling
    /// times.
    /// </summary>
    private static StepResponseMetrics ExtractMetrics(double[] time, double[] response, int sampleCount)
    {
        ReadOnlySpan<double> tail = response.AsSpan(response.Length * 3 / 4);
        double steadyState = Dsp.Mean(tail);
        if (Math.Abs(steadyState) < 1e-9)
        {
            return new StepResponseMetrics(0, 0, 0, 0, null, steadyState, 0, sampleCount);
        }

        // The tail of an averaged response always carries some residual wobble from the windows
        // that went into it. That is measurement noise, not the craft oscillating, so it sets
        // the floor below which "settled" cannot honestly be claimed.
        double rippleSum = 0;
        foreach (double v in tail)
        {
            double d = v - steadyState;
            rippleSum += d * d;
        }

        double ripple = Math.Sqrt(rippleSum / tail.Length);
        double relativeRipple = ripple / Math.Abs(steadyState);

        double tenPercent = 0.1 * steadyState;
        double ninetyPercent = 0.9 * steadyState;

        double delay = 0;
        double riseEnd = 0;
        bool foundStart = false;
        bool foundEnd = false;

        for (int i = 0; i < response.Length; i++)
        {
            if (!foundStart && response[i] >= tenPercent)
            {
                delay = time[i];
                foundStart = true;
            }

            if (foundStart && !foundEnd && response[i] >= ninetyPercent)
            {
                riseEnd = time[i];
                foundEnd = true;
                break;
            }
        }

        double riseTime = foundEnd ? riseEnd - delay : time[^1] - delay;

        int peakIndex = 0;
        for (int i = 1; i < response.Length; i++)
        {
            if (response[i] > response[peakIndex])
            {
                peakIndex = i;
            }
        }

        double overshoot = Math.Max(0, (response[peakIndex] - steadyState) / steadyState * 100.0);

        // Settling is the last moment the response left the tolerance band. The band is the
        // usual 5%, widened where the measurement is noisier than that — otherwise this just
        // reports the end of the window every time and tells you nothing.
        double tolerance = Math.Max(0.05 * Math.Abs(steadyState), 2 * ripple);
        double? settling = null;
        for (int i = response.Length - 1; i >= 0; i--)
        {
            if (Math.Abs(response[i] - steadyState) > tolerance)
            {
                // Settling past the edge of the window means it never settled that we can see.
                settling = i + 1 < time.Length ? time[i + 1] : null;
                break;
            }
        }

        return new StepResponseMetrics(
            delay, riseTime, overshoot, time[peakIndex], settling, steadyState, relativeRipple, sampleCount);
    }
}
