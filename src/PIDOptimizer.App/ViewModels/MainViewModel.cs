// PIDOptimizer — GPL-3.0-or-later. See LICENSE.

using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using BetaflightBlackbox;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using PIDOptimizer.App.Plotting;

namespace PIDOptimizer.App.ViewModels;

/// <summary>
/// Drives the main window: opening files, choosing a session and field group, and decoding.
/// </summary>
/// <remarks>
/// Decoding runs off the UI thread. It is fast enough that this is rarely visible, but a
/// pathologically large log should never freeze the window.
/// </remarks>
public sealed partial class MainViewModel : ObservableObject
{
    private CancellationTokenSource? _decodeCancellation;

    [ObservableProperty]
    private string _title = "PID Optimizer";

    [ObservableProperty]
    private string _fileName = "No log loaded";

    [ObservableProperty]
    private SessionViewModel? _selectedSession;

    [ObservableProperty]
    private FieldGroup _selectedGroup = FieldGroups.All[0];

    [ObservableProperty]
    private FlightLog? _currentLog;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string _status = "Open a Betaflight blackbox log to begin.";

    [ObservableProperty]
    private string? _warning;

    /// <summary>Sessions found in the currently open file.</summary>
    public ObservableCollection<SessionViewModel> Sessions { get; } = [];

    /// <summary>Metadata shown in the side panel for the current session.</summary>
    public ObservableCollection<MetadataSection> Metadata { get; } = [];

    /// <summary>The selectable field groups.</summary>
    public IReadOnlyList<FieldGroup> Groups => FieldGroups.All;

    /// <summary>Raised when the plots need to be rebuilt.</summary>
    public event EventHandler? PlotsChanged;

    /// <summary>Opens a log chosen from a file dialog.</summary>
    [RelayCommand]
    private async Task OpenAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open Betaflight blackbox log",
            Filter = "Blackbox logs (*.bbl;*.bfl;*.txt)|*.bbl;*.bfl;*.txt|All files (*.*)|*.*",
        };

        if (dialog.ShowDialog() == true)
        {
            await LoadAsync(dialog.FileName);
        }
    }

    /// <summary>Opens a log from a path, for example one dropped onto the window.</summary>
    public async Task LoadAsync(string path)
    {
        IsBusy = true;
        Warning = null;
        Status = $"Reading {Path.GetFileName(path)}…";

        try
        {
            BlackboxFile file = await Task.Run(() => BlackboxFile.Open(path));

            Sessions.Clear();
            foreach (BlackboxSession session in file.Sessions)
            {
                Sessions.Add(new SessionViewModel(session));
            }

            FileName = Path.GetFileName(path);
            Title = $"PID Optimizer — {FileName}";
            Status = $"{file.Sessions.Count} session(s) found.";

            // Default to the longest recording: in a multi-flight file the short ones are
            // usually bench tests or aborted arms.
            SelectedSession = Sessions.MaxBy(s => s.Session.FrameDataLength);
        }
        catch (Exception e) when (e is InvalidLogException or IOException or UnauthorizedAccessException)
        {
            Sessions.Clear();
            Metadata.Clear();
            CurrentLog = null;
            Status = "Could not open the log.";
            Warning = e.Message;
            PlotsChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnSelectedSessionChanged(SessionViewModel? value)
    {
        if (value is not null)
        {
            _ = DecodeAsync(value);
        }
    }

    partial void OnSelectedGroupChanged(FieldGroup value) => PlotsChanged?.Invoke(this, EventArgs.Empty);

    private async Task DecodeAsync(SessionViewModel session)
    {
        await (_decodeCancellation?.CancelAsync() ?? Task.CompletedTask);
        _decodeCancellation = new CancellationTokenSource();
        CancellationToken token = _decodeCancellation.Token;

        IsBusy = true;
        Progress = 0;
        Warning = null;
        Status = $"Decoding session {session.Index}…";

        try
        {
            var progress = new Progress<double>(fraction => Progress = fraction);
            FlightLog log = await Task.Run(() => session.Session.Decode(progress, token), token);

            token.ThrowIfCancellationRequested();

            CurrentLog = log;

            Metadata.Clear();
            foreach (MetadataSection metadataSection in MetadataBuilder.Build(log))
            {
                Metadata.Add(metadataSection);
            }

            Status = $"{log.FrameCount:N0} frames · {log.DurationSeconds:F1} s · {log.SampleRateHz:F0} Hz";
            if (log.Diagnostics.Truncated)
            {
                Warning = $"This recording ends part-way through a frame, so its last moments are "
                          + $"missing. Everything before that point decoded normally "
                          + $"({log.FrameCount:N0} frames, {log.DurationSeconds:F1} s).";
            }

            PlotsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer selection.
        }
        catch (Exception e) when (e is InvalidLogException or UnsupportedEncodingException or UnsupportedPredictorException)
        {
            CurrentLog = null;
            Metadata.Clear();
            Status = "Could not decode this session.";
            Warning = e.Message;
            PlotsChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            IsBusy = false;
            Progress = 0;
        }
    }

    /// <summary>Writes the decoded session to CSV, one row per frame.</summary>
    [RelayCommand(CanExecute = nameof(HasLog))]
    private async Task ExportCsvAsync()
    {
        if (CurrentLog is not { } log)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export decoded session",
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"{Path.GetFileNameWithoutExtension(FileName)}_s{SelectedSession?.Index ?? 1}.csv",
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        IsBusy = true;
        Status = "Exporting…";

        try
        {
            string path = dialog.FileName;
            await Task.Run(() => WriteCsv(log, path));
            Status = $"Exported to {Path.GetFileName(path)}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status = "Export failed.";
            Warning = e.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool HasLog() => CurrentLog is not null;

    partial void OnCurrentLogChanged(FlightLog? value) => ExportCsvCommand.NotifyCanExecuteChanged();

    private static void WriteCsv(FlightLog log, string path)
    {
        using var writer = new StreamWriter(path, append: false, Encoding.UTF8);
        var line = new StringBuilder();

        line.Append("time_s");
        foreach (string field in log.FieldNames)
        {
            line.Append(',').Append(field);
        }

        writer.WriteLine(line);

        double[][] columns = [.. log.FieldNames.Select(f => log[f])];
        for (int i = 0; i < log.FrameCount; i++)
        {
            line.Clear();
            line.Append(log.TimeSeconds[i].ToString("F6", CultureInfo.InvariantCulture));
            foreach (double[] column in columns)
            {
                line.Append(',').Append(column[i].ToString("G17", CultureInfo.InvariantCulture));
            }

            writer.WriteLine(line);
        }
    }
}
