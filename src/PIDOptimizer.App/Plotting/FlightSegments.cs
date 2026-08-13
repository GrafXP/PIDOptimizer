// PIDOptimizer — GPL-3.0-or-later. See LICENSE.

using BetaflightBlackbox;

namespace PIDOptimizer.App.Plotting;

/// <summary>A span of the recording, in seconds from the start of the session.</summary>
/// <param name="Start">Start time.</param>
/// <param name="End">End time.</param>
public readonly record struct TimeSpanRange(double Start, double End)
{
    /// <summary>Length of the span in seconds.</summary>
    public double Duration => End - Start;
}

/// <summary>
/// Finds the parts of a recording where the craft was actually flying.
/// </summary>
/// <remarks>
/// Logging often starts before arming and continues after landing, and a single file can hold
/// several arms. Marking the armed spans makes the flying parts of a long recording findable
/// without hunting through it.
/// </remarks>
public static class FlightSegments
{
    /// <summary>Bit 0 of <c>flightModeFlags</c> is the arm flag.</summary>
    private const int ArmedBit = 0;

    /// <summary>
    /// Returns the spans during which the craft was armed. Spans shorter than a quarter of a
    /// second are dropped, since those are flag glitches rather than flights.
    /// </summary>
    public static IReadOnlyList<TimeSpanRange> ArmedRanges(FlightLog log)
    {
        if (!log.TryGetField("flightModeFlags", out double[]? flags))
        {
            return [];
        }

        var ranges = new List<TimeSpanRange>();
        double[] time = log.TimeSeconds;
        int start = -1;

        for (int i = 0; i < flags.Length; i++)
        {
            bool armed = !double.IsNaN(flags[i]) && (((long)flags[i] >> ArmedBit) & 1) != 0;

            if (armed && start < 0)
            {
                start = i;
            }
            else if (!armed && start >= 0)
            {
                AddRange(ranges, time, start, i - 1);
                start = -1;
            }
        }

        if (start >= 0)
        {
            AddRange(ranges, time, start, flags.Length - 1);
        }

        return ranges;
    }

    private static void AddRange(List<TimeSpanRange> ranges, double[] time, int startIndex, int endIndex)
    {
        if (startIndex >= time.Length || endIndex < startIndex)
        {
            return;
        }

        var range = new TimeSpanRange(time[startIndex], time[endIndex]);
        if (range.Duration >= 0.25)
        {
            ranges.Add(range);
        }
    }
}
