// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

namespace BetaflightBlackbox.Decoding;

/// <summary>
/// Mutable state threaded through decoding of a single session. Predictors reconstruct
/// absolute values from deltas against earlier frames, so the parser has to keep a short
/// history and the partially-built current frame available to them.
/// </summary>
internal sealed class ParseContext
{
    private readonly Dictionary<FrameType, FieldDefinition[]> _fieldDefs;
    private readonly Dictionary<FrameType, Dictionary<string, int>> _nameToIndex = new();

    // Three frames of history: the current one is compared against the previous two.
    private long[] _past0 = [];
    private long[] _past1 = [];
    private long[] _past2 = [];
    private int _past0Length;
    private int _past1Length;
    private int _past2Length;

    public ParseContext(BlackboxHeaders headers, Dictionary<FrameType, FieldDefinition[]> fieldDefs)
    {
        Headers = headers;
        _fieldDefs = fieldDefs;

        foreach ((FrameType frameType, FieldDefinition[] defs) in fieldDefs)
        {
            var map = new Dictionary<string, int>(defs.Length, StringComparer.Ordinal);
            for (int i = 0; i < defs.Length; i++)
            {
                if (defs[i].Name is { } name)
                {
                    map[name] = i;
                }
            }

            _nameToIndex[frameType] = map;
        }

        MinThrottle = headers.GetInt32("minthrottle", 0);
        VBatRef = headers.GetInt32("vbatref", 0);
        long[] motorOutput = headers.GetInt32Array("motorOutput");
        MinMotor = motorOutput.Length > 0 ? motorOutput[0] : 0;

        IInterval = Math.Max(1, headers.GetInt32("I interval", 1));
        (PIntervalNumerator, PIntervalDenominator) = headers.GetPInterval();
    }

    public BlackboxHeaders Headers { get; }

    /// <summary>Frame type currently being decoded.</summary>
    public FrameType FrameType { get; set; }

    /// <summary>Index of the field currently being decoded, within the current frame type.</summary>
    public int FieldIndex { get; set; }

    public FieldDefinition[] CurrentFieldDefs { get; private set; } = [];

    public int CurrentFieldDefCount { get; private set; }

    /// <summary>The frame being assembled. Predictors may read fields already written to it.</summary>
    public long[] CurrentFrame { get; private set; } = [];

    /// <summary>
    /// How much of <see cref="CurrentFrame"/> is visible to predictors. This deliberately
    /// lags the write position: values decoded together as one group are all predicted
    /// against the state from before the group started.
    /// </summary>
    public int CurrentFrameLength { get; set; }

    public long[] LastGpsHomeFrame { get; private set; } = [];

    public int LastGpsHomeLength { get; private set; }

    public long LastIteration { get; set; } = -1;

    public int MinThrottle { get; }

    public int VBatRef { get; }

    public long MinMotor { get; }

    public int IInterval { get; }

    public int PIntervalNumerator { get; }

    public int PIntervalDenominator { get; }

    public int DecodedFrameCount { get; set; }

    public int ReadFrameCount { get; set; }

    public int InvalidFrameCount { get; set; }

    public bool TryGetFieldDefs(FrameType frameType, out FieldDefinition[] defs) =>
        _fieldDefs.TryGetValue(frameType, out defs!);

    public void BeginFrame(FrameType frameType, long[] buffer)
    {
        FrameType = frameType;
        CurrentFieldDefs = _fieldDefs[frameType];
        CurrentFieldDefCount = CurrentFieldDefs.Length;
        CurrentFrame = buffer;
        CurrentFrameLength = 0;
        FieldIndex = 0;
    }

    /// <summary>Value of this field in an earlier frame; <paramref name="age"/> 0 is the previous frame.</summary>
    public long GetPastValue(int age, long defaultValue = 0)
    {
        (long[] data, int length) = age switch
        {
            0 => (_past0, _past0Length),
            1 => (_past1, _past1Length),
            _ => (_past2, _past2Length),
        };

        return FieldIndex < length ? data[FieldIndex] : defaultValue;
    }

    /// <summary>Value of a named field in the frame currently being assembled.</summary>
    public long GetCurrentValueByName(FrameType frameType, string fieldName, long defaultValue = 0)
    {
        if (!_nameToIndex.TryGetValue(frameType, out Dictionary<string, int>? map)
            || !map.TryGetValue(fieldName, out int index)
            || index >= CurrentFrameLength)
        {
            return defaultValue;
        }

        return CurrentFrame[index];
    }

    public long GetGpsHomeValue(int index) =>
        index < LastGpsHomeLength ? LastGpsHomeFrame[index] : 0;

    public bool HasGpsHome => LastGpsHomeLength > 0;

    /// <summary>
    /// Files the finished frame into history. Intra frames are key frames, so they reset the
    /// whole history rather than shifting into it.
    /// </summary>
    /// <remarks>
    /// The caller decodes into a reused scratch row, so the values are copied in rather than
    /// retained by reference. For inter frames the buffers are rotated first, which means the
    /// oldest one is recycled and no allocation happens per frame.
    /// </remarks>
    public void AddFrame(FrameType frameType, long[] data, int length)
    {
        if (frameType == FrameType.GpsHome)
        {
            if (LastGpsHomeFrame.Length < length)
            {
                LastGpsHomeFrame = new long[length];
            }

            data.AsSpan(0, length).CopyTo(LastGpsHomeFrame);
            LastGpsHomeLength = length;
            DecodedFrameCount++;
            return;
        }

        EnsureHistoryCapacity(length);

        if (frameType == FrameType.Intra)
        {
            ReadOnlySpan<long> source = data.AsSpan(0, length);
            source.CopyTo(_past0);
            source.CopyTo(_past1);
            source.CopyTo(_past2);
            _past0Length = _past1Length = _past2Length = length;
        }
        else
        {
            // Rotate, recycling the oldest buffer as the new most-recent frame.
            (_past0, _past1, _past2) = (_past2, _past0, _past1);
            _past2Length = _past1Length;
            _past1Length = _past0Length;
            data.AsSpan(0, length).CopyTo(_past0);
            _past0Length = length;
        }

        DecodedFrameCount++;
    }

    private void EnsureHistoryCapacity(int length)
    {
        if (_past0.Length >= length)
        {
            return;
        }

        _past0 = new long[length];
        _past1 = new long[length];
        _past2 = new long[length];
        _past0Length = _past1Length = _past2Length = 0;
    }

    /// <summary>
    /// How many logged frames were dropped between the last frame and this one. The logger
    /// skips frames under load, and the loop-iteration predictor has to account for them.
    /// </summary>
    public long CountSkippedFrames()
    {
        if (LastIteration == -1)
        {
            return 0;
        }

        long index = LastIteration + 1;
        while (!ShouldHaveFrameAt(index))
        {
            index++;
        }

        return index - LastIteration - 1;
    }

    private bool ShouldHaveFrameAt(long index) =>
        (index % IInterval + PIntervalNumerator - 1) % PIntervalDenominator < PIntervalNumerator;
}
