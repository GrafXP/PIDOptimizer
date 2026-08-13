# BetaflightBlackbox

A .NET decoder for Betaflight / Cleanflight / INAV blackbox flight logs (`.bbl`, `.bfl`, `.txt`).

There was no C# blackbox parser before this one — the ecosystem is C, Rust, Python and
JavaScript — so this fills that gap. It is a port of
[orangebox](https://github.com/atomgomba/orangebox), and its output is verified against that
implementation frame-by-frame and field-by-field.

## Install

```shell
dotnet add package BetaflightBlackbox
```

## Usage

```csharp
using BetaflightBlackbox;

BlackboxFile file = BlackboxFile.Open("btfl_all.bbl");

foreach (BlackboxSession session in file.Sessions)
{
    FlightLog log = session.Decode();

    Console.WriteLine($"{log.FrameCount:N0} frames, {log.DurationSeconds:F1}s @ {log.SampleRateHz:F0} Hz");
    Console.WriteLine($"roll PID {string.Join("/", log.Headers.RollPid)}");

    double[] time      = log.TimeSeconds;
    double[] gyroRoll  = log["gyroADC[0]"];
    double[] setpoint  = log["setpoint[0]"];
}
```

Fields come back as `double[]` columns of equal length, one per logged field, ready to hand
to a plotting or DSP library without copying or transposing.

### Multiple flights per file

A flight controller appends each recording to the same flash chip, so one downloaded file
usually holds several flights. They appear as separate `Sessions`, each with its own headers —
the craft may have been re-tuned between them.

### Truncated logs

Logs frequently end mid-frame, because the flight controller lost power before it finished
writing. Decoding recovers everything up to the cut instead of failing:

```csharp
FlightLog log = session.Decode();
if (log.Diagnostics.Truncated)
{
    Console.WriteLine($"log ends early: {log.Diagnostics.Summary}");
    // ...the frames already decoded are still valid flight data
}
```

### Progress and cancellation

```csharp
var progress = new Progress<double>(fraction => Console.Write($"\r{fraction:P0}"));
FlightLog log = session.Decode(progress, cancellationToken);
```

### Exact integer values

`FlightLog` converts to `double`. For bit-exact values as stored in the log, use
`DecodeRaw()`, which returns row-major `long`s and uses `RawFlightData.MissingValue` for
slow-frame fields recorded before the first slow frame arrived.

## Notes on the data

- **Gyro is already in degrees/second** on Betaflight 4.x. The `gyro_scale` header is the
  float `1.0` there; check `Headers.GyroIsDegreesPerSecond` rather than assuming a scale.
- **eRPM is electrical RPM in hundreds.** Use `log.GetMotorRpm(i)`, which applies the motor
  pole count from the header.
- **`gyroUnfilt` is the pre-filter gyro signal**, present when the log was recorded with
  debug logging enabled. Comparing it against `gyroADC` is how you judge filter behaviour.

## Performance

Around 700k frames/second, so a 150k-frame, 2.5-minute flight decodes in roughly 0.3 s. No
caching layer is needed for interactive use.

## Limitations

- Encoding 10 (`TAG2_3SVARIABLE`) and `TAG8_4S16` version 1 throw
  `UnsupportedEncodingException`. Both are unimplemented upstream and neither appears in
  Betaflight 4.x logs. Please open an issue with a sample log if you hit either.
- GPS frames are decoded, but the sample logs used for verification contain none, so that
  path is less well exercised than the rest.

## Licence

GPL-3.0-or-later, inherited from orangebox, which this is a port of. See `LICENSE` and
`NOTICE`. Note that linking this library makes your program subject to the GPL too.
