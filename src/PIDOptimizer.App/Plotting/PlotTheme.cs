// PIDOptimizer — GPL-3.0-or-later. See LICENSE.

using ScottPlot;

namespace PIDOptimizer.App.Plotting;

/// <summary>
/// Colours for plots and chrome.
/// </summary>
/// <remarks>
/// Traces that are read against each other — setpoint versus gyro, filtered versus
/// unfiltered — are given strongly separated hues rather than neighbouring ones, since
/// telling them apart at a glance is the whole point of overlaying them.
/// </remarks>
public static class PlotTheme
{
    /// <summary>Plot area background.</summary>
    public static readonly Color Background = Color.FromHex("#1B1E24");

    /// <summary>Window and panel background.</summary>
    public static readonly Color Surface = Color.FromHex("#15171C");

    /// <summary>Axis lines, ticks and frame.</summary>
    public static readonly Color Axis = Color.FromHex("#5A6270");

    /// <summary>Primary label text.</summary>
    public static readonly Color Text = Color.FromHex("#C8CEDA");

    /// <summary>Gridlines.</summary>
    public static readonly Color Grid = Color.FromHex("#272B33");

    /// <summary>What the pilot asked for.</summary>
    public static readonly Color Setpoint = Color.FromHex("#FFB000");

    /// <summary>What the craft actually did.</summary>
    public static readonly Color Gyro = Color.FromHex("#3FC1C9");

    /// <summary>Raw gyro before filtering; drawn faint so the filtered trace stays readable on top.</summary>
    public static readonly Color GyroUnfiltered = Color.FromHex("#4A5568");

    /// <summary>Proportional term.</summary>
    public static readonly Color TermP = Color.FromHex("#FF6B6B");

    /// <summary>Integral term.</summary>
    public static readonly Color TermI = Color.FromHex("#51CF66");

    /// <summary>Derivative term.</summary>
    public static readonly Color TermD = Color.FromHex("#5C9DFF");

    /// <summary>Feedforward term.</summary>
    public static readonly Color TermF = Color.FromHex("#CC8FFF");

    /// <summary>Battery voltage.</summary>
    public static readonly Color Voltage = Color.FromHex("#FFD43B");

    /// <summary>Current draw.</summary>
    public static readonly Color Current = Color.FromHex("#FF922B");

    /// <summary>Throttle trace on the overview strip.</summary>
    public static readonly Color Throttle = Color.FromHex("#94A3B8");

    /// <summary>Shading behind armed sections of the flight.</summary>
    public static readonly Color ArmedSpan = Color.FromHex("#3FC1C9").WithAlpha(0.07);

    /// <summary>Marker for the motor saturation limit.</summary>
    public static readonly Color SaturationLine = Color.FromHex("#FF6B6B").WithAlpha(0.55);

    private static readonly Color[] MotorColors =
    [
        Color.FromHex("#FF6B6B"),
        Color.FromHex("#51CF66"),
        Color.FromHex("#5C9DFF"),
        Color.FromHex("#FFD43B"),
    ];

    /// <summary>Colour for one motor, by zero-based index.</summary>
    public static Color Motor(int index) => MotorColors[index % MotorColors.Length];
}
