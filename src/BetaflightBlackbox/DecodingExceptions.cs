// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

namespace BetaflightBlackbox;

/// <summary>
/// Thrown when a log declares a field encoding this decoder cannot handle.
/// </summary>
/// <remarks>
/// Failing clearly matters more than limping on here: every field in a frame is decoded from
/// the same byte stream, so guessing at one encoding would misalign the reader and corrupt
/// every value after it.
/// </remarks>
public sealed class UnsupportedEncodingException(int encodingId, string detail)
    : Exception($"Field encoding {encodingId} is not supported. {detail}")
{
    /// <summary>The numeric encoding id from the log header.</summary>
    public int EncodingId { get; } = encodingId;
}

/// <summary>
/// Thrown when a log declares a field predictor this decoder does not know.
/// </summary>
/// <remarks>
/// As with encodings, failing loudly beats silently producing plausible-looking but wrong
/// values, since predictors feed each other frame to frame.
/// </remarks>
public sealed class UnsupportedPredictorException(int predictorId)
    : Exception($"Field predictor {predictorId} is not supported.")
{
    /// <summary>The numeric predictor id from the log header.</summary>
    public int PredictorId { get; } = predictorId;
}
