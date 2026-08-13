// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

namespace BetaflightBlackbox;

/// <summary>
/// Decoded field values exactly as they appear in the log, before any interpretation.
/// </summary>
/// <remarks>
/// Every blackbox value is an integer on the wire, so this is the lossless form. Most callers
/// want <see cref="FlightLog"/> instead, which converts to <see cref="double"/> columns and
/// adds a time axis; this type exists for tooling that needs bit-exact values.
/// </remarks>
public sealed class RawFlightData
{
    /// <summary>
    /// Marks a value that had not been recorded yet. Slow-frame fields are carried forward
    /// onto main frames, so frames before the first slow frame have nothing to carry.
    /// </summary>
    public const long MissingValue = long.MinValue;

    internal RawFlightData(BlackboxHeaders headers,
                           string[] fieldNames,
                           long[] values,
                           int frameCount,
                           ParseDiagnostics diagnostics)
    {
        Headers = headers;
        FieldNames = fieldNames;
        Values = values;
        FrameCount = frameCount;
        Diagnostics = diagnostics;
    }

    /// <summary>Header values for the session this data came from.</summary>
    public BlackboxHeaders Headers { get; }

    /// <summary>Field names, in the same order as each row's values.</summary>
    public IReadOnlyList<string> FieldNames { get; }

    /// <summary>All values, row-major: frame <c>f</c> field <c>i</c> is at <c>f * FieldCount + i</c>.</summary>
    public long[] Values { get; }

    /// <summary>Number of decoded frames.</summary>
    public int FrameCount { get; }

    /// <summary>Number of fields per frame.</summary>
    public int FieldCount => FieldNames.Count;

    /// <summary>What happened during decoding, including whether the log was truncated.</summary>
    public ParseDiagnostics Diagnostics { get; }

    /// <summary>The value of one field in one frame.</summary>
    public long this[int frame, int field] => Values[(frame * FieldCount) + field];

    /// <summary>One frame's values.</summary>
    public ReadOnlySpan<long> Row(int frame) => Values.AsSpan(frame * FieldCount, FieldCount);
}
