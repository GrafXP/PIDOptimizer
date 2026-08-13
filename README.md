# PID Optimizer

A PID tuning tool for Betaflight FPV quads. Reads blackbox flight logs, shows what the craft
actually did, and — in a later phase — recommends PID and filter changes.

Two parts:

| Project | Purpose |
| --- | --- |
| **[`BetaflightBlackbox`](src/BetaflightBlackbox/)** | A standalone .NET blackbox log decoder, publishable as a NuGet package. |
| **`PIDOptimizer.Analysis`** | Step-response, noise and motor analysis, and the tuning recommendations built on it. |
| **`PIDOptimizer.App`** | A WPF application for reading logs, analysing them, and running the tuning loop. |

## Status

**Phase 1 — complete.** Log loading, bit-exact decoding, and an analysis viewer.
See [docs/phase1-decoder-and-viewer.md](docs/phase1-decoder-and-viewer.md).

**Phase 2 — complete.** Step-response and noise analysis, PID recommendation, and the
fly-and-compare tuning loop.
See [docs/phase2-analysis-and-tuning-loop.md](docs/phase2-analysis-and-tuning-loop.md).

### The tuning loop

Betaflight cannot switch PID *profiles* from a transmitter switch — there is no adjustment
function or mode for it, and the feature request was closed as not planned. So the loop runs
one candidate per arm:

1. The tool analyses a log and proposes three profiles: your current tune as a control, plus a
   softer and a harder bracket around it.
2. You paste the generated CLI into Betaflight.
3. You fly each profile on its own arm, switching by stick command while disarmed. No scripted
   routine — normal flying with a few deliberate maneuvers is enough.
4. Each arm writes its own blackbox session recording the PID values that were active, so the
   tool matches sessions back to candidates automatically and ranks them.

## What it measures

- **Step response**, recovered by Wiener deconvolution of the gyro against the setpoint that
  produced it. This is what makes "just fly normally" work: it aggregates every stick movement
  in the log rather than needing you to fly a scripted routine. Yields delay, rise time,
  overshoot, settling time and how much of the commanded rate the craft actually delivers.
- **Noise**, as a spectrum of the gyro before and after Betaflight's filters, plus the D term.
  Noise is what caps usable D gain, so it decides whether a tune can be sharpened at all.
- **Motors** — saturation, workload and per-motor balance. A craft at its motor limit cannot be
  fixed by tuning, and one motor working much harder than the rest is a mechanical fault.
- **Tracking**, overall and specifically during throttle chops, which separates prop wash from
  general tracking error.

Measurements that could not be made are reported as missing rather than as zero, and a
confidence level says how far the numbers should be trusted.

## Tuning advice

Recommendations are expressed as Betaflight **simplified-tuning slider** changes, not raw PID
numbers: slider changes stay balanced across axes, are bounded by the firmware's own limits,
and are what actually drives the PIDs when simplified tuning is active. The generated CLI ends
with `simplified_tuning apply`, without which the sliders would be stored but the PID values
never recalculated.

The tool never writes to the flight controller. It emits text for you to review and paste.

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
dotnet run --project tools/BlackboxDiff -- info      TestData/btfl_004.bbl
dotnet run --project tools/BlackboxDiff -- bench     TestData/btfl_all.bbl
dotnet run --project tools/BlackboxDiff -- analyze   TestData/btfl_004.bbl
dotnet run --project tools/BlackboxDiff -- recommend TestData/btfl_004.bbl
dotnet run --project tools/BlackboxDiff -- sessions  TestData/btfl_all.bbl
```

## Test data

`TestData/` holds five real logs from a Betaflight 4.5.1 quad (4S, SPEEDYBEEF405AIO). Between
them they cover the cases that matter: multiple sessions per file, a concatenation of several
files, and one recording that ends mid-frame after a power cut.

## Licence

GPL-3.0-or-later. The decoder is a port of orangebox, which is GPLv3, so this project inherits
that licence — see [LICENSE](LICENSE) and [NOTICE](NOTICE). This is the same licence Betaflight
itself uses, but it does mean the application cannot be closed-source without relicensing.
