// PIDOptimizer — GPL-3.0-or-later. See LICENSE.

using BetaflightBlackbox;
using ScottPlot;

namespace PIDOptimizer.App.Plotting;

/// <summary>One trace on a plot, resolved against a decoded log.</summary>
/// <param name="Label">Legend text.</param>
/// <param name="Values">Sample values, already scaled to the display unit.</param>
/// <param name="Color">Line colour.</param>
/// <param name="Width">Line width; emphasised traces are drawn thicker.</param>
public sealed record PlotSeries(string Label, double[] Values, Color Color, float Width = 1.3f);

/// <summary>One stacked plot: a title, a unit for the y-axis, and the traces to draw.</summary>
/// <param name="Title">Pane heading, e.g. "Roll".</param>
/// <param name="YLabel">Y-axis unit label.</param>
/// <param name="Series">Traces to draw, in draw order.</param>
public sealed record PlotPane(string Title, string YLabel, IReadOnlyList<PlotSeries> Series);

/// <summary>
/// A named set of plots answering one tuning question.
/// </summary>
/// <remarks>
/// A log has 47 fields, but they are only meaningful in particular combinations — setpoint
/// against gyro tells you about tracking, filtered against unfiltered gyro tells you about
/// noise. Presenting those combinations directly is more useful than a list of checkboxes.
/// </remarks>
/// <param name="Name">Short name shown in the selector.</param>
/// <param name="Description">What the group is for.</param>
/// <param name="Build">Produces the panes for a given log.</param>
public sealed record FieldGroup(string Name, string Description, Func<FlightLog, IReadOnlyList<PlotPane>> Build)
{
    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>The built-in field groups.</summary>
public static class FieldGroups
{
    private static readonly string[] AxisNames = ["Roll", "Pitch", "Yaw"];

    /// <summary>All groups, in menu order.</summary>
    public static IReadOnlyList<FieldGroup> All { get; } =
    [
        new("Tracking", "Commanded rate against measured rate — the core PID view", BuildTracking),
        new("PID terms", "Contribution of each PID term to the output", BuildPidTerms),
        new("Noise", "Unfiltered against filtered gyro — how much the filters remove", BuildNoise),
        new("Motors", "Motor outputs, with saturation against the upper limit", BuildMotors),
        new("Motor RPM", "Measured RPM from bidirectional DShot telemetry", BuildRpm),
        new("Battery", "Pack voltage and current draw", BuildBattery),
    ];

    private static IReadOnlyList<PlotPane> BuildTracking(FlightLog log)
    {
        var panes = new List<PlotPane>();
        for (int axis = 0; axis < 3; axis++)
        {
            var series = new List<PlotSeries>();
            // Gyro underneath and slightly thicker, setpoint on top: where the craft tracks
            // well the two coincide, and every deviation shows up as setpoint peeling away.
            Add(series, log, $"gyroADC[{axis}]", "gyro", PlotTheme.Gyro, 1.9f);
            Add(series, log, $"setpoint[{axis}]", "setpoint", PlotTheme.Setpoint, 1.1f);
            if (series.Count > 0)
            {
                panes.Add(new PlotPane(AxisNames[axis], "deg/s", series));
            }
        }

        return panes;
    }

    private static IReadOnlyList<PlotPane> BuildPidTerms(FlightLog log)
    {
        var panes = new List<PlotPane>();
        for (int axis = 0; axis < 3; axis++)
        {
            var series = new List<PlotSeries>();
            Add(series, log, $"axisP[{axis}]", "P", PlotTheme.TermP);
            Add(series, log, $"axisI[{axis}]", "I", PlotTheme.TermI);
            // Yaw has no D term in a typical Betaflight configuration, so this field is absent.
            Add(series, log, $"axisD[{axis}]", "D", PlotTheme.TermD);
            Add(series, log, $"axisF[{axis}]", "F", PlotTheme.TermF);
            if (series.Count > 0)
            {
                panes.Add(new PlotPane(AxisNames[axis], "output", series));
            }
        }

        return panes;
    }

    private static IReadOnlyList<PlotPane> BuildNoise(FlightLog log)
    {
        var panes = new List<PlotPane>();
        for (int axis = 0; axis < 3; axis++)
        {
            var series = new List<PlotSeries>();
            // Raw signal underneath, filtered on top: the visible halo is what the filters removed.
            Add(series, log, $"gyroUnfilt[{axis}]", "unfiltered", PlotTheme.GyroUnfiltered, 1.9f);
            Add(series, log, $"gyroADC[{axis}]", "filtered", PlotTheme.Gyro, 1.1f);
            if (series.Count > 0)
            {
                panes.Add(new PlotPane(AxisNames[axis], "deg/s", series));
            }
        }

        return panes;
    }

    private static IReadOnlyList<PlotPane> BuildMotors(FlightLog log)
    {
        var series = new List<PlotSeries>();
        for (int motor = 0; motor < 4; motor++)
        {
            Add(series, log, $"motor[{motor}]", $"motor {motor + 1}", PlotTheme.Motor(motor));
        }

        return series.Count > 0 ? [new PlotPane("Motors", "output", series)] : [];
    }

    private static IReadOnlyList<PlotPane> BuildRpm(FlightLog log)
    {
        var series = new List<PlotSeries>();
        for (int motor = 0; motor < 4; motor++)
        {
            if (log.GetMotorRpm(motor) is { } rpm)
            {
                series.Add(new PlotSeries($"motor {motor + 1}", rpm, PlotTheme.Motor(motor)));
            }
        }

        return series.Count > 0 ? [new PlotPane("Motor RPM", "rpm", series)] : [];
    }

    private static IReadOnlyList<PlotPane> BuildBattery(FlightLog log)
    {
        var panes = new List<PlotPane>();

        var voltage = new List<PlotSeries>();
        Add(voltage, log, "vbatLatest", "pack voltage", PlotTheme.Voltage, 1.6f, scale: 0.01);
        if (voltage.Count > 0)
        {
            panes.Add(new PlotPane("Battery voltage", "V", voltage));
        }

        var current = new List<PlotSeries>();
        Add(current, log, "amperageLatest", "current", PlotTheme.Current, 1.6f, scale: 0.01);
        if (current.Count > 0)
        {
            panes.Add(new PlotPane("Current draw", "A", current));
        }

        return panes;
    }

    /// <summary>
    /// Adds a trace if the log actually contains that field. Which fields are recorded depends
    /// on the logging rate and debug mode, so absent fields are normal and simply omitted.
    /// </summary>
    private static void Add(List<PlotSeries> series, FlightLog log, string field, string label,
                            Color color, float width = 1.3f, double scale = 1.0)
    {
        if (!log.TryGetField(field, out double[]? values))
        {
            return;
        }

        if (scale != 1.0)
        {
            var scaled = new double[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                scaled[i] = values[i] * scale;
            }

            values = scaled;
        }

        series.Add(new PlotSeries(label, values, color, width));
    }
}
