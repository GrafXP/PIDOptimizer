// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace BetaflightBlackbox;

/// <summary>
/// The <c>H </c> key/value lines at the start of a log session. These carry both the field
/// layout the decoder needs and the craft's entire tuning configuration — PIDs, rates,
/// filters, rc settings — as it was at the moment of the flight.
/// </summary>
/// <remarks>
/// Values are stored as <see cref="long"/>, <see cref="double"/>, <see cref="string"/>, or an
/// array of those, following the same "try integer, then float, then leave as text" rule the
/// reference implementation uses. Hex values (<c>0x...</c>) are parsed as integers.
/// </remarks>
public sealed class BlackboxHeaders
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

    /// <summary>All parsed header entries, in the order they appeared in the file.</summary>
    public IReadOnlyDictionary<string, object?> Values => _values;

    internal void Set(string key, object? value) => _values[key] = value;

    internal bool ContainsFieldDefinitions =>
        _values.Keys.Any(k => k.StartsWith("Field ", StringComparison.Ordinal));

    /// <summary>Parses one raw header line, returning false if it is not a well-formed <c>H key:value</c> line.</summary>
    internal bool ParseLine(string line)
    {
        if (line.Length == 0 || line[0] != 'H')
        {
            return false;
        }

        // Strip the leading "H " marker only (a value may legitimately contain "H ").
        int marker = line.IndexOf("H ", StringComparison.Ordinal);
        string body = marker >= 0 ? line.Remove(marker, 2) : line;

        int separator = body.IndexOf(':');
        if (separator < 0)
        {
            return false;
        }

        string key = body[..separator].Trim();
        string value = body[(separator + 1)..];

        if (value.Contains(','))
        {
            string[] parts = value.Split(',');
            var items = new object?[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                items[i] = Coerce(parts[i].Trim());
            }

            _values[key] = items;
        }
        else
        {
            _values[key] = Coerce(value.Trim());
        }

        return true;
    }

    /// <summary>Integer first, then floating point, otherwise keep it as text.</summary>
    private static object? Coerce(string text)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hex))
        {
            return hex;
        }

        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer))
        {
            return integer;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double real))
        {
            return real;
        }

        return text;
    }

    // ---- generic access ---------------------------------------------------------------

    /// <summary>True when the header is present.</summary>
    public bool Contains(string key) => _values.ContainsKey(key);

    /// <summary>Gets a header value, or null when absent.</summary>
    public object? Get(string key) => _values.GetValueOrDefault(key);

    /// <summary>Gets a header as text, or <paramref name="fallback"/> when absent.</summary>
    [return: NotNullIfNotNull(nameof(fallback))]
    public string? GetString(string key, string? fallback = null) =>
        _values.TryGetValue(key, out object? value) && value is not null
            ? value as string ?? Convert.ToString(value, CultureInfo.InvariantCulture)
            : fallback;

    /// <summary>Gets a header as an integer, or <paramref name="fallback"/> when absent or non-numeric.</summary>
    public int GetInt32(string key, int fallback = 0) => (int)GetInt64(key, fallback);

    /// <summary>Gets a header as a 64-bit integer, or <paramref name="fallback"/> when absent or non-numeric.</summary>
    public long GetInt64(string key, long fallback = 0) => _values.GetValueOrDefault(key) switch
    {
        long l => l,
        double d => (long)d,
        _ => fallback,
    };

    /// <summary>
    /// Gets a header as an integer array. Single-valued headers come back as a one-element
    /// array, so callers do not have to care whether the log wrote a list or a scalar.
    /// </summary>
    public long[] GetInt32Array(string key)
    {
        switch (_values.GetValueOrDefault(key))
        {
            case object?[] items:
            {
                var result = new long[items.Length];
                for (int i = 0; i < items.Length; i++)
                {
                    result[i] = items[i] switch
                    {
                        long l => l,
                        double d => (long)d,
                        _ => 0,
                    };
                }

                return result;
            }

            case long single:
                return [single];

            case double d2:
                return [(long)d2];

            default:
                return [];
        }
    }

    /// <summary>
    /// The P-frame interval as a numerator/denominator pair. The header writes either a bare
    /// denominator ("4") or a fraction ("1/4"). A missing or zero denominator would make the
    /// skipped-frame maths divide by zero, so it falls back to 1.
    /// </summary>
    internal (int Numerator, int Denominator) GetPInterval()
    {
        object? raw = _values.GetValueOrDefault("P interval");
        if (raw is string text && text.Contains('/'))
        {
            string[] parts = text.Split('/', 2);
            if (int.TryParse(parts[0], out int numerator) && int.TryParse(parts[1], out int denominator))
            {
                return (numerator, Math.Max(1, denominator));
            }
        }

        return (1, Math.Max(1, (int)GetInt64("P interval", 1)));
    }

    // ---- craft configuration ----------------------------------------------------------

    /// <summary>Firmware identification, e.g. <c>Betaflight 4.5.1 (a8c404b64) STM32F405</c>.</summary>
    public string FirmwareRevision => GetString("Firmware revision", "unknown");

    /// <summary>Firmware family, e.g. <c>Cleanflight</c> (Betaflight reports itself this way).</summary>
    public string FirmwareType => GetString("Firmware type", "unknown");

    /// <summary>Craft name set in the configurator.</summary>
    public string CraftName => GetString("Craft name", "");

    /// <summary>Flight controller target/board identification.</summary>
    public string BoardInformation => GetString("Board information", "");

    /// <summary>Blackbox format revision. Version 2 introduced the current TAG8_4S16 packing.</summary>
    public int DataVersion => GetInt32("Data version", 1);

    /// <summary>Roll P, I and D gains.</summary>
    public long[] RollPid => GetInt32Array("rollPID");

    /// <summary>Pitch P, I and D gains.</summary>
    public long[] PitchPid => GetInt32Array("pitchPID");

    /// <summary>Yaw P, I and D gains.</summary>
    public long[] YawPid => GetInt32Array("yawPID");

    /// <summary>Gyro sampling period in microseconds.</summary>
    public int LoopTimeMicroseconds => GetInt32("looptime", 0);

    /// <summary>Divider from gyro rate to PID loop rate.</summary>
    public int PidProcessDenom => GetInt32("pid_process_denom", 1);

    /// <summary>Motor pole count, needed to convert logged eRPM into real RPM.</summary>
    public int MotorPoles => GetInt32("motor_poles", 14);

    /// <summary>Minimum and maximum motor output values used by this log.</summary>
    public (long Min, long Max) MotorOutputRange
    {
        get
        {
            long[] range = GetInt32Array("motorOutput");
            return range.Length >= 2 ? (range[0], range[1]) : (0, 2047);
        }
    }

    /// <summary>
    /// Gyro scale factor. Stored as the bit pattern of a 32-bit float; Betaflight 4.x writes
    /// 1.0 here because it already logs gyro values in degrees per second.
    /// </summary>
    public float GyroScale
    {
        get
        {
            long raw = GetInt64("gyro_scale", 0);
            return raw == 0 ? 1f : BitConverter.Int32BitsToSingle((int)raw);
        }
    }

    /// <summary>True when the log records gyro directly in degrees/second and needs no scaling.</summary>
    public bool GyroIsDegreesPerSecond => Math.Abs(GyroScale - 1f) < 1e-6f;

    /// <summary>Battery reference voltage captured at power-on, in centivolts.</summary>
    public int VBatReference => GetInt32("vbatref", 0);

    /// <summary>Minimum, warning and maximum cell voltages in centivolts.</summary>
    public long[] CellVoltages => GetInt32Array("vbatcellvoltage");

    /// <summary>Best-effort battery cell count, inferred from the reference voltage.</summary>
    public int CellCount
    {
        get
        {
            long[] cells = CellVoltages;
            if (cells.Length < 3 || VBatReference <= 0)
            {
                return 0;
            }

            // vbatref is in the same centivolt units as the per-cell limits.
            int count = (int)Math.Round(VBatReference / (double)cells[2]);
            return Math.Max(1, count);
        }
    }
}
