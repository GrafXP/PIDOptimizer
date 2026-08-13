// PIDOptimizer — GPL-3.0-or-later. See LICENSE.

using System.Globalization;
using BetaflightBlackbox;

namespace PIDOptimizer.App.ViewModels;

/// <summary>A single label/value line in the metadata panel.</summary>
/// <param name="Label">What the value is.</param>
/// <param name="Value">The value, already formatted for display.</param>
public sealed record MetadataRow(string Label, string Value);

/// <summary>A titled block of related metadata rows.</summary>
/// <param name="Title">Section heading.</param>
/// <param name="Rows">Rows within the section.</param>
public sealed record MetadataSection(string Title, IReadOnlyList<MetadataRow> Rows);

/// <summary>
/// Turns a session's headers into the panel contents.
/// </summary>
/// <remarks>
/// These are the settings a tuning change would actually alter, so they are grouped the way
/// they appear in a configurator rather than in header order.
/// </remarks>
public static class MetadataBuilder
{
    /// <summary>Builds the metadata sections for a decoded log.</summary>
    public static IReadOnlyList<MetadataSection> Build(FlightLog log)
    {
        BlackboxHeaders h = log.Headers;
        var sections = new List<MetadataSection>();

        sections.Add(new MetadataSection("Craft",
        [
            new MetadataRow("Name", Fallback(h.CraftName, "(unnamed)")),
            new MetadataRow("Board", Fallback(h.BoardInformation, "unknown")),
            new MetadataRow("Firmware", h.FirmwareRevision),
        ]));

        sections.Add(new MetadataSection("Recording",
        [
            new MetadataRow("Duration", $"{log.DurationSeconds:F1} s"),
            new MetadataRow("Frames", log.FrameCount.ToString("N0", CultureInfo.CurrentCulture)),
            new MetadataRow("Log rate", $"{log.SampleRateHz:F0} Hz"),
            new MetadataRow("Gyro loop", h.LoopTimeMicroseconds > 0
                ? $"{1_000_000.0 / h.LoopTimeMicroseconds / 1000:F1} kHz"
                : "unknown"),
            new MetadataRow("PID loop", h.LoopTimeMicroseconds > 0 && h.PidProcessDenom > 0
                ? $"{1_000_000.0 / h.LoopTimeMicroseconds / h.PidProcessDenom / 1000:F1} kHz"
                : "unknown"),
            new MetadataRow("Status", log.Diagnostics.Summary),
        ]));

        sections.Add(new MetadataSection("PID",
        [
            new MetadataRow("Roll", FormatPid(h.RollPid)),
            new MetadataRow("Pitch", FormatPid(h.PitchPid)),
            new MetadataRow("Yaw", FormatPid(h.YawPid)),
            new MetadataRow("Feedforward", FormatTriple(h, "feedforward_weight", "ff_weight")),
            // Logged as d_max_gain/d_max_advance, not d_max; the per-axis values are derived.
            new MetadataRow("D max", FormatDMax(h)),
            new MetadataRow("TPA rate", FormatValue(h, "tpa_rate")),
            new MetadataRow("TPA breakpoint", FormatValue(h, "tpa_breakpoint")),
        ]));

        sections.Add(new MetadataSection("Rates",
        [
            new MetadataRow("Rate type", RateTypeName(h.GetInt32("rates_type", -1))),
            new MetadataRow("RC rate", FormatTriple(h, "rc_rates")),
            new MetadataRow("Super rate", FormatTriple(h, "rates")),
            new MetadataRow("Expo", FormatTriple(h, "rc_expo")),
        ]));

        sections.Add(new MetadataSection("Filters",
        [
            new MetadataRow("Gyro LPF1", FormatHz(h, "gyro_lowpass_hz")),
            new MetadataRow("Gyro LPF2", FormatHz(h, "gyro_lowpass2_hz")),
            new MetadataRow("D-term LPF1", FormatHz(h, "dterm_lpf1_static_hz")),
            new MetadataRow("D-term LPF2", FormatHz(h, "dterm_lpf2_static_hz")),
            new MetadataRow("Dynamic notch", FormatDynamicNotch(h)),
            new MetadataRow("RPM filter", FormatRpmFilter(h)),
        ]));

        sections.Add(new MetadataSection("Power",
        [
            new MetadataRow("Cells", h.CellCount > 0 ? $"{h.CellCount}S" : "unknown"),
            new MetadataRow("Reference", h.VBatReference > 0
                ? $"{h.VBatReference / 100.0:F2} V"
                : "unknown"),
            new MetadataRow("Motor poles", h.MotorPoles.ToString(CultureInfo.CurrentCulture)),
            new MetadataRow("Motor range", $"{h.MotorOutputRange.Min}–{h.MotorOutputRange.Max}"),
            new MetadataRow("Bidir DShot", h.GetInt32("dshot_bidir", 0) != 0 ? "on" : "off"),
        ]));

        return sections;
    }

    private static string Fallback(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static string FormatPid(long[] pid) =>
        pid.Length >= 3 ? $"{pid[0]} / {pid[1]} / {pid[2]}" : "—";

    private static string FormatTriple(BlackboxHeaders h, params string[] keys)
    {
        foreach (string key in keys)
        {
            long[] values = h.GetInt32Array(key);
            if (values.Length > 0)
            {
                return string.Join(" / ", values);
            }
        }

        return "—";
    }

    /// <summary>D max is logged as a gain and an advance, not as per-axis values.</summary>
    private static string FormatDMax(BlackboxHeaders h)
    {
        if (!h.Contains("d_max_gain"))
        {
            return "—";
        }

        long gain = h.GetInt64("d_max_gain");
        if (gain == 0)
        {
            return "off";
        }

        long advance = h.GetInt64("d_max_advance");
        return $"gain {gain}, advance {advance}";
    }

    private static string FormatValue(BlackboxHeaders h, string key) =>
        h.Contains(key) ? string.Join(" / ", h.GetInt32Array(key)) : "—";

    private static string FormatHz(BlackboxHeaders h, string key)
    {
        if (!h.Contains(key))
        {
            return "—";
        }

        long value = h.GetInt64(key);
        return value == 0 ? "off" : $"{value} Hz";
    }

    private static string FormatDynamicNotch(BlackboxHeaders h)
    {
        if (!h.Contains("dyn_notch_count"))
        {
            return "—";
        }

        long count = h.GetInt64("dyn_notch_count");
        if (count == 0)
        {
            return "off";
        }

        long min = h.GetInt64("dyn_notch_min_hz");
        long max = h.GetInt64("dyn_notch_max_hz");
        long q = h.GetInt64("dyn_notch_q");
        return $"{count}× {min}–{max} Hz, Q {q / 100.0:F1}";
    }

    private static string FormatRpmFilter(BlackboxHeaders h)
    {
        if (!h.Contains("rpm_filter_harmonics"))
        {
            return "—";
        }

        long harmonics = h.GetInt64("rpm_filter_harmonics");
        return harmonics == 0 ? "off" : $"{harmonics} harmonics";
    }

    private static string RateTypeName(int type) => type switch
    {
        0 => "Betaflight",
        1 => "Raceflight",
        2 => "KISS",
        3 => "Actual",
        4 => "QuickRates",
        _ => "—",
    };
}
