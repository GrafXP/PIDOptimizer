// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

using System.Diagnostics.CodeAnalysis;

namespace BetaflightBlackbox;

/// <summary>
/// A decoded flight, stored one column per field.
/// </summary>
/// <remarks>
/// Analysis and plotting both want a whole field at a time — every gyro sample, every motor
/// output — so the values are held column-wise as <see cref="double"/> arrays that can be
/// handed straight to a plotting or DSP library without copying or transposing.
/// </remarks>
public sealed class FlightLog
{
    private readonly double[][] _columns;
    private readonly Dictionary<string, int> _fieldIndex;

    internal FlightLog(RawFlightData raw)
    {
        Headers = raw.Headers;
        FieldNames = raw.FieldNames;
        FrameCount = raw.FrameCount;
        Diagnostics = raw.Diagnostics;

        int fieldCount = raw.FieldCount;
        _columns = new double[fieldCount][];
        _fieldIndex = new Dictionary<string, int>(fieldCount, StringComparer.Ordinal);

        for (int f = 0; f < fieldCount; f++)
        {
            _fieldIndex[raw.FieldNames[f]] = f;
            var column = new double[raw.FrameCount];
            for (int i = 0; i < raw.FrameCount; i++)
            {
                long value = raw.Values[(i * fieldCount) + f];
                column[i] = value == RawFlightData.MissingValue ? double.NaN : value;
            }

            BackFillLeadingGaps(column);
            _columns[f] = column;
        }

        TimeSeconds = BuildTimeAxis(raw);
    }

    /// <summary>Header values, including the craft's full tuning configuration.</summary>
    public BlackboxHeaders Headers { get; }

    /// <summary>Field names, in column order.</summary>
    public IReadOnlyList<string> FieldNames { get; }

    /// <summary>Number of samples in every column.</summary>
    public int FrameCount { get; }

    /// <summary>What happened during decoding, including whether the log was truncated.</summary>
    public ParseDiagnostics Diagnostics { get; }

    /// <summary>Time of each sample in seconds, measured from the first frame of the session.</summary>
    public double[] TimeSeconds { get; }

    /// <summary>Length of the session in seconds.</summary>
    public double DurationSeconds => TimeSeconds.Length > 0 ? TimeSeconds[^1] : 0;

    /// <summary>Mean sample rate in Hz.</summary>
    public double SampleRateHz => DurationSeconds > 0 ? (FrameCount - 1) / DurationSeconds : 0;

    /// <summary>All samples of a field, by name. Throws if the field is not present.</summary>
    public double[] this[string fieldName] => _columns[_fieldIndex[fieldName]];

    /// <summary>All samples of a field, by column index.</summary>
    public double[] this[int fieldIndex] => _columns[fieldIndex];

    /// <summary>True when the log contains a field with this name.</summary>
    public bool HasField(string fieldName) => _fieldIndex.ContainsKey(fieldName);

    /// <summary>Gets a field's samples, returning false when the log does not contain it.</summary>
    public bool TryGetField(string fieldName, [NotNullWhen(true)] out double[]? values)
    {
        if (_fieldIndex.TryGetValue(fieldName, out int index))
        {
            values = _columns[index];
            return true;
        }

        values = null;
        return false;
    }

    /// <summary>
    /// Motor RPM derived from logged eRPM, or null when the log has no RPM telemetry.
    /// Bidirectional DShot reports electrical RPM in hundreds; mechanical RPM depends on
    /// the motor's pole count.
    /// </summary>
    public double[]? GetMotorRpm(int motorIndex)
    {
        if (!TryGetField($"eRPM[{motorIndex}]", out double[]? erpm))
        {
            return null;
        }

        double scale = 100.0 / (Headers.MotorPoles / 2.0);
        var rpm = new double[erpm.Length];
        for (int i = 0; i < erpm.Length; i++)
        {
            rpm[i] = erpm[i] * scale;
        }

        return rpm;
    }

    /// <summary>
    /// Leading samples can predate the first slow frame and have no value at all. Rather than
    /// leave NaN holes at the start of a column, extend the first real value backwards.
    /// </summary>
    private static void BackFillLeadingGaps(double[] column)
    {
        int first = 0;
        while (first < column.Length && double.IsNaN(column[first]))
        {
            first++;
        }

        if (first == 0 || first == column.Length)
        {
            return;
        }

        column.AsSpan(0, first).Fill(column[first]);
    }

    private static double[] BuildTimeAxis(RawFlightData raw)
    {
        var time = new double[raw.FrameCount];
        int timeIndex = -1;
        for (int i = 0; i < raw.FieldNames.Count; i++)
        {
            if (raw.FieldNames[i] == "time")
            {
                timeIndex = i;
                break;
            }
        }

        if (timeIndex < 0 || raw.FrameCount == 0)
        {
            return time;
        }

        long origin = raw.Values[timeIndex];
        int fieldCount = raw.FieldCount;
        for (int i = 0; i < raw.FrameCount; i++)
        {
            time[i] = (raw.Values[(i * fieldCount) + timeIndex] - origin) / 1_000_000.0;
        }

        return time;
    }
}
