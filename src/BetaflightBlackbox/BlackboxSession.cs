// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

using BetaflightBlackbox.Decoding;

namespace BetaflightBlackbox;

/// <summary>
/// One recorded flight within a <see cref="BlackboxFile"/>.
/// </summary>
/// <remarks>
/// Headers are read when the file is opened, so a session's configuration can be inspected
/// cheaply; the frame data is only decoded when <see cref="Decode"/> is called.
/// </remarks>
public sealed class BlackboxSession
{
    private readonly byte[] _data;
    private readonly int _frameDataStart;
    private readonly int _frameDataLength;
    private readonly Dictionary<FrameType, FieldDefinition[]> _fieldDefs;
    private readonly string[] _fieldNames;

    internal BlackboxSession(BlackboxFile file, byte[] data, int index, int start, int end)
    {
        File = file;
        Index = index;
        _data = data;

        Headers = new BlackboxHeaders();
        int headerLength = BlackboxFile.ParseHeaders(data, start, end, Headers);

        _frameDataStart = start + headerLength;
        _frameDataLength = end - _frameDataStart;

        _fieldDefs = BuildFieldDefinitions(Headers);
        _fieldNames = BuildFieldNames(_fieldDefs);
    }

    /// <summary>The file this session belongs to.</summary>
    public BlackboxFile File { get; }

    /// <summary>1-based position of this session within the file.</summary>
    public int Index { get; }

    /// <summary>Header values, including the craft's tuning configuration.</summary>
    public BlackboxHeaders Headers { get; }

    /// <summary>Field names this session will produce, in column order.</summary>
    public IReadOnlyList<string> FieldNames => _fieldNames;

    /// <summary>Size of the session's encoded frame data in bytes.</summary>
    public int FrameDataLength => _frameDataLength;

    /// <summary>True when the header declared a usable field layout.</summary>
    public bool IsDecodable => _fieldDefs.ContainsKey(FrameType.Intra) && _fieldNames.Length > 0;

    /// <summary>Decodes the session into columns ready for analysis and plotting.</summary>
    /// <param name="progress">Optional progress in the range 0 to 1.</param>
    /// <param name="cancellationToken">Cancels a long decode.</param>
    public FlightLog Decode(IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        new(DecodeRaw(progress, cancellationToken));

    /// <summary>Decodes the session to exact integer values, without conversion or a time axis.</summary>
    /// <param name="progress">Optional progress in the range 0 to 1.</param>
    /// <param name="cancellationToken">Cancels a long decode.</param>
    /// <exception cref="InvalidLogException">The session header declared no field layout.</exception>
    public RawFlightData DecodeRaw(IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!IsDecodable)
        {
            throw new InvalidLogException(
                $"Session {Index} of '{File.Path}' has no usable field definitions in its header.");
        }

        var decoder = new BlackboxDecoder(Headers, _fieldDefs, _fieldNames, _data, _frameDataStart, _frameDataLength);
        return decoder.Decode(progress, cancellationToken);
    }

    /// <inheritdoc />
    public override string ToString() =>
        $"session {Index}: {Headers.CraftName} {Headers.FirmwareRevision} ({_frameDataLength:N0} bytes)";

    /// <summary>
    /// Builds the per-frame-type field layout from the header. The log describes its own
    /// format — names, signedness, predictor and encoding per field — so nothing here is
    /// specific to a firmware version.
    /// </summary>
    private static Dictionary<FrameType, FieldDefinition[]> BuildFieldDefinitions(BlackboxHeaders headers)
    {
        var result = new Dictionary<FrameType, FieldDefinition[]>();
        int dataVersion = headers.DataVersion;

        foreach (FrameType frameType in Enum.GetValues<FrameType>())
        {
            char marker = frameType.Marker();
            string[] names = ReadList(headers, $"Field {marker} name");
            string[] signed = ReadList(headers, $"Field {marker} signed");
            string[] predictors = ReadList(headers, $"Field {marker} predictor");
            string[] encodings = ReadList(headers, $"Field {marker} encoding");

            int count = Math.Max(names.Length, Math.Max(predictors.Length, encodings.Length));
            if (count == 0)
            {
                continue;
            }

            var defs = new FieldDefinition[count];
            for (int i = 0; i < count; i++)
            {
                var def = new FieldDefinition(frameType)
                {
                    Name = i < names.Length ? names[i] : null,
                    IsSigned = i < signed.Length && int.TryParse(signed[i], out int s) && s != 0,
                };

                if (i < predictors.Length && int.TryParse(predictors[i], out int predictorId))
                {
                    // The header reuses predictor id 7 for both GPS home coordinates; the
                    // second one needs a distinct predictor to pick the right home value.
                    if (predictorId == 7 && def.Name == "GPS_coord[1]")
                    {
                        predictorId = Predictors.HomeCoord1Id;
                    }

                    def.PredictorId = predictorId;
                    def.Predictor = Predictors.Resolve(predictorId);
                }

                if (i < encodings.Length && int.TryParse(encodings[i], out int encodingId))
                {
                    def.EncodingId = encodingId;
                    def.Decoder = Decoders.Resolve(encodingId, dataVersion);
                }

                defs[i] = def;
            }

            result[frameType] = defs;
        }

        // Inter frames reuse the intra frame's field names; the header does not repeat them.
        if (result.TryGetValue(FrameType.Inter, out FieldDefinition[]? inter)
            && result.TryGetValue(FrameType.Intra, out FieldDefinition[]? intra))
        {
            for (int i = 0; i < inter.Length && i < intra.Length; i++)
            {
                inter[i].Name = intra[i].Name;
            }
        }

        return result;
    }

    /// <summary>
    /// The column layout of a decoded frame: the main frame's fields, then the slow-frame and
    /// GPS fields that get carried forward onto every frame.
    /// </summary>
    private static string[] BuildFieldNames(Dictionary<FrameType, FieldDefinition[]> fieldDefs)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (FrameType frameType in (ReadOnlySpan<FrameType>)[FrameType.Intra, FrameType.Slow, FrameType.Gps])
        {
            if (!fieldDefs.TryGetValue(frameType, out FieldDefinition[]? defs))
            {
                continue;
            }

            foreach (FieldDefinition def in defs)
            {
                if (def.Name is { Length: > 0 } name && seen.Add(name))
                {
                    names.Add(name);
                }
            }
        }

        return [.. names];
    }

    /// <summary>Reads a comma-separated header as strings, tolerating single-valued entries.</summary>
    private static string[] ReadList(BlackboxHeaders headers, string key) =>
        headers.Get(key) switch
        {
            object?[] items => [.. items.Select(v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "")],
            null => [],
            var single => [Convert.ToString(single, System.Globalization.CultureInfo.InvariantCulture) ?? ""],
        };
}
