// PIDOptimizer.Analysis — GPL-3.0-or-later. See LICENSE.

using BetaflightBlackbox;

namespace PIDOptimizer.Analysis.Metrics;

/// <summary>What the motors were asked to do over the flight.</summary>
/// <param name="SaturationPercent">Share of the flight where at least one motor was at its limit.</param>
/// <param name="AverageOutput">Mean output across all motors, in raw units.</param>
/// <param name="OutputRms">RMS of the varying part of motor output; a proxy for motor heating.</param>
/// <param name="PerMotorAverage">Mean output of each motor.</param>
/// <param name="ImbalancePercent">Spread between the busiest and laziest motor.</param>
/// <param name="MaxOutput">The upper limit these motors could reach.</param>
public sealed record MotorMetrics(
    double SaturationPercent,
    double AverageOutput,
    double OutputRms,
    IReadOnlyList<double> PerMotorAverage,
    double ImbalancePercent,
    double MaxOutput)
{
    /// <summary>
    /// True when the controller ran out of authority often enough to matter. Past this point
    /// the PID loop cannot do what it is asking for, and raising gains cannot help.
    /// </summary>
    public bool IsAuthorityLimited => SaturationPercent > 5.0;

    /// <summary>
    /// True when one motor works markedly harder than the others, which points at a bent
    /// shaft, damaged prop or twisted frame rather than at the tune.
    /// </summary>
    public bool HasMechanicalImbalance => ImbalancePercent > 12.0;
}

/// <summary>Measures motor workload, saturation and balance.</summary>
public static class MotorAnalyzer
{
    /// <summary>Within this fraction of the top of the range counts as saturated.</summary>
    private const double SaturationMargin = 0.01;

    /// <summary>Computes motor metrics, or null when the log has no motor data.</summary>
    public static MotorMetrics? Analyze(FlightLog log)
    {
        var motors = new List<double[]>();
        for (int i = 0; i < 4; i++)
        {
            if (log.TryGetField($"motor[{i}]", out double[]? values))
            {
                motors.Add(values);
            }
        }

        if (motors.Count == 0 || log.FrameCount == 0)
        {
            return null;
        }

        (long min, long max) = log.Headers.MotorOutputRange;
        double range = Math.Max(1, max - min);
        double saturationThreshold = max - (range * SaturationMargin);

        int saturatedSamples = 0;
        double total = 0;
        var perMotorTotal = new double[motors.Count];

        for (int i = 0; i < log.FrameCount; i++)
        {
            bool saturated = false;
            for (int m = 0; m < motors.Count; m++)
            {
                double value = motors[m][i];
                perMotorTotal[m] += value;
                total += value;
                if (value >= saturationThreshold)
                {
                    saturated = true;
                }
            }

            if (saturated)
            {
                saturatedSamples++;
            }
        }

        var perMotorAverage = new double[motors.Count];
        for (int m = 0; m < motors.Count; m++)
        {
            perMotorAverage[m] = perMotorTotal[m] / log.FrameCount;
        }

        double average = total / (log.FrameCount * motors.Count);

        // RMS of the varying part only: the steady component is just hovering, whereas the
        // variation is the controller working, which is what heats motors.
        double varianceSum = 0;
        int varianceCount = 0;
        for (int m = 0; m < motors.Count; m++)
        {
            for (int i = 0; i < log.FrameCount; i++)
            {
                double delta = motors[m][i] - perMotorAverage[m];
                varianceSum += delta * delta;
                varianceCount++;
            }
        }

        double outputRms = varianceCount > 0 ? Math.Sqrt(varianceSum / varianceCount) : 0;

        double imbalance = 0;
        if (average > 1e-9 && perMotorAverage.Length > 1)
        {
            imbalance = (perMotorAverage.Max() - perMotorAverage.Min()) / average * 100.0;
        }

        return new MotorMetrics(
            saturatedSamples / (double)log.FrameCount * 100.0,
            average,
            outputRms,
            perMotorAverage,
            imbalance,
            max);
    }
}
