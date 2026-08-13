// PIDOptimizer — GPL-3.0-or-later. See LICENSE.

using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BetaflightBlackbox;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlot.WPF;

namespace PIDOptimizer.App.Plotting;

/// <summary>
/// Manages the vertical stack of plots and keeps their time axes in step.
/// </summary>
/// <remarks>
/// Reading a log means comparing signals at the same instant — a motor spike against the gyro
/// trace that caused it — so panning or zooming any plot moves all of them together. A
/// throttle strip along the bottom keeps the whole flight visible for orientation while the
/// plots above are zoomed in.
/// </remarks>
public sealed class PlotStack(Grid container)
{
    private const double ThrottleStripHeight = 96;

    private readonly List<WpfPlot> _plots = [];
    private readonly List<PlotPane> _panes = [];
    private FlightLog? _log;

    /// <summary>Raised with the values under the cursor, or an empty string when it leaves.</summary>
    public event EventHandler<string>? ReadoutChanged;

    /// <summary>Removes every plot.</summary>
    public void Clear()
    {
        foreach (WpfPlot plot in _plots)
        {
            plot.MouseMove -= OnPlotMouseMove;
            plot.MouseLeave -= OnPlotMouseLeave;
        }

        _plots.Clear();
        _panes.Clear();
        container.Children.Clear();
        container.RowDefinitions.Clear();
        _log = null;
        ReadoutChanged?.Invoke(this, string.Empty);
    }

    /// <summary>Rebuilds the stack for a log and field group.</summary>
    public void Show(FlightLog log, FieldGroup group)
    {
        Clear();
        _log = log;

        IReadOnlyList<PlotPane> panes = group.Build(log);
        if (panes.Count == 0)
        {
            return;
        }

        IReadOnlyList<TimeSpanRange> armed = FlightSegments.ArmedRanges(log);
        bool hasThrottle = log.HasField("rcCommand[3]");

        for (int i = 0; i < panes.Count; i++)
        {
            container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        }

        if (hasThrottle)
        {
            container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ThrottleStripHeight) });
        }

        for (int i = 0; i < panes.Count; i++)
        {
            bool isLast = !hasThrottle && i == panes.Count - 1;
            WpfPlot control = CreatePane(log, panes[i], armed, showTimeAxis: isLast);
            Grid.SetRow(control, i);
            container.Children.Add(control);
            _plots.Add(control);
            _panes.Add(panes[i]);
        }

        if (hasThrottle)
        {
            PlotPane strip = BuildThrottlePane(log);
            WpfPlot control = CreatePane(log, strip, armed, showTimeAxis: true, compact: true);
            Grid.SetRow(control, panes.Count);
            container.Children.Add(control);
            _plots.Add(control);
            _panes.Add(strip);
        }

        LinkTimeAxes();

        foreach (WpfPlot plot in _plots)
        {
            plot.Refresh();
        }
    }

    private WpfPlot CreatePane(FlightLog log, PlotPane pane, IReadOnlyList<TimeSpanRange> armed,
                               bool showTimeAxis, bool compact = false)
    {
        var control = new WpfPlot();
        Plot plot = control.Plot;

        plot.FigureBackground.Color = PlotTheme.Surface;
        plot.DataBackground.Color = PlotTheme.Background;
        plot.Axes.Color(PlotTheme.Axis);
        plot.Axes.FrameColor(PlotTheme.Axis);
        plot.Grid.MajorLineColor = PlotTheme.Grid;
        plot.Grid.MinorLineColor = PlotTheme.Grid;

        // Shade the armed spans first so every trace draws on top of them.
        foreach (TimeSpanRange range in armed)
        {
            HorizontalSpan span = plot.Add.HorizontalSpan(range.Start, range.End, PlotTheme.ArmedSpan);
            span.LineWidth = 0;
        }

        foreach (PlotSeries series in pane.Series)
        {
            SignalXY signal = plot.Add.SignalXY(log.TimeSeconds, series.Values, series.Color);
            signal.LegendText = series.Label;
            signal.LineWidth = series.Width;
            signal.MarkerStyle = MarkerStyle.None;
        }

        // Mark the point where a motor can give no more; hitting it means the PID controller
        // has run out of authority, which explains a lot of tracking failures.
        if (pane.Title == "Motors")
        {
            HorizontalLine limit = plot.Add.HorizontalLine(log.Headers.MotorOutputRange.Max);
            limit.Color = PlotTheme.SaturationLine;
            limit.LineWidth = 1;
            limit.LinePattern = LinePattern.Dashed;
        }

        plot.Axes.Left.Label.Text = pane.YLabel;
        plot.Axes.Left.Label.ForeColor = PlotTheme.Text;
        plot.Axes.Left.Label.FontSize = 11;

        if (showTimeAxis)
        {
            plot.Axes.Bottom.Label.Text = "time (s)";
            plot.Axes.Bottom.Label.ForeColor = PlotTheme.Text;
            plot.Axes.Bottom.Label.FontSize = 11;
        }

        if (!compact)
        {
            plot.Axes.Title.Label.Text = pane.Title;
            plot.Axes.Title.Label.ForeColor = PlotTheme.Text;
            plot.Axes.Title.Label.FontSize = 12;
            plot.Axes.Title.Label.Bold = false;

            Legend legend = plot.ShowLegend(Alignment.UpperRight);
            legend.BackgroundColor = PlotTheme.Surface.WithAlpha(0.85);
            legend.FontColor = PlotTheme.Text;
            legend.OutlineColor = PlotTheme.Axis;
            legend.FontSize = 11;
        }
        else
        {
            plot.HideLegend();
        }

        plot.Axes.AutoScale();
        control.MouseMove += OnPlotMouseMove;
        control.MouseLeave += OnPlotMouseLeave;
        return control;
    }

    private static PlotPane BuildThrottlePane(FlightLog log)
    {
        double[] throttle = log["rcCommand[3]"];
        return new PlotPane("Throttle", "thr", [new PlotSeries("throttle", throttle, PlotTheme.Throttle)]);
    }

    /// <summary>
    /// Links every plot's time axis to every other, so a zoom or pan anywhere applies to all.
    /// </summary>
    private void LinkTimeAxes()
    {
        foreach (WpfPlot plot in _plots)
        {
            foreach (WpfPlot other in _plots)
            {
                if (!ReferenceEquals(plot, other))
                {
                    plot.Plot.Axes.Link(other, true, false);
                }
            }
        }
    }

    private void OnPlotMouseLeave(object sender, MouseEventArgs e) =>
        ReadoutChanged?.Invoke(this, string.Empty);

    private void OnPlotMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not WpfPlot control || _log is not { } log || log.FrameCount == 0)
        {
            return;
        }

        Point position = e.GetPosition(control);
        float scale = (float)control.DisplayScale;
        Coordinates coordinates = control.Plot.GetCoordinates(
            new Pixel((float)position.X * scale, (float)position.Y * scale));

        int index = NearestSample(log.TimeSeconds, coordinates.X);
        if (index < 0)
        {
            return;
        }

        ReadoutChanged?.Invoke(this, BuildReadout(log, index));
    }

    /// <summary>Builds the cursor readout: every visible trace's value at the same instant.</summary>
    private string BuildReadout(FlightLog log, int index)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.CurrentCulture, $"t = {log.TimeSeconds[index]:F3} s");

        foreach (PlotPane pane in _panes)
        {
            foreach (PlotSeries series in pane.Series)
            {
                if (index < series.Values.Length)
                {
                    text.Append(CultureInfo.CurrentCulture,
                        $"   ·   {pane.Title} {series.Label}: {series.Values[index]:0.##}");
                }
            }
        }

        return text.ToString();
    }

    /// <summary>Binary search for the sample nearest a time, since the time axis is ascending.</summary>
    private static int NearestSample(double[] time, double target)
    {
        if (time.Length == 0)
        {
            return -1;
        }

        int index = Array.BinarySearch(time, target);
        if (index >= 0)
        {
            return index;
        }

        index = ~index;
        if (index <= 0)
        {
            return 0;
        }

        if (index >= time.Length)
        {
            return time.Length - 1;
        }

        return target - time[index - 1] <= time[index] - target ? index - 1 : index;
    }
}
