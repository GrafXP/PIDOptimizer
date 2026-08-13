// PIDOptimizer.Analysis — GPL-3.0-or-later. See LICENSE.

using System.Text.Json;
using System.Text.Json.Serialization;
using PIDOptimizer.Analysis.Tuning;

namespace PIDOptimizer.Analysis.Comparison;

/// <summary>A candidate as it was proposed, kept so a later flight can be traced back to it.</summary>
/// <param name="ProfileIndex">Betaflight profile it was written to, 1-based.</param>
/// <param name="Name">Short label.</param>
/// <param name="Rationale">Why it was proposed.</param>
/// <param name="Sliders">The exact slider values.</param>
/// <param name="IsControl">True for the unchanged baseline.</param>
public sealed record StoredCandidate(
    int ProfileIndex,
    string Name,
    string Rationale,
    SliderSet Sliders,
    bool IsControl);

/// <summary>One round of the tuning loop: what was proposed, and why.</summary>
/// <param name="Id">Stable identifier, also the file name.</param>
/// <param name="CreatedUtc">When the proposal was made.</param>
/// <param name="CraftName">Craft the proposal was for.</param>
/// <param name="SourceLog">Log the diagnosis came from.</param>
/// <param name="DiagnosisSummary">Plain-language conclusion.</param>
/// <param name="Factor">The limiting factor identified.</param>
/// <param name="Slider">The slider that was bracketed.</param>
/// <param name="Candidates">The profiles proposed.</param>
public sealed record Experiment(
    string Id,
    DateTime CreatedUtc,
    string CraftName,
    string SourceLog,
    string DiagnosisSummary,
    LimitingFactor Factor,
    SliderName Slider,
    IReadOnlyList<StoredCandidate> Candidates);

/// <summary>
/// Remembers what was proposed, so a later log can be matched back to it automatically.
/// </summary>
/// <remarks>
/// This is what removes the bookkeeping from the loop. Because each arm records its own slider
/// values in the log header, a returning flight can be matched to the candidate it was flying
/// by comparing those values — the pilot never has to label anything or remember which profile
/// was which.
/// </remarks>
public sealed class ExperimentStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _directory;

    /// <summary>Creates a store, defaulting to the per-user application data folder.</summary>
    public ExperimentStore(string? directory = null)
    {
        _directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PIDOptimizer",
            "experiments");
    }

    /// <summary>Where experiments are kept.</summary>
    public string Directory => _directory;

    /// <summary>Records a proposal and returns the stored form.</summary>
    public Experiment Save(Recommendation recommendation, string craftName, string sourceLog)
    {
        var experiment = new Experiment(
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Sanitize(craftName)}",
            DateTime.UtcNow,
            craftName,
            sourceLog,
            recommendation.Diagnosis.Summary,
            recommendation.Diagnosis.Factor,
            recommendation.Diagnosis.Slider,
            [.. recommendation.Candidates.Select(c =>
                new StoredCandidate(c.ProfileIndex, c.Name, c.Rationale, c.Sliders, c.IsControl))]);

        System.IO.Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, experiment.Id + ".json"),
            JsonSerializer.Serialize(experiment, Json));

        return experiment;
    }

    /// <summary>Loads every stored experiment, newest first. Unreadable files are skipped.</summary>
    public IReadOnlyList<Experiment> LoadAll()
    {
        if (!System.IO.Directory.Exists(_directory))
        {
            return [];
        }

        var experiments = new List<Experiment>();
        foreach (string path in System.IO.Directory.EnumerateFiles(_directory, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<Experiment>(File.ReadAllText(path), Json) is { } experiment)
                {
                    experiments.Add(experiment);
                }
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                // A corrupt or half-written file should not stop the rest from loading.
            }
        }

        return [.. experiments.OrderByDescending(e => e.CreatedUtc)];
    }

    /// <summary>
    /// Finds the candidate whose slider values match a flown session exactly. An exact match is
    /// required deliberately — a near miss means the craft was not flying what was proposed,
    /// and quietly pairing it with the closest guess would corrupt the comparison.
    /// </summary>
    public (Experiment Experiment, StoredCandidate Candidate)? FindMatch(SliderSet flown)
    {
        foreach (Experiment experiment in LoadAll())
        {
            foreach (StoredCandidate candidate in experiment.Candidates)
            {
                if (candidate.Sliders == flown)
                {
                    return (experiment, candidate);
                }
            }
        }

        return null;
    }

    /// <summary>Deletes a stored experiment.</summary>
    public void Delete(string id)
    {
        string path = Path.Combine(_directory, id + ".json");
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static string Sanitize(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "craft";
        }

        char[] cleaned = [.. name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_')];
        return cleaned.Length > 0 ? new string(cleaned) : "craft";
    }
}
