# PID Optimizer

A PID tuning tool for Betaflight FPV quads. Reads blackbox flight logs, shows what the craft
actually did, and — in a later phase — recommends PID and filter changes.

Two parts:

| | |
|---|---|
| **[`BetaflightBlackbox`](src/BetaflightBlackbox/)** | A standalone .NET blackbox log decoder, publishable as a NuGet package. |
| **`PIDOptimizer.App`** | A WPF viewer for reading logs. |

## Status

Phase 1 is complete: log loading, decoding, and an analysis viewer. Step-response analysis,
noise spectra and PID recommendation are the next phase. See [docs/PLAN.md](docs/PLAN.md).

## Getting started

```shell
dotnet build
dotnet run --project src/PIDOptimizer.App -- TestData/btfl_all.bbl
```

The app also accepts a log dropped onto its window, and `--view <name>` to pick a starting
view (`Tracking`, `PID terms`, `Noise`, `Motors`, `Motor RPM`, `Battery`).

## The viewer

- **Sessions.** A flight controller appends each recording to the same flash chip, so one
  downloaded file usually holds several flights. They appear as separate sessions; the
  longest is selected by default.
- **Metadata.** Firmware, PIDs, rates, filters and battery configuration exactly as they
  were during that flight — the settings a tuning change would alter.
- **Linked plots.** Roll, pitch, yaw and a throttle strip share one time axis; zoom or pan
  any of them and the rest follow. Armed sections are shaded.
- **Views** that answer specific tuning questions rather than listing all 47 fields:
  *Tracking* (setpoint vs gyro), *PID terms*, *Noise* (unfiltered vs filtered gyro),
  *Motors* (with the saturation limit marked), *Motor RPM*, *Battery*.
- **CSV export** of the decoded session.

## The decoder

There was no C# blackbox parser before this one — the ecosystem is C, Rust, Python and
JavaScript. `BetaflightBlackbox` is a port of
[orangebox](https://github.com/atomgomba/orangebox) with two practical differences: it
recovers from truncated logs instead of throwing, and it returns columns ready for analysis.

```csharp
BlackboxFile file = BlackboxFile.Open("btfl_all.bbl");
FlightLog log = file.Sessions[0].Decode();
double[] gyroRoll = log["gyroADC[0]"];
```

It decodes about 700k frames/second — a 2.5-minute flight in roughly 0.3 s. See the
[package README](src/BetaflightBlackbox/README.md) for the full API.

## Verifying the decoder

Decoded output is checked against orangebox frame-by-frame and field-by-field. Because both
implementations rebuild absolute values from deltas, one wrong predictor corrupts everything
downstream — so full-output comparison catches errors that spot checks would miss.

```shell
dotnet test                      # sample tier: a deterministic slice of all 16 sessions
./tools/oracle/verify.ps1        # exhaustive tier: every frame of every field
```

The sample fixtures are committed. The exhaustive tier is ~24 MB and is regenerated on
demand by `tools/oracle/regen.ps1`, which sets up a Python virtualenv with orangebox.

`tools/BlackboxDiff` is a small console tool for inspecting a log or diffing a single session
during development:

```shell
dotnet run --project tools/BlackboxDiff -- info  TestData/btfl_004.bbl
dotnet run --project tools/BlackboxDiff -- bench TestData/btfl_all.bbl
```

## Test data

`TestData/` holds five real logs from a Betaflight 4.5.1 quad (4S, SPEEDYBEEF405AIO). Between
them they cover the cases that matter: multiple sessions per file, a concatenation of several
files, and one recording that ends mid-frame after a power cut.

## Licence

GPL-3.0-or-later. The decoder is a port of orangebox, which is GPLv3, so this project inherits
that licence — see [LICENSE](LICENSE) and [NOTICE](NOTICE). This is the same licence Betaflight
itself uses, but it does mean the application cannot be closed-source without relicensing.
