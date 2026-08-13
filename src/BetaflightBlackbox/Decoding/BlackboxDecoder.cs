// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

using System.Globalization;
using System.Text;

namespace BetaflightBlackbox.Decoding;

/// <summary>
/// Walks a session's frame data and reconstructs absolute field values.
/// </summary>
/// <remarks>
/// Frames arrive as a stream of type markers followed by encoded field values. Intra frames
/// carry absolute values; inter frames carry deltas that only make sense against the frames
/// before them. Slow and GPS frames appear at a lower rate and their most recent values are
/// carried forward onto each main frame, which is what makes the output a single rectangular
/// table rather than several interleaved ones.
/// </remarks>
internal sealed class BlackboxDecoder
{
    // Frames whose timestamp or loop counter moves impossibly far are treated as corrupt.
    private const long MaxTimeJump = 10 * 1000000;
    private const long MaxIterationJump = 500 * 10;

    private static readonly byte[] EndOfLogMessage = "End of log"u8.ToArray();

    private readonly Dictionary<FrameType, FieldDefinition[]> _fieldDefs;
    private readonly BlackboxHeaders _headers;
    private readonly ByteStream _stream;
    private readonly ParseContext _context;

    private readonly int _mainFieldCount;
    private readonly int _slowFieldCount;
    private readonly int _gpsExtraFieldCount;
    private readonly int _totalFieldCount;

    public BlackboxDecoder(BlackboxHeaders headers,
                           Dictionary<FrameType, FieldDefinition[]> fieldDefs,
                           string[] fieldNames,
                           byte[] data,
                           int start,
                           int length)
    {
        _headers = headers;
        _fieldDefs = fieldDefs;
        FieldNames = fieldNames;
        _stream = new ByteStream(data, start, length);
        _context = new ParseContext(headers, fieldDefs);

        _mainFieldCount = fieldDefs.TryGetValue(FrameType.Intra, out FieldDefinition[]? intra) ? intra.Length : 0;
        _slowFieldCount = fieldDefs.TryGetValue(FrameType.Slow, out FieldDefinition[]? slow) ? slow.Length : 0;
        _gpsExtraFieldCount = fieldDefs.TryGetValue(FrameType.Gps, out FieldDefinition[]? gps) ? gps.Length - 1 : 0;
        _totalFieldCount = _mainFieldCount + _slowFieldCount + Math.Max(0, _gpsExtraFieldCount);
    }

    public string[] FieldNames { get; }

    public RawFlightData Decode(IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var diagnostics = new ParseDiagnostics();
        var events = new List<LogEvent>();

        int scratchSize = _fieldDefs.Values.Max(d => d.Length);
        long[] scratch = new long[Math.Max(scratchSize, _totalFieldCount)];
        long[] row = new long[_totalFieldCount];

        long[] lastSlow = new long[Math.Max(1, _slowFieldCount)];
        long[] lastGps = new long[Math.Max(1, _gpsExtraFieldCount + 1)];
        bool hasSlow = false;
        bool hasGps = false;

        var output = new GrowableRows(_totalFieldCount, EstimateFrameCount());

        long? lastTime = null;
        long lastIteration = 0;
        int lastFramePosition = 0;
        bool lastFrameWasCorrupt = false;
        bool endOfLog = false;

        int progressStride = Math.Max(1, _stream.Length / 200);
        int nextProgressAt = progressStride;

        try
        {
            while (!_stream.AtEnd && !endOfLog)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (_stream.Position >= nextProgressAt)
                {
                    progress?.Report((double)_stream.Position / _stream.Length);
                    nextProgressAt = _stream.Position + progressStride;
                }

                byte marker = _stream.ReadByte();
                if (!FrameTypeExtensions.TryFromByte(marker, out FrameType frameType))
                {
                    // Lost sync. Rewind to just after the last good frame and rescan from there,
                    // rather than trusting whatever byte happens to come next.
                    if (!lastFrameWasCorrupt)
                    {
                        _stream.Position = lastFramePosition + 1;
                        _context.InvalidFrameCount++;
                    }

                    lastFrameWasCorrupt = true;
                    continue;
                }

                lastFrameWasCorrupt = false;
                lastFramePosition = _stream.Position - 1;

                if (frameType == FrameType.Event)
                {
                    if (!TryParseEvent(events, out bool sawLogEnd))
                    {
                        _context.InvalidFrameCount++;
                    }

                    _context.ReadFrameCount++;
                    if (sawLogEnd)
                    {
                        diagnostics.EndOfLogMarkerFound = true;
                        endOfLog = true;
                    }

                    continue;
                }

                if (!_context.TryGetFieldDefs(frameType, out FieldDefinition[] defs))
                {
                    _context.InvalidFrameCount++;
                    _context.ReadFrameCount++;
                    continue;
                }

                ParseFrame(frameType, defs, scratch);

                switch (frameType)
                {
                    case FrameType.Slow:
                        scratch.AsSpan(0, _slowFieldCount).CopyTo(lastSlow);
                        hasSlow = true;
                        _context.ReadFrameCount++;
                        continue;

                    case FrameType.Gps:
                        scratch.AsSpan(0, _gpsExtraFieldCount + 1).CopyTo(lastGps);
                        hasGps = true;
                        _context.ReadFrameCount++;
                        continue;

                    case FrameType.GpsHome:
                        _context.AddFrame(frameType, scratch, defs.Length);
                        _context.ReadFrameCount++;
                        continue;
                }

                // --- main (intra/inter) frame ---
                long currentTime = ValueByName(frameType, scratch, "time");

                // Retained from the reference implementation. Both halves can never hold at
                // once, so this never rejects anything; kept for behavioural parity.
                if (lastTime is { } previousTime
                    && previousTime >= currentTime
                    && MaxTimeJump < currentTime - previousTime)
                {
                    lastTime = currentTime;
                    _context.ReadFrameCount++;
                    _context.InvalidFrameCount++;
                    continue;
                }

                lastTime = currentTime;

                long currentIteration = ValueByName(frameType, scratch, "loopIteration");
                _context.LastIteration = currentIteration;
                if (lastIteration >= currentIteration && MaxIterationJump < currentIteration + lastIteration)
                {
                    lastIteration = currentIteration;
                    _context.ReadFrameCount++;
                    _context.InvalidFrameCount++;
                    continue;
                }

                lastIteration = currentIteration;

                // A frame is only trusted if the byte after it looks like another frame marker.
                if (_stream.TryPeek(out byte next) && !FrameTypeExtensions.TryFromByte(next, out _))
                {
                    _context.InvalidFrameCount++;
                    continue;
                }

                scratch.AsSpan(0, _mainFieldCount).CopyTo(row);
                AppendCarriedFields(row, lastSlow, hasSlow, lastGps, hasGps);

                _context.ReadFrameCount++;
                _context.AddFrame(frameType, scratch, _mainFieldCount);
                output.Add(row);
            }
        }
        catch (EndOfLogException e)
        {
            // The log stops part-way through a frame: keep everything decoded up to here.
            diagnostics.Truncated = true;
            diagnostics.TruncatedAtOffset = e.Position;
        }

        if (!diagnostics.EndOfLogMarkerFound && !diagnostics.Truncated)
        {
            // Ran out of data without an end-of-log marker; the tail is unreliable.
            diagnostics.Truncated = true;
            diagnostics.TruncatedAtOffset = _stream.Position;
        }

        progress?.Report(1.0);

        diagnostics.FramesDecoded = output.Count;
        diagnostics.FramesRead = _context.ReadFrameCount;
        diagnostics.InvalidFrames = _context.InvalidFrameCount;
        diagnostics.Events = events;

        return new RawFlightData(_headers, FieldNames, output.ToArray(), output.Count, diagnostics);
    }

    /// <summary>
    /// Decodes every field of one frame. Some encodings yield several fields at once, so the
    /// decoder returns how many values it produced and each is run through its own predictor.
    /// </summary>
    private void ParseFrame(FrameType frameType, FieldDefinition[] defs, long[] result)
    {
        _context.BeginFrame(frameType, result);
        Span<long> values = stackalloc long[Decoders.MaxGroupSize];
        int fieldCount = defs.Length;

        while (_context.FieldIndex < fieldCount)
        {
            // Predictors see the frame as it stood before this decode call, so grouped values
            // are all predicted against the same state.
            _context.CurrentFrameLength = _context.FieldIndex;

            int produced = defs[_context.FieldIndex].Decoder!(_stream, _context, values);
            for (int i = 0; i < produced && _context.FieldIndex < fieldCount; i++)
            {
                FieldDefinition def = defs[_context.FieldIndex];
                result[_context.FieldIndex] = def.Predictor!(values[i], _context);
                _context.FieldIndex++;
            }
        }
    }

    /// <summary>
    /// Copies the most recent slow-frame and GPS values onto a main frame. Before the first
    /// such frame arrives there is nothing to carry, so those columns are marked missing
    /// rather than silently zeroed.
    /// </summary>
    private void AppendCarriedFields(long[] row, long[] lastSlow, bool hasSlow, long[] lastGps, bool hasGps)
    {
        int offset = _mainFieldCount;

        if (_slowFieldCount > 0)
        {
            if (hasSlow)
            {
                lastSlow.AsSpan(0, _slowFieldCount).CopyTo(row.AsSpan(offset));
            }
            else
            {
                row.AsSpan(offset, _slowFieldCount).Fill(RawFlightData.MissingValue);
            }

            offset += _slowFieldCount;
        }

        if (_gpsExtraFieldCount > 0)
        {
            if (hasGps)
            {
                // Index 0 is the GPS frame's own timestamp, which the main frame already has.
                lastGps.AsSpan(1, _gpsExtraFieldCount).CopyTo(row.AsSpan(offset));
            }
            else
            {
                row.AsSpan(offset, _gpsExtraFieldCount).Fill(RawFlightData.MissingValue);
            }
        }
    }

    private long ValueByName(FrameType frameType, long[] frame, string name)
    {
        FieldDefinition[] defs = _fieldDefs[frameType];
        for (int i = 0; i < defs.Length; i++)
        {
            if (string.Equals(defs[i].Name, name, StringComparison.Ordinal))
            {
                return frame[i];
            }
        }

        return 0;
    }

    private bool TryParseEvent(List<LogEvent> events, out bool sawLogEnd)
    {
        sawLogEnd = false;
        byte raw = _stream.ReadByte();
        if (!Enum.IsDefined(typeof(LogEventType), (int)raw))
        {
            return false;
        }

        var type = (LogEventType)raw;
        var data = new Dictionary<string, object>(StringComparer.Ordinal);

        switch (type)
        {
            case LogEventType.SyncBeep:
                data["time"] = Decoders.ReadUnsignedVb(_stream);
                break;

            case LogEventType.FlightMode:
                data["newFlags"] = Decoders.ReadUnsignedVb(_stream);
                data["oldFlags"] = Decoders.ReadUnsignedVb(_stream);
                break;

            case LogEventType.InflightAdjustment:
            {
                byte function = _stream.ReadByte();
                // The high bit flags a float payload; the adjustment id is the low 7 bits, so
                // it has to be masked off or every float-valued adjustment reads as id + 128.
                data["function"] = (long)(function & 0x7F);
                data["isFloat"] = (function & 0x80) != 0;
                if ((function & 0x80) != 0)
                {
                    int bits = 0;
                    for (int i = 0; i < 4; i++)
                    {
                        bits |= _stream.ReadByte() << (i * 8);
                    }

                    data["value"] = BitConverter.Int32BitsToSingle(bits);
                }
                else
                {
                    data["value"] = Decoders.ReadSignedVb(_stream);
                }

                break;
            }

            case LogEventType.LoggingResume:
                data["iteration"] = Decoders.ReadUnsignedVb(_stream);
                data["time"] = Decoders.ReadUnsignedVb(_stream);
                break;

            case LogEventType.Disarm:
                data["reason"] = Decoders.ReadUnsignedVb(_stream);
                break;

            case LogEventType.ImuFailure:
                data["code"] = Decoders.ReadUnsignedVb(_stream);
                break;

            case LogEventType.GovernorState:
                data["governor"] = Decoders.ReadUnsignedVb(_stream);
                break;

            case LogEventType.RescueState:
                data["rescue"] = Decoders.ReadUnsignedVb(_stream);
                break;

            case LogEventType.AirborneState:
                data["airborne"] = Decoders.ReadUnsignedVb(_stream);
                break;

            case LogEventType.CustomData:
            {
                int length = _stream.ReadByte();
                var sb = new StringBuilder(length * 2);
                for (int i = 0; i < length; i++)
                {
                    sb.Append(_stream.ReadByte().ToString("X2", CultureInfo.InvariantCulture));
                }

                data["data"] = sb.ToString();
                break;
            }

            case LogEventType.CustomString:
            {
                int length = _stream.ReadByte();
                var sb = new StringBuilder(length);
                for (int i = 0; i < length; i++)
                {
                    sb.Append((char)_stream.ReadByte());
                }

                data["data"] = sb.ToString();
                break;
            }

            case LogEventType.LogEnd:
                if (!_stream.HasSubsequent(EndOfLogMessage))
                {
                    return false;
                }

                sawLogEnd = true;
                break;

            default:
                // Legacy autotune/gtune events carry no payload in this format revision.
                break;
        }

        events.Add(new LogEvent(type, _context.DecodedFrameCount, data));
        return true;
    }

    /// <summary>Rough guess used to size the output buffer; growth handles any error here.</summary>
    private int EstimateFrameCount() => Math.Max(1024, _stream.Length / 24);

    /// <summary>A growable row-major table of decoded values.</summary>
    private sealed class GrowableRows(int fieldCount, int initialRows)
    {
        private long[] _values = new long[(long)fieldCount * initialRows <= Array.MaxLength
            ? fieldCount * initialRows
            : fieldCount];

        public int Count { get; private set; }

        public void Add(long[] row)
        {
            int required = (Count + 1) * fieldCount;
            if (required > _values.Length)
            {
                Array.Resize(ref _values, Math.Max(required, _values.Length * 2));
            }

            row.AsSpan(0, fieldCount).CopyTo(_values.AsSpan(Count * fieldCount));
            Count++;
        }

        public long[] ToArray()
        {
            if (_values.Length != Count * fieldCount)
            {
                Array.Resize(ref _values, Count * fieldCount);
            }

            return _values;
        }
    }
}
