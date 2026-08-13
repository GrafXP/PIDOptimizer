// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

namespace BetaflightBlackbox;

/// <summary>Kinds of event a log can record between data frames.</summary>
public enum LogEventType
{
    /// <summary>Periodic beeper sync marker.</summary>
    SyncBeep = 0,

    /// <summary>Unused legacy autotune events.</summary>
    AutotuneCycleStart = 10,

    /// <inheritdoc cref="AutotuneCycleStart"/>
    AutotuneCycleResult = 11,

    /// <inheritdoc cref="AutotuneCycleStart"/>
    AutotuneTargets = 12,

    /// <summary>An in-flight adjustment changed a tuning value.</summary>
    InflightAdjustment = 13,

    /// <summary>Logging resumed after a gap.</summary>
    LoggingResume = 14,

    /// <summary>The craft disarmed; the payload carries the reason code.</summary>
    Disarm = 15,

    /// <summary>Unused legacy gtune event.</summary>
    GtuneCycleResult = 20,

    /// <summary>Flight mode flags changed.</summary>
    FlightMode = 30,

    /// <summary>INAV IMU failure.</summary>
    ImuFailure = 40,

    /// <summary>Rotorflight governor state change.</summary>
    GovernorState = 50,

    /// <summary>Rotorflight rescue state change.</summary>
    RescueState = 51,

    /// <summary>Rotorflight airborne state change.</summary>
    AirborneState = 52,

    /// <summary>Arbitrary binary payload.</summary>
    CustomData = 100,

    /// <summary>Arbitrary text payload.</summary>
    CustomString = 101,

    /// <summary>Marks a cleanly closed log.</summary>
    LogEnd = 255,
}

/// <summary>An event recorded between data frames, such as a disarm or a flight-mode change.</summary>
/// <param name="Type">What happened.</param>
/// <param name="FrameIndex">Index of the last decoded data frame before this event.</param>
/// <param name="Data">Event-specific values, keyed by name. Empty for events with no payload.</param>
public sealed record LogEvent(LogEventType Type, int FrameIndex, IReadOnlyDictionary<string, object> Data)
{
    /// <inheritdoc />
    public override string ToString() =>
        Data.Count == 0
            ? $"{Type} @{FrameIndex}"
            : $"{Type} @{FrameIndex} ({string.Join(", ", Data.Select(kv => $"{kv.Key}={kv.Value}"))})";
}
