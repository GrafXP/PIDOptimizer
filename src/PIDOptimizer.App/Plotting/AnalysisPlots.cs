// PIDOptimizer — GPL-3.0-or-later. See LICENSE.

using System.Windows;
using System.Windows.Controls;
using PIDOptimizer.Analysis.Metrics;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlot.WPF;

namespace PIDOptimizer.App.Plotting;

/// <summary>
/// Renders the analysis tab: a step response and a noise spectrum for each axis.
/// </summary>
/// <remarks>
/// These two plots answer the two questions a tune has to satisfy at once. The step response
/// shows whether the craft does what it is told; the spectrum shows how much noise is reaching
/// the motors, which is what limits how hard the response can be pushed. Showing them side by
/// side per axis keeps that trade-off visible.
/// </remarks>
public sealed class AnalysisPlots(Grid container)
{
    private readonly List<WpfPlot> _plots = [];

    /// <summary>Removes every plot.</summary>
    public void Clear()
    {
        _plots.Clear();
        container.Children.Clear();
        container.RowDefinitions.Clear();
        container.ColumnDefinitions.Clear();
    }

    /// <summary>Draws the analysis for one flight.</summary>
    public void Show(AnalysisResult analysis)
    {
        Clear();

        container.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        container.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (int axis = 0; axis < 3; axis++)
        {
            container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            AxisStepResponse? step = analysis.StepResponses.FirstOrDefault(s => s.Axis == axis);
            AxisNoise? noise = analysis.Noise.FirstOrDefault(n => n.Axis == axis);

            if (step is not null)
            {
                WpfPlot control = BuildStepResponse(step, axis == 2);
                Grid.SetRow(control, axis);
                Grid.SetColumn(control, 0);
                container.Children.Add(control);
                _plots.Add(control);
            }

            if (noise is not null)
            {
                WpfPlot control = BuildSpectrum(noise, axis == 2);
                Grid.SetRow(control, axis);
                Grid.SetColumn(control, 1);
                container.Children.Add(control);
                _plots.Add(control);
            }
        }

        foreach (WpfPlot plot in _plots)
        {
            plot.Refresh();
        }
    }

    private static WpfPlot BuildStepResponse(AxisStepResponse axis, bool showXAxis)
    {
        var control = new WpfPlot();
        Plot plot = control.Plot;
        Style(plot);

        if (axis.Combined is null)
        {
            plot.Axes.Title.Label.Text = $"{axis.AxisName} — not enough stick movement to measure";
            plot.Axes.Title.Label.ForeColor = PlotTheme.Text;
            plot.Axes.Title.Label.FontSize = 12;
            return control;
        }

        // A perfectly following craft would sit exactly on 1.0; the distance from this line is
        // the whole story of the plot.
        HorizontalLine target = plot.Add.HorizontalLine(1.0);
        target.Color = PlotTheme.Axis;
        target.LineWidth = 1;
        target.LinePattern = LinePattern.Dashed;

        AddCurve(plot, axis.SmallInput, PlotTheme.GyroUnfiltered, 1.2f);
        AddCurve(plot, axis.LargeInput, PlotTheme.Setpoint, 1.2f);
        AddCurve(plot, axis.Combined, PlotTheme.Gyro, 2.2f);

        StepResponseMetrics m = axis.Combined.Metrics;
        plot.Axes.Title.Label.Text =
            $"{axis.AxisName} step response — {m.OvershootPercent:F0}% overshoot, "
            + $"{m.RiseTimeSeconds * 1000:F0} ms rise, {m.SteadyStateGain:F2}× rate";
        plot.Axes.Title.Label.ForeColor = PlotTheme.Text;
        plot.Axes.Title.Label.FontSize = 12;
        plot.Axes.Title.Label.Bold = false;

        plot.Axes.Left.Label.Text = "response";
        plot.Axes.Left.Label.ForeColor = PlotTheme.Text;
        plot.Axes.Left.Label.FontSize = 11;

        if (showXAxis)
        {
            plot.Axes.Bottom.Label.Text = "time after step (s)";
            plot.Axes.Bottom.Label.ForeColor = PlotTheme.Text;
            plot.Axes.Bottom.Label.FontSize = 11;
        }

        Legend legend = plot.ShowLegend(Alignment.LowerRight);
        StyleLegend(legend);

        plot.Axes.AutoScale();
        plot.Axes.SetLimitsY(-0.1, Math.Max(1.6, axis.Combined.Response.Max() * 1.15));
        return control;
    }

    private static void AddCurve(Plot plot, StepResponseCurve? curve, Color color, float width)
    {
        if (curve is null)
        {
            return;
        }

        SignalXY signal = plot.Add.SignalXY(curve.TimeSeconds, curve.Response, color);
        signal.LegendText = $"{curve.Label} ({curve.Metrics.SampleCount})";
        signal.LineWidth = width;
        signal.MarkerStyle = MarkerStyle.None;
    }

    private static WpfPlot BuildSpectrum(AxisNoise axis, bool showXAxis)
    {
        var control = new WpfPlot();
        Plot plot = control.Plot;
        Style(plot);

        AddSpectrum(plot, axis.Unfiltered, "unfiltered gyro", PlotTheme.GyroUnfiltered, 1.2f);
        AddSpectrum(plot, axis.Filtered, "filtered gyro", PlotTheme.Gyro, 1.6f);
        AddSpectrum(plot, axis.DTerm, "D term", PlotTheme.TermD, 1.0f);

        string attenuation = axis.MotorBandAttenuation is { } a
            ? $", filters cut motor-band noise to {a * 100:F0}%"
            : "";
        plot.Axes.Title.Label.Text = $"{axis.AxisName} noise{attenuation}";
        plot.Axes.Title.Label.ForeColor = PlotTheme.Text;
        plot.Axes.Title.Label.FontSize = 12;
        plot.Axes.Title.Label.Bold = false;

        plot.Axes.Left.Label.Text = "dB";
        plot.Axes.Left.Label.ForeColor = PlotTheme.Text;
        plot.Axes.Left.Label.FontSize = 11;

        if (showXAxis)
        {
            plot.Axes.Bottom.Label.Text = "frequency (Hz)";
            plot.Axes.Bottom.Label.ForeColor = PlotTheme.Text;
            plot.Axes.Bottom.Label.FontSize = 11;
        }

        Legend legend = plot.ShowLegend(Alignment.UpperRight);
        StyleLegend(legend);

        plot.Axes.AutoScale();
        return control;
    }

    /// <summary>
    /// Adds a spectrum in decibels. Noise spans several orders of magnitude, so a linear scale
    /// would render everything except the largest peak as a flat line on the axis.
    /// </summary>
    private static void AddSpectrum(Plot plot, Spectrum? spectrum, string label, Color color, float width)
    {
        if (spectrum is null)
        {
            return;
        }

        var decibels = new double[spectrum.PowerDensity.Length];
        for (int i = 0; i < decibels.Length; i++)
        {
            decibels[i] = 10 * Math.Log10(Math.Max(spectrum.PowerDensity[i], 1e-12));
        }

        SignalXY signal = plot.Add.SignalXY(spectrum.FrequenciesHz, decibels, color);
        signal.LegendText = label;
        signal.LineWidth = width;
        signal.MarkerStyle = MarkerStyle.None;
    }

    private static void Style(Plot plot)
    {
        plot.FigureBackground.Color = PlotTheme.Surface;
        plot.DataBackground.Color = PlotTheme.Background;
        plot.Axes.Color(PlotTheme.Axis);
        plot.Axes.FrameColor(PlotTheme.Axis);
        plot.Grid.MajorLineColor = PlotTheme.Grid;
        plot.Grid.MinorLineColor = PlotTheme.Grid;
    }

    private static void StyleLegend(Legend legend)
    {
        legend.BackgroundColor = PlotTheme.Surface.WithAlpha(0.85);
        legend.FontColor = PlotTheme.Text;
        legend.OutlineColor = PlotTheme.Axis;
        legend.FontSize = 10;
    }
}
