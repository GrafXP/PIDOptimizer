// PIDOptimizer — GPL-3.0-or-later. See LICENSE.

using System.Globalization;
using PIDOptimizer.Analysis.Comparison;
using PIDOptimizer.Analysis.Tuning;

namespace PIDOptimizer.App.ViewModels;

/// <summary>One proposed profile, formatted for display.</summary>
public sealed class CandidateViewModel(Candidate candidate)
{
    /// <summary>The underlying candidate.</summary>
    public Candidate Candidate { get; } = candidate;

    /// <summary>Heading, e.g. "Profile 2 · D gain 115".</summary>
    public string Heading => $"Profile {Candidate.ProfileIndex} · {Candidate.Name}";

    /// <summary>Why this candidate exists.</summary>
    public string Rationale => Candidate.Rationale;

    /// <summary>What differs from the current tune.</summary>
    public string Changes => CandidateGenerator.DescribeChanges(Candidate);

    /// <summary>True for the unchanged baseline, which is styled differently.</summary>
    public bool IsControl => Candidate.IsControl;

    /// <summary>Stick command that selects this profile while disarmed.</summary>
    public string StickCommand => Candidate.ProfileIndex switch
    {
        1 => "throttle down + yaw left + pitch middle + roll left",
        2 => "throttle down + yaw left + pitch up + roll middle",
        3 => "throttle down + yaw left + pitch middle + roll right",
        _ => "",
    };
}

/// <summary>One metric across the compared sessions, formatted for the table.</summary>
public sealed class ComparisonRowViewModel
{
    private readonly ComparisonRow _row;

    /// <summary>Creates a view model for one comparison row.</summary>
    public ComparisonRowViewModel(ComparisonRow row, int sessionCount)
    {
        _row = row;
        Cells = [.. Enumerable.Range(0, sessionCount).Select(i => new ComparisonCell(
            Format(row.Values.Count > i ? row.Values[i] : null, row.Unit),
            row.BestIndex == i))];
    }

    /// <summary>Metric name.</summary>
    public string Metric => _row.Metric;

    /// <summary>What the metric means, shown as a tooltip.</summary>
    public string Explanation => _row.Explanation;

    /// <summary>One formatted value per session.</summary>
    public IReadOnlyList<ComparisonCell> Cells { get; }

    private static string Format(double? value, string unit)
    {
        if (value is not { } v)
        {
            return "—";
        }

        string formatted = Math.Abs(v) >= 100
            ? v.ToString("F0", CultureInfo.CurrentCulture)
            : Math.Abs(v) >= 10
                ? v.ToString("F1", CultureInfo.CurrentCulture)
                : v.ToString("F2", CultureInfo.CurrentCulture);

        return unit.Length > 0 ? $"{formatted} {unit}" : formatted;
    }
}

/// <summary>One cell of the comparison table.</summary>
/// <param name="Text">The formatted value.</param>
/// <param name="IsBest">True when this session was best on the row's metric.</param>
public sealed record ComparisonCell(string Text, bool IsBest);
