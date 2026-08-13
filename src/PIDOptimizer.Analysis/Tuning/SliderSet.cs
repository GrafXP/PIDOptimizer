// PIDOptimizer.Analysis — GPL-3.0-or-later. See LICENSE.

using BetaflightBlackbox;

namespace PIDOptimizer.Analysis.Tuning;

/// <summary>Which axes Betaflight's simplified tuning is driving.</summary>
public enum SimplifiedPidsMode
{
    /// <summary>Sliders are off; the raw PID values are whatever was set by hand.</summary>
    Off = 0,

    /// <summary>Sliders drive roll and pitch only.</summary>
    RollPitch = 1,

    /// <summary>Sliders drive roll, pitch and yaw.</summary>
    RollPitchYaw = 2,
}

/// <summary>
/// Betaflight's simplified tuning sliders — the coordinated, bounded way to change a tune.
/// </summary>
/// <remarks>
/// <para>
/// Each slider is a percentage, 100 meaning stock. The firmware recomputes the raw per-axis
/// PID values from these, which is why recommendations are made here rather than in raw PID
/// numbers: a slider change stays balanced across axes, cannot leave the craft in a state the
/// firmware considers invalid, and is undone by nothing.
/// </para>
/// <para>
/// Bounds come from <c>config/simplified_tuning.h</c>: 0–200 for PID sliders, 10–200 for
/// filter sliders.
/// </para>
/// </remarks>
public sealed record SliderSet(
    SimplifiedPidsMode PidsMode,
    int MasterMultiplier,
    int PiGain,
    int IGain,
    int DGain,
    int DMaxGain,
    int FeedforwardGain,
    int PitchPiGain,
    int PitchDGain,
    int GyroFilter,
    int GyroFilterMultiplier,
    int DtermFilter,
    int DtermFilterMultiplier)
{
    /// <summary>Lowest a PID slider may go.</summary>
    public const int PidMin = 0;

    /// <summary>Lowest a filter slider may go.</summary>
    public const int FilterMin = 10;

    /// <summary>Highest any slider may go.</summary>
    public const int Max = 200;

    /// <summary>Stock value for every slider.</summary>
    public const int Default = 100;

    /// <summary>True when the firmware is actually driving PIDs from these sliders.</summary>
    public bool IsActive => PidsMode != SimplifiedPidsMode.Off;

    /// <summary>Reads the slider values recorded in a log's header.</summary>
    public static SliderSet FromHeaders(BlackboxHeaders headers) => new(
        (SimplifiedPidsMode)headers.GetInt32("simplified_pids_mode", 0),
        headers.GetInt32("simplified_master_multiplier", Default),
        headers.GetInt32("simplified_pi_gain", Default),
        headers.GetInt32("simplified_i_gain", Default),
        headers.GetInt32("simplified_d_gain", Default),
        headers.GetInt32("simplified_dmax_gain", Default),
        headers.GetInt32("simplified_feedforward_gain", Default),
        headers.GetInt32("simplified_pitch_pi_gain", Default),
        headers.GetInt32("simplified_pitch_d_gain", Default),
        headers.GetInt32("simplified_gyro_filter", 1),
        headers.GetInt32("simplified_gyro_filter_multiplier", Default),
        headers.GetInt32("simplified_dterm_filter", 1),
        headers.GetInt32("simplified_dterm_filter_multiplier", Default));

    /// <summary>True when the log recorded simplified tuning values at all.</summary>
    public static bool IsRecordedIn(BlackboxHeaders headers) => headers.Contains("simplified_pids_mode");

    /// <summary>
    /// Returns a copy with one slider changed, clamped to the firmware's own limits so a
    /// generated candidate can never be rejected or silently altered by the flight controller.
    /// </summary>
    public SliderSet With(SliderName slider, int value)
    {
        int clamped = Math.Clamp(value, MinimumFor(slider), Max);
        return slider switch
        {
            SliderName.MasterMultiplier => this with { MasterMultiplier = clamped },
            SliderName.PiGain => this with { PiGain = clamped },
            SliderName.IGain => this with { IGain = clamped },
            SliderName.DGain => this with { DGain = clamped },
            SliderName.DMaxGain => this with { DMaxGain = clamped },
            SliderName.FeedforwardGain => this with { FeedforwardGain = clamped },
            SliderName.PitchPiGain => this with { PitchPiGain = clamped },
            SliderName.PitchDGain => this with { PitchDGain = clamped },
            SliderName.GyroFilterMultiplier => this with { GyroFilterMultiplier = clamped },
            SliderName.DtermFilterMultiplier => this with { DtermFilterMultiplier = clamped },
            _ => this,
        };
    }

    /// <summary>Current value of a slider.</summary>
    public int Get(SliderName slider) => slider switch
    {
        SliderName.MasterMultiplier => MasterMultiplier,
        SliderName.PiGain => PiGain,
        SliderName.IGain => IGain,
        SliderName.DGain => DGain,
        SliderName.DMaxGain => DMaxGain,
        SliderName.FeedforwardGain => FeedforwardGain,
        SliderName.PitchPiGain => PitchPiGain,
        SliderName.PitchDGain => PitchDGain,
        SliderName.GyroFilterMultiplier => GyroFilterMultiplier,
        SliderName.DtermFilterMultiplier => DtermFilterMultiplier,
        _ => Default,
    };

    /// <summary>Lowest permitted value for a slider; filter sliders bottom out higher than PID ones.</summary>
    public static int MinimumFor(SliderName slider) => slider is
        SliderName.GyroFilterMultiplier or SliderName.DtermFilterMultiplier ? FilterMin : PidMin;

    /// <summary>The CLI setting name for a slider.</summary>
    public static string CliName(SliderName slider) => slider switch
    {
        SliderName.MasterMultiplier => "simplified_master_multiplier",
        SliderName.PiGain => "simplified_pi_gain",
        SliderName.IGain => "simplified_i_gain",
        SliderName.DGain => "simplified_d_gain",
        SliderName.DMaxGain => "simplified_dmax_gain",
        SliderName.FeedforwardGain => "simplified_feedforward_gain",
        SliderName.PitchPiGain => "simplified_pitch_pi_gain",
        SliderName.PitchDGain => "simplified_pitch_d_gain",
        SliderName.GyroFilterMultiplier => "simplified_gyro_filter_multiplier",
        SliderName.DtermFilterMultiplier => "simplified_dterm_filter_multiplier",
        _ => throw new ArgumentOutOfRangeException(nameof(slider)),
    };

    /// <summary>A short human-readable name for a slider.</summary>
    public static string DisplayName(SliderName slider) => slider switch
    {
        SliderName.MasterMultiplier => "Master multiplier",
        SliderName.PiGain => "P & I gain",
        SliderName.IGain => "I gain",
        SliderName.DGain => "D gain",
        SliderName.DMaxGain => "D max gain",
        SliderName.FeedforwardGain => "Feedforward gain",
        SliderName.PitchPiGain => "Pitch P & I ratio",
        SliderName.PitchDGain => "Pitch D ratio",
        SliderName.GyroFilterMultiplier => "Gyro filter",
        SliderName.DtermFilterMultiplier => "D-term filter",
        _ => slider.ToString(),
    };

    /// <summary>Every slider whose value differs from <paramref name="other"/>.</summary>
    public IReadOnlyList<(SliderName Slider, int From, int To)> DifferencesFrom(SliderSet other)
    {
        var changes = new List<(SliderName, int, int)>();
        foreach (SliderName slider in Enum.GetValues<SliderName>())
        {
            int mine = Get(slider);
            int theirs = other.Get(slider);
            if (mine != theirs)
            {
                changes.Add((slider, theirs, mine));
            }
        }

        return changes;
    }
}

/// <summary>The sliders this tool will adjust.</summary>
public enum SliderName
{
    /// <summary>Scales P, I and D together — the overall strength of the tune.</summary>
    MasterMultiplier,

    /// <summary>Balance of P and I against D.</summary>
    PiGain,

    /// <summary>Integral gain alone.</summary>
    IGain,

    /// <summary>Derivative gain alone.</summary>
    DGain,

    /// <summary>How far D is allowed to rise under fast movement.</summary>
    DMaxGain,

    /// <summary>Feedforward strength.</summary>
    FeedforwardGain,

    /// <summary>Pitch P and I relative to roll.</summary>
    PitchPiGain,

    /// <summary>Pitch D relative to roll.</summary>
    PitchDGain,

    /// <summary>Gyro filter cutoff scaling; lower means more filtering.</summary>
    GyroFilterMultiplier,

    /// <summary>D-term filter cutoff scaling; lower means more filtering.</summary>
    DtermFilterMultiplier,
}
