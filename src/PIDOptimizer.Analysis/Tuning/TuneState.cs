// PIDOptimizer.Analysis — GPL-3.0-or-later. See LICENSE.

using BetaflightBlackbox;

namespace PIDOptimizer.Analysis.Tuning;

/// <summary>
/// Betaflight's in-flight adjustment functions, as numbered in <c>adjustmentFunction_e</c>.
/// </summary>
/// <remarks>
/// Only the entries this tool interprets are named; the numbering must stay aligned with the
/// firmware enum. Note there is deliberately no PID-profile entry — Betaflight has no such
/// adjustment, which is why profiles cannot be switched from a transmitter switch.
/// </remarks>
public enum AdjustmentFunction
{
    /// <summary>No adjustment.</summary>
    None = 0,

    /// <summary>Roll and pitch P together.</summary>
    PitchRollP = 6,

    /// <summary>Roll and pitch I together.</summary>
    PitchRollI = 7,

    /// <summary>Roll and pitch D together.</summary>
    PitchRollD = 8,

    /// <summary>Yaw P.</summary>
    YawP = 9,

    /// <summary>Yaw I.</summary>
    YawI = 10,

    /// <summary>Yaw D.</summary>
    YawD = 11,

    /// <summary>Rate profile selection.</summary>
    RateProfile = 12,

    /// <summary>Pitch P.</summary>
    PitchP = 15,

    /// <summary>Pitch I.</summary>
    PitchI = 16,

    /// <summary>Pitch D.</summary>
    PitchD = 17,

    /// <summary>Roll P.</summary>
    RollP = 18,

    /// <summary>Roll I.</summary>
    RollI = 19,

    /// <summary>Roll D.</summary>
    RollD = 20,

    /// <summary>Pitch feedforward.</summary>
    PitchF = 26,

    /// <summary>Roll feedforward.</summary>
    RollF = 27,

    /// <summary>Yaw feedforward.</summary>
    YawF = 28,

    /// <summary>The simplified-tuning master multiplier, driven from a pot or slider.</summary>
    SimplifiedMasterMultiplier = 32,
}

/// <summary>A tuning value changed mid-flight from a transmitter channel.</summary>
/// <param name="TimeSeconds">When it changed, relative to the start of the session.</param>
/// <param name="Function">Which value changed.</param>
/// <param name="Value">Its new absolute value.</param>
public sealed record TuningChange(double TimeSeconds, AdjustmentFunction Function, double Value);

/// <summary>
/// The craft's tuning configuration for one recorded session.
/// </summary>
/// <remarks>
/// The header describes the state at the moment logging began. If anything was adjusted from a
/// switch during the flight, the header is stale from that point on — so the changes are
/// reconstructed from the log's adjustment events and exposed as a timeline rather than folded
/// silently into the headline values.
/// </remarks>
public sealed record TuneState(
    SliderSet Sliders,
    bool SlidersRecorded,
    IReadOnlyList<long> RollPid,
    IReadOnlyList<long> PitchPid,
    IReadOnlyList<long> YawPid,
    IReadOnlyList<long> Feedforward,
    int DMaxGain,
    int DtermLpf1Hz,
    int DtermLpf2Hz,
    int GyroLpf1Hz,
    int RpmFilterHarmonics,
    IReadOnlyList<TuningChange> Changes)
{
    /// <summary>True when recommendations should be expressed as slider changes.</summary>
    public bool UseSliders => SlidersRecorded && Sliders.IsActive;

    /// <summary>
    /// True when the tune changed during the flight, which means metrics computed over the
    /// whole session mix two different configurations and should not be trusted as one result.
    /// </summary>
    public bool ChangedDuringFlight => Changes.Count > 0;

    /// <summary>Reads the tuning configuration recorded in a decoded log.</summary>
    public static TuneState FromLog(FlightLog log)
    {
        BlackboxHeaders h = log.Headers;

        return new TuneState(
            SliderSet.FromHeaders(h),
            SliderSet.IsRecordedIn(h),
            h.RollPid,
            h.PitchPid,
            h.YawPid,
            h.GetInt32Array("ff_weight"),
            h.GetInt32("d_max_gain", 0),
            h.GetInt32("dterm_lpf1_static_hz", 0),
            h.GetInt32("dterm_lpf2_static_hz", 0),
            h.GetInt32("gyro_lowpass_hz", 0),
            h.GetInt32("rpm_filter_harmonics", 0),
            ExtractChanges(log));
    }

    /// <summary>
    /// Pulls mid-flight tuning changes out of the log's adjustment events. Betaflight records
    /// the new absolute value with each change, so the timeline is exact rather than inferred.
    /// </summary>
    private static IReadOnlyList<TuningChange> ExtractChanges(FlightLog log)
    {
        var changes = new List<TuningChange>();

        foreach (LogEvent logEvent in log.Diagnostics.Events)
        {
            if (logEvent.Type != LogEventType.InflightAdjustment
                || !logEvent.Data.TryGetValue("function", out object? rawFunction)
                || !logEvent.Data.TryGetValue("value", out object? rawValue))
            {
                continue;
            }

            var function = (AdjustmentFunction)Convert.ToInt32(rawFunction);
            double value = Convert.ToDouble(rawValue);
            double time = logEvent.FrameIndex >= 0 && logEvent.FrameIndex < log.TimeSeconds.Length
                ? log.TimeSeconds[logEvent.FrameIndex]
                : 0;

            changes.Add(new TuningChange(time, function, value));
        }

        return changes;
    }
}
