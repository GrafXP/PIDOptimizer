// PIDOptimizer — GPL-3.0-or-later. See LICENSE.

using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using BetaflightBlackbox;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using PIDOptimizer.Analysis.Comparison;
using PIDOptimizer.Analysis.Metrics;
using PIDOptimizer.Analysis.Tuning;
using PIDOptimizer.App.Plotting;

namespace PIDOptimizer.App.ViewModels;

/// <summary>
/// Drives the main window: opening files, choosing a session and view, analysing the flight,
/// and turning that analysis into candidate tunes.
/// </summary>
/// <remarks>
/// Decoding and analysis both run off the UI thread. Decoding is fast enough that this is
/// rarely visible, but comparing every session in a file is genuinely slow and must not freeze
/// the window.
/// </remarks>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly ExperimentStore _experiments = new();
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

    [ObservableProperty]
    private AnalysisResult? _analysis;

    [ObservableProperty]
    private Recommendation? _recommendation;

    [ObservableProperty]
    private string _cliText = "";

    [ObservableProperty]
    private ComparisonReport? _comparison;

    [ObservableProperty]
    private string? _proposalSavedMessage;

    /// <summary>Sessions found in the currently open file.</summary>
    public ObservableCollection<SessionViewModel> Sessions { get; } = [];

    /// <summary>Metadata shown in the side panel for the current session.</summary>
    public ObservableCollection<MetadataSection> Metadata { get; } = [];

    /// <summary>Candidate profiles proposed for the current session.</summary>
    public ObservableCollection<CandidateViewModel> Candidates { get; } = [];

    /// <summary>Rows of the session comparison table.</summary>
    public ObservableCollection<ComparisonRowViewModel> ComparisonRows { get; } = [];

    /// <summary>The selectable field groups for the log view.</summary>
    public IReadOnlyList<FieldGroup> Groups => FieldGroups.All;

    /// <summary>Raised when the log plots need to be rebuilt.</summary>
    public event EventHandler? PlotsChanged;

    /// <summary>Raised when the analysis plots need to be rebuilt.</summary>
    public event EventHandler? AnalysisChanged;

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
        Comparison = null;
        ComparisonRows.Clear();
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
            Candidates.Clear();
            CurrentLog = null;
            Analysis = null;
            Recommendation = null;
            Status = "Could not open the log.";
            Warning = e.Message;
            PlotsChanged?.Invoke(this, EventArgs.Empty);
            AnalysisChanged?.Invoke(this, EventArgs.Empty);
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

    partial void OnCurrentLogChanged(FlightLog? value) => ExportCsvCommand.NotifyCanExecuteChanged();

    private async Task DecodeAsync(SessionViewModel session)
    {
        await (_decodeCancellation?.CancelAsync() ?? Task.CompletedTask);
        _decodeCancellation = new CancellationTokenSource();
        CancellationToken token = _decodeCancellation.Token;

        IsBusy = true;
        Progress = 0;
        Warning = null;
        ProposalSavedMessage = null;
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
                Warning = "This recording ends part-way through a frame, so its last moments are "
                          + $"missing. Everything before that point decoded normally "
                          + $"({log.FrameCount:N0} frames, {log.DurationSeconds:F1} s).";
            }

            PlotsChanged?.Invoke(this, EventArgs.Empty);

            Status = "Analysing flight…";
            AnalysisResult analysis = await Task.Run(
                () => FlightAnalyzer.Analyze(log, FileName, session.Index), token);

            token.ThrowIfCancellationRequested();
            ApplyAnalysis(analysis);

            Status = $"{log.FrameCount:N0} frames · {log.DurationSeconds:F1} s · "
                     + $"{analysis.Confidence.Level} confidence";
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer selection.
        }
        catch (Exception e) when (e is InvalidLogException or UnsupportedEncodingException or UnsupportedPredictorException)
        {
            CurrentLog = null;
            Analysis = null;
            Recommendation = null;
            Metadata.Clear();
            Candidates.Clear();
            Status = "Could not decode this session.";
            Warning = e.Message;
            PlotsChanged?.Invoke(this, EventArgs.Empty);
            AnalysisChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            IsBusy = false;
            Progress = 0;
        }
    }

    private void ApplyAnalysis(AnalysisResult analysis)
    {
        Analysis = analysis;

        Recommendation recommendation = CandidateGenerator.Generate(analysis);
        Recommendation = recommendation;

        Candidates.Clear();
        foreach (Candidate candidate in recommendation.Candidates)
        {
            Candidates.Add(new CandidateViewModel(candidate));
        }

        CliText = recommendation.HasCandidates
            ? CliScript.Build(recommendation, analysis.Label, analysis.CraftName)
            : "";

        SaveProposalCommand.NotifyCanExecuteChanged();
        CopyCliCommand.NotifyCanExecuteChanged();
        AnalysisChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool HasCandidates() => Recommendation?.HasCandidates == true;

    /// <summary>Copies the generated CLI to the clipboard.</summary>
    [RelayCommand(CanExecute = nameof(HasCandidates))]
    private void CopyCli()
    {
        if (string.IsNullOrEmpty(CliText))
        {
            return;
        }

        try
        {
            Clipboard.SetText(CliText);
            ProposalSavedMessage = "CLI copied. Paste it into the Betaflight CLI tab.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // The clipboard is occasionally locked by another process; the text is still on
            // screen to copy by hand, so this is not worth interrupting the user for.
            ProposalSavedMessage = "Could not reach the clipboard — select the text and copy it manually.";
        }
    }

    /// <summary>
    /// Records the proposal so that a later flight can be matched back to it automatically.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasCandidates))]
    private void SaveProposal()
    {
        if (Recommendation is not { } recommendation || Analysis is not { } analysis)
        {
            return;
        }

        try
        {
            Experiment saved = _experiments.Save(recommendation, analysis.CraftName, analysis.Label);
            ProposalSavedMessage =
                $"Saved as {saved.Id}. After flying these profiles, open the new log and press "
                + "\"Compare all sessions\" — each arm will be matched to its candidate automatically.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ProposalSavedMessage = $"Could not save the proposal: {e.Message}";
        }
    }

    /// <summary>Analyses every session in the file and ranks them against each other.</summary>
    [RelayCommand]
    private async Task CompareAllSessionsAsync()
    {
        if (Sessions.Count == 0)
        {
            return;
        }

        IsBusy = true;
        Progress = 0;
        Status = "Analysing every session…";

        try
        {
            List<BlackboxSession> sessions = [.. Sessions.Select(s => s.Session)];
            string fileName = FileName;

            var progress = new Progress<double>(fraction => Progress = fraction);

            ComparisonReport report = await Task.Run(() =>
            {
                var analyses = new List<AnalysisResult>();
                for (int i = 0; i < sessions.Count; i++)
                {
                    FlightLog log = sessions[i].Decode();
                    analyses.Add(FlightAnalyzer.Analyze(log, fileName, sessions[i].Index));
                    ((IProgress<double>)progress).Report((i + 1) / (double)sessions.Count);
                }

                return SessionComparer.Compare(analyses, _experiments);
            });

            Comparison = report;
            ComparisonRows.Clear();
            foreach (ComparisonRow row in report.Rows)
            {
                ComparisonRows.Add(new ComparisonRowViewModel(row, report.Sessions.Count));
            }

            Status = report.IsMeaningful
                ? $"Compared {report.Sessions.Count} sessions."
                : "Only one session in this file, so there is nothing to compare.";
        }
        catch (Exception e) when (e is InvalidLogException or IOException)
        {
            Status = "Could not compare the sessions.";
            Warning = e.Message;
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
