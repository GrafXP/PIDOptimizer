// PIDOptimizer.Analysis — GPL-3.0-or-later. See LICENSE.

using System.Globalization;
using System.Text;

namespace PIDOptimizer.Analysis.Tuning;

/// <summary>
/// Renders candidate profiles as Betaflight CLI commands to paste into the configurator.
/// </summary>
/// <remarks>
/// <para>
/// The tool never talks to the flight controller. Emitting text you paste yourself keeps the
/// aircraft under your control and makes every change reviewable before it happens.
/// </para>
/// <para>
/// Two details in here are easy to get wrong and would silently ruin an experiment. The CLI
/// <c>profile</c> command is <b>zero-based</b> even though the configurator numbers profiles
/// from one, so profile 1 in the UI is <c>profile 0</c> here. And setting a
/// <c>simplified_*</c> value does not itself recompute the PIDs — only
/// <c>simplified_tuning apply</c> does that, so every profile block ends with it.
/// </para>
/// </remarks>
public static class CliScript
{
    /// <summary>Stick commands for selecting a profile while disarmed, indexed from profile 1.</summary>
    private static readonly string[] StickCommands =
    [
        "throttle down + yaw left + pitch middle + roll left",
        "throttle down + yaw left + pitch up + roll middle",
        "throttle down + yaw left + pitch middle + roll right",
    ];

    /// <summary>Builds the full script for a set of candidates.</summary>
    /// <param name="recommendation">The proposal to render.</param>
    /// <param name="sourceDescription">Where the analysis came from, for the header comment.</param>
    /// <param name="craftName">Craft name, for the header comment.</param>
    public static string Build(Recommendation recommendation, string sourceDescription, string craftName)
    {
        var script = new StringBuilder();

        script.AppendLine("# ---------------------------------------------------------------");
        script.AppendLine(CultureInfo.InvariantCulture,
            $"# PID Optimizer — candidate profiles{(string.IsNullOrWhiteSpace(craftName) ? "" : $" for {craftName}")}");
        script.AppendLine(CultureInfo.InvariantCulture, $"# Analysed from: {sourceDescription}");
        script.AppendLine(CultureInfo.InvariantCulture,
            $"# Generated:     {DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}");
        script.AppendLine("#");
        script.AppendLine(CultureInfo.InvariantCulture, $"# Diagnosis: {recommendation.Diagnosis.Summary}");
        foreach (string line in recommendation.Diagnosis.Evidence)
        {
            script.AppendLine(CultureInfo.InvariantCulture, $"#   - {line}");
        }

        if (recommendation.Warnings.Count > 0)
        {
            script.AppendLine("#");
            foreach (string warning in recommendation.Warnings)
            {
                script.AppendLine(CultureInfo.InvariantCulture, $"# NOTE: {warning}");
            }
        }

        script.AppendLine("#");
        script.AppendLine("# Paste this whole block into the Betaflight CLI and press enter.");
        script.AppendLine("# The flight controller reboots on 'save'.");
        script.AppendLine("#");
        script.AppendLine("# Then fly one profile per arm, switching between arms while DISARMED:");
        foreach (Candidate candidate in recommendation.Candidates)
        {
            int index = candidate.ProfileIndex - 1;
            if (index >= 0 && index < StickCommands.Length)
            {
                script.AppendLine(CultureInfo.InvariantCulture,
                    $"#   profile {candidate.ProfileIndex} ({candidate.Name}): {StickCommands[index]}");
            }
        }

        script.AppendLine("#");
        script.AppendLine("# Fly each one normally — a minute of varied flying with some deliberate");
        script.AppendLine("# rolls, flips and stops. Then load the new log to compare them.");
        script.AppendLine("# ---------------------------------------------------------------");

        foreach (Candidate candidate in recommendation.Candidates)
        {
            script.AppendLine();
            AppendProfile(script, candidate);
        }

        script.AppendLine();
        script.AppendLine("# Leave the craft on the control profile, then store everything.");
        script.AppendLine("profile 0");
        script.AppendLine("save");

        return script.ToString();
    }

    private static void AppendProfile(StringBuilder script, Candidate candidate)
    {
        script.AppendLine(CultureInfo.InvariantCulture, $"# --- Profile {candidate.ProfileIndex}: {candidate.Name} ---");
        script.AppendLine(CultureInfo.InvariantCulture, $"# {candidate.Rationale}");

        if (candidate.Changes.Count > 0)
        {
            script.AppendLine(CultureInfo.InvariantCulture,
                $"# Changed: {CandidateGenerator.DescribeChanges(candidate)}");
        }

        // The CLI numbers profiles from zero; the configurator numbers them from one.
        script.AppendLine(CultureInfo.InvariantCulture, $"profile {candidate.ProfileIndex - 1}");

        SliderSet s = candidate.Sliders;

        // Every slider is written, not just the changed ones, so the profile is fully defined
        // regardless of what a previous experiment may have left in it.
        script.AppendLine(CultureInfo.InvariantCulture, $"set simplified_pids_mode = {(int)s.PidsMode}");
        Append(script, SliderName.MasterMultiplier, s.MasterMultiplier);
        Append(script, SliderName.PiGain, s.PiGain);
        Append(script, SliderName.IGain, s.IGain);
        Append(script, SliderName.DGain, s.DGain);
        Append(script, SliderName.DMaxGain, s.DMaxGain);
        Append(script, SliderName.FeedforwardGain, s.FeedforwardGain);
        Append(script, SliderName.PitchPiGain, s.PitchPiGain);
        Append(script, SliderName.PitchDGain, s.PitchDGain);
        script.AppendLine(CultureInfo.InvariantCulture, $"set simplified_gyro_filter = {s.GyroFilter}");
        Append(script, SliderName.GyroFilterMultiplier, s.GyroFilterMultiplier);
        script.AppendLine(CultureInfo.InvariantCulture, $"set simplified_dterm_filter = {s.DtermFilter}");
        Append(script, SliderName.DtermFilterMultiplier, s.DtermFilterMultiplier);

        // Without this the sliders are stored but the PID values are never recalculated.
        script.AppendLine("simplified_tuning apply");
    }

    private static void Append(StringBuilder script, SliderName slider, int value) =>
        script.AppendLine(CultureInfo.InvariantCulture, $"set {SliderSet.CliName(slider)} = {value}");
}
