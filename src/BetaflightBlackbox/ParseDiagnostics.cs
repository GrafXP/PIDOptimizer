// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

namespace BetaflightBlackbox;

/// <summary>
/// What happened while decoding a session. Real logs are frequently imperfect — a flight
/// controller that loses power mid-write leaves a half-finished frame behind — so a decode
/// reports how much it recovered instead of failing outright.
/// </summary>
public sealed class ParseDiagnostics
{
    /// <summary>Number of data frames successfully decoded and kept.</summary>
    public int FramesDecoded { get; internal set; }

    /// <summary>Number of frames encountered, including ones that were skipped or rejected.</summary>
    public int FramesRead { get; internal set; }

    /// <summary>Number of frames rejected as corrupt or out of sequence.</summary>
    public int InvalidFrames { get; internal set; }

    /// <summary>
    /// True when the log ended part-way through a frame. The frames decoded before that point
    /// are still valid; typically only the final fraction of a second is lost.
    /// </summary>
    public bool Truncated { get; internal set; }

    /// <summary>Byte offset within the session's frame data where decoding stopped.</summary>
    public int TruncatedAtOffset { get; internal set; }

    /// <summary>True when the log contained an explicit "end of log" marker.</summary>
    public bool EndOfLogMarkerFound { get; internal set; }

    /// <summary>Events recorded during the session.</summary>
    public IReadOnlyList<LogEvent> Events { get; internal set; } = [];

    /// <summary>A one-line human-readable summary, suitable for a status bar.</summary>
    public string Summary
    {
        get
        {
            string state = Truncated
                ? $"truncated at 0x{TruncatedAtOffset:X}"
                : EndOfLogMarkerFound ? "complete" : "no end marker";
            string invalid = InvalidFrames > 0 ? $", {InvalidFrames} invalid" : "";
            return $"{FramesDecoded:N0} frames ({state}{invalid})";
        }
    }
}
