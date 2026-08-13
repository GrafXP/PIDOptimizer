// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

namespace BetaflightBlackbox.Decoding;

/// <summary>
/// Predictors turn the small deltas stored in the log back into absolute values. Which one
/// applies to which field is declared per-field in the log header.
/// </summary>
internal static class Predictors
{
    /// <summary>
    /// Predictor id the header uses for GPS longitude. The header reuses id 7 for both GPS
    /// home coordinates; the reader rewrites the second one to this so they stay distinct.
    /// </summary>
    public const int HomeCoord1Id = 256;

    public static FieldPredictor Resolve(int predictorId) => predictorId switch
    {
        0 => None,
        1 => Previous,
        2 => StraightLine,
        3 => Average2,
        4 => MinThrottle,
        5 => Motor0,
        6 => Increment,
        7 => HomeCoord0,
        8 => Const1500,
        9 => VBatRef,
        10 => LastMainFrameTime,
        11 => MinMotor,
        HomeCoord1Id => HomeCoord1,
        _ => throw new UnsupportedPredictorException(predictorId),
    };

    /// <summary>The value is already absolute.</summary>
    private static long None(long value, ParseContext ctx) => value;

    /// <summary>Delta against the same field in the previous frame.</summary>
    private static long Previous(long value, ParseContext ctx) => value + ctx.GetPastValue(0);

    /// <summary>Delta against a linear extrapolation of the previous two frames.</summary>
    private static long StraightLine(long value, ParseContext ctx)
    {
        long previous = ctx.GetPastValue(0);
        long previous2 = ctx.GetPastValue(1, previous);
        return value + (2 * previous) - previous2;
    }

    /// <summary>Delta against the mean of the previous two frames.</summary>
    private static long Average2(long value, ParseContext ctx)
    {
        long previous = ctx.GetPastValue(0);
        long previous2 = ctx.GetPastValue(1, previous);
        // Integer division truncates toward zero, matching the reference implementation.
        return value + ((previous + previous2) / 2);
    }

    private static long MinThrottle(long value, ParseContext ctx) => value + ctx.MinThrottle;

    /// <summary>Motors 1-3 are stored as deltas against motor 0.</summary>
    private static long Motor0(long value, ParseContext ctx) =>
        value + ctx.GetCurrentValueByName(FrameType.Intra, "motor[0]");

    /// <summary>
    /// Loop iteration counts up by one per logged frame, plus however many frames the logger
    /// dropped in between. The stored value is ignored entirely.
    /// </summary>
    private static long Increment(long value, ParseContext ctx) =>
        1 + ctx.GetPastValue(0) + ctx.CountSkippedFrames();

    private static long HomeCoord0(long value, ParseContext ctx) =>
        ctx.HasGpsHome ? value + ctx.GetGpsHomeValue(0) : 0;

    private static long HomeCoord1(long value, ParseContext ctx) =>
        ctx.HasGpsHome ? value + ctx.GetGpsHomeValue(1) : 0;

    /// <summary>RC channel midpoint.</summary>
    private static long Const1500(long value, ParseContext ctx) => value + 1500;

    /// <summary>Battery voltage is stored relative to the reference taken at power-on.</summary>
    private static long VBatRef(long value, ParseContext ctx) => value + ctx.VBatRef;

    private static long LastMainFrameTime(long value, ParseContext ctx) => value + ctx.GetPastValue(1);

    private static long MinMotor(long value, ParseContext ctx) => value + ctx.MinMotor;
}
