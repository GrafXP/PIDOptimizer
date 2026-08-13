// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

namespace BetaflightBlackbox.Decoding;

/// <summary>Reads one (or, for the grouped "tag" encodings, several) raw values from the stream.</summary>
/// <returns>The number of values written into <paramref name="destination"/>.</returns>
internal delegate int FieldDecoder(ByteStream stream, ParseContext context, Span<long> destination);

/// <summary>Reconstructs an absolute field value from a decoded delta plus parser history.</summary>
internal delegate long FieldPredictor(long value, ParseContext context);

/// <summary>
/// Describes a single field within a frame type. The log's own header declares the name,
/// signedness, predictor and encoding for every field, so a decoder is entirely driven by
/// what it reads out of the file rather than by hard-coded knowledge of firmware versions.
/// </summary>
public sealed class FieldDefinition
{
    internal FieldDefinition(FrameType frameType)
    {
        FrameType = frameType;
    }

    /// <summary>The frame type this field belongs to.</summary>
    public FrameType FrameType { get; }

    /// <summary>Field name as declared in the log header, e.g. <c>gyroADC[0]</c>.</summary>
    public string? Name { get; internal set; }

    /// <summary>Whether the field is declared signed. Informational; decoding is driven by <see cref="EncodingId"/>.</summary>
    public bool IsSigned { get; internal set; }

    /// <summary>Numeric id of the predictor applied to this field.</summary>
    public int PredictorId { get; internal set; } = -1;

    /// <summary>Numeric id of the value encoding used for this field.</summary>
    public int EncodingId { get; internal set; } = -1;

    internal FieldDecoder? Decoder { get; set; }

    internal FieldPredictor? Predictor { get; set; }

    /// <inheritdoc />
    public override string ToString() =>
        $"{FrameType.Marker()} {Name} signed={IsSigned} predictor={PredictorId} encoding={EncodingId}";
}
