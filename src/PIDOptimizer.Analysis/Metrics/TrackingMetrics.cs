// PIDOptimizer.Analysis — GPL-3.0-or-later. See LICENSE.

using BetaflightBlackbox;

namespace PIDOptimizer.Analysis.Metrics;

/// <summary>How closely one axis followed what it was told to do.</summary>
/// <param name="Axis">0 roll, 1 pitch, 2 yaw.</param>
/// <param name="AxisName">Human-readable axis name.</param>
/// <param name="ErrorRms">RMS of (gyro − setpoint) while the axis was being commanded, in deg/s.</param>
/// <param name="ErrorRmsRelative">That error as a fraction of typical commanded rate.</param>
/// <param name="PropWashErrorRms">Tracking error during throttle reductions, in deg/s.</param>
/// <param name="ActiveSamples">How many samples had meaningful stick input.</param>
public sealed record AxisTracking(
    int Axis,
    string AxisName,
    double ErrorRms,
    double ErrorRmsRelative,
    double PropWashErrorRms,
    int ActiveSamples)
{
    /// <summary>True when enough of the flight commanded this axis to trust the numbers.</summary>
    public bool HasData => ActiveSamples > 500;

    /// <summary>
    /// True when the axis tracks noticeably worse during throttle chops than in general
    /// flight — the signature of prop wash rather than of a poor tune overall.
    /// </summary>
    public bool ShowsPropWash => PropWashErrorRms > ErrorRms * 1.5 && PropWashErrorRms > 15;
}

/// <summary>Measures how well the craft followed the pilot, including under prop wash.</summary>
public static class TrackingAnalyzer
{
    /// <summary>Below this commanded rate the axis is not really being asked for anything.</summary>
    private const double ActiveThresholdDegPerSec = 30;

    /// <summary>A throttle fall this large marks the start of a descent.</summary>
    private const double ThrottleDropFraction = 0.12;

    /// <summary>How long a throttle chop keeps disturbing the craft.</summary>
    private const double PropWashWindowSeconds = 0.6;

    private static readonly string[] AxisNames = ["Roll", "Pitch", "Yaw"];

    /// <summary>Analyses tracking on all three axes.</summary>
    public static IReadOnlyList<AxisTracking> Analyze(FlightLog log)
    {
        bool[] propWash = FindPropWashSamples(log);

        var results = new List<AxisTracking>(3);
        for (int axis = 0; axis < 3; axis++)
        {
            results.Add(AnalyzeAxis(log, axis, propWash));
        }

        return results;
    }

    private static AxisTracking AnalyzeAxis(FlightLog log, int axis, bool[] propWash)
    {
        string name = AxisNames[axis];

        if (!log.TryGetField($"setpoint[{axis}]", out double[]? setpoint)
            || !log.TryGetField($"gyroADC[{axis}]", out double[]? gyro))
        {
            return new AxisTracking(axis, name, 0, 0, 0, 0);
        }

        double errorSum = 0;
        double setpointSum = 0;
        int active = 0;

        double propWashSum = 0;
        int propWashCount = 0;

        for (int i = 0; i < log.FrameCount; i++)
        {
            double error = gyro[i] - setpoint[i];

            if (Math.Abs(setpoint[i]) >= ActiveThresholdDegPerSec)
            {
                errorSum += error * error;
                setpointSum += setpoint[i] * setpoint[i];
                active++;
            }

            if (propWash[i])
            {
                propWashSum += error * error;
                propWashCount++;
            }
        }

        double errorRms = active > 0 ? Math.Sqrt(errorSum / active) : 0;
        double setpointRms = active > 0 ? Math.Sqrt(setpointSum / active) : 0;
        double relative = setpointRms > 1e-9 ? errorRms / setpointRms : 0;
        double propWashRms = propWashCount > 0 ? Math.Sqrt(propWashSum / propWashCount) : 0;

        return new AxisTracking(axis, name, errorRms, relative, propWashRms, active);
    }

    /// <summary>
    /// Marks the samples shortly after a sharp throttle reduction. Descending into your own
    /// turbulent air is where tracking usually falls apart, and it responds to different tuning
    /// changes than ordinary tracking error does — so it is measured separately.
    /// </summary>
    private static bool[] FindPropWashSamples(FlightLog log)
    {
        var marked = new bool[log.FrameCount];

        if (!log.TryGetField("rcCommand[3]", out double[]? throttle) || log.FrameCount == 0)
        {
            return marked;
        }

        double min = throttle.Min();
        double max = throttle.Max();
        double range = Math.Max(1, max - min);
        double dropThreshold = range * ThrottleDropFraction;

        int lookBack = Math.Max(1, (int)(0.25 * log.SampleRateHz));
        int windowSamples = Math.Max(1, (int)(PropWashWindowSeconds * log.SampleRateHz));

        for (int i = lookBack; i < log.FrameCount; i++)
        {
            if (throttle[i - lookBack] - throttle[i] < dropThreshold)
            {
                continue;
            }

            int end = Math.Min(log.FrameCount, i + windowSamples);
            for (int j = i; j < end; j++)
            {
                marked[j] = true;
            }
        }

        return marked;
    }
}
