// PIDOptimizer — GPL-3.0-or-later. See LICENSE.

using System.IO;
using System.Windows;
using PIDOptimizer.App.Plotting;
using PIDOptimizer.App.ViewModels;

namespace PIDOptimizer.App;

/// <summary>
/// The main window.
/// </summary>
/// <remarks>
/// Plot construction is imperative rather than bound: ScottPlot's control is driven through
/// its API, and the number of panes changes with the selected field group. The view model
/// owns all the state and raises an event when the plots need rebuilding.
/// </remarks>
public partial class MainWindow : Window
{
    private readonly PlotStack _plotStack;
    private readonly AnalysisPlots _analysisPlots;

    /// <summary>Creates the window and wires the plots to the view model.</summary>
    public MainWindow()
    {
        InitializeComponent();

        _plotStack = new PlotStack(PlotContainer);
        _plotStack.ReadoutChanged += (_, text) => ReadoutText.Text = text;
        _analysisPlots = new AnalysisPlots(AnalysisContainer);

        ViewModel.PlotsChanged += (_, _) => RebuildPlots();
        ViewModel.AnalysisChanged += (_, _) => RebuildAnalysisPlots();

        Drop += OnDrop;
        DragOver += OnDragOver;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (App.StartupView is { } view
            && ViewModel.Groups.FirstOrDefault(
                g => g.Name.Equals(view, StringComparison.OrdinalIgnoreCase)) is { } group)
        {
            ViewModel.SelectedGroup = group;
        }

        if (App.StartupLogPath is { } path && File.Exists(path))
        {
            await ViewModel.LoadAsync(path);
        }

        if (App.CompareOnStartup && ViewModel.CompareAllSessionsCommand.CanExecute(null))
        {
            await ViewModel.CompareAllSessionsCommand.ExecuteAsync(null);
        }

        if (App.StartupTab is { } tab)
        {
            foreach (System.Windows.Controls.TabItem item in MainTabs.Items)
            {
                if (item.Header is string header
                    && header.Equals(tab, StringComparison.OrdinalIgnoreCase))
                {
                    MainTabs.SelectedItem = item;
                    break;
                }
            }
        }
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    private void RebuildPlots()
    {
        if (ViewModel.CurrentLog is { } log)
        {
            _plotStack.Show(log, ViewModel.SelectedGroup);
        }
        else
        {
            _plotStack.Clear();
        }
    }

    private void RebuildAnalysisPlots()
    {
        if (ViewModel.Analysis is { } analysis)
        {
            _analysisPlots.Show(analysis);
        }
        else
        {
            _analysisPlots.Clear();
        }
    }

    private static void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = TryGetDroppedLog(e) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (TryGetDroppedLog(e) is { } path)
        {
            await ViewModel.LoadAsync(path);
        }
    }

    private static string? TryGetDroppedLog(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)
            || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths)
        {
            return null;
        }

        string path = paths[0];
        string extension = Path.GetExtension(path);
        return extension.Equals(".bbl", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".bfl", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)
            ? path
            : null;
    }
}
