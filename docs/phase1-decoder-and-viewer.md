# PID Optimizer — Phase 1: Blackbox Decoder Library + Analysis Viewer

## Context

Greenfield project. Goal is a PID tuning tool for Betaflight FPV quads that reads blackbox
logs, analyses flight behaviour, and eventually recommends PID/filter changes. `TestData/`
holds five real logs from a Betaflight 4.5.1 quad ("Cine1", SPEEDYBEEF405AIO, 4S).

This phase delivers the **decoder library + log loading + a practical analysis viewer**.
Analysis and optimization are deferred to a follow-up discussion.

The decoder ships as a **standalone, publishable NuGet package** (`BetaflightBlackbox`) —
there is currently no C# blackbox parser in existence, so this fills a real gap.

### Research findings (validated against the actual TestData files)

**No C# blackbox parser exists** — not on NuGet, not on GitHub. The ecosystem is C
(`blackbox_decode`), Rust (`bbl_parser`), Python (`orangebox`), JS (Blackbox Explorer).

Python `orangebox` 0.5.0 is installed in `.venv/` and decodes all five files correctly.
It is the **port source and the test oracle**. Measured ground truth:

| File | Sessions | Frames per session | Notes |
|---|---|---|---|
| btfl_001.bbl | 3 | 6557 / 16369 / 9716 | clean |
| btfl_002.bbl | 2 | 14849 / 17605 | clean |
| btfl_003.bbl | 2 | 26968 / 7969 | clean |
| btfl_004.bbl | 1 | 152416 | **truncated tail** |
| btfl_all.bbl | 8 | concatenation of the above | multi-session |

Verified by decoding, not assumed:
- Sample rate **1008 Hz**, median dt 0.992 ms, max gap 1.2 ms — no dropouts.
- `gyro_scale` = `0x3F800000` = **1.0f**: BF 4.x logs gyro **already in deg/s**. Confirmed
  empirically — gyro/setpoint correlation 1.00, gain 1.01 on all three axes. No conversion
  needed; getting this wrong is a classic source of bogus analysis.
- 47 fields incl. `gyroUnfilt` (pre-filter gyro, needed for filter/noise analysis) and
  `eRPM` (bidirectional DShot; `RPM = eRPM * 100 / (poles/2)`, poles=14 → max 43.5k RPM).
- Motors 158–2047, matching the `motorOutput` header.
- `btfl_004.bbl` ends mid-frame. orangebox **crashes** on it (`TypeError` on a `None` byte)
  after recovering 152416 frames = 151.2 s of a 151.2 s flight — only the truncated tail is
  lost. **Our port fixes this**: partial decode + diagnostic instead of an exception.
- Frame row 0 has empty S-frame (slow) fields — no S-frame seen yet. Needs back-fill,
  not a parse error.

Encodings present: 0, 1, 3, 6, 7, 8, 9. orangebox leaves `TAG8_4S16_v1` (Data version < 2)
and encoding 10 `TAG2_3SVARIABLE` as stubs; both are absent from these logs. Port will
implement 10 and raise a clear `UnsupportedEncodingException` for v1.

## Licensing (decided)

The library is a **direct port of orangebox**, so it is a derivative work and is licensed
**GPL-3.0-or-later**, matching upstream (orangebox is "version 3, or at your option any
later version"). This is deliberate and removes all ambiguity.

- `LICENSE` — full GPL-3.0 text.
- `NOTICE` + README credit: C# port of [orangebox](https://github.com/atomgomba/orangebox)
  by Károly Kiripolszky, GPLv3. Per-file headers retain the derivation notice.
- `<PackageLicenseExpression>GPL-3.0-or-later</PackageLicenseExpression>`, repo URL set so
  GPL source-availability is satisfied by the public repo.
- **Consequence:** `PIDOptimizer.App` links this library, so the whole application is
  GPLv3. Consistent with the ecosystem (Betaflight is GPLv3), but it rules out a
  closed-source app later without relicensing.

## Stack

- **.NET 10** (SDK 10.0.203 present). Library targets `net10.0` only; app `net10.0-windows`.
- **ScottPlot 5.1.59** (`ScottPlot.WPF`) — `SignalXY` is built for ascending-X data and
  renders millions of points interactively. Decoder emits `double[]` per field, feeding
  `SignalXY` with no copy.
- **CommunityToolkit.Mvvm** — source-generated observables/commands. No heavy framework.
- **xUnit** for decoder tests.

## Structure

```
PIDOptimizer.sln
src/BetaflightBlackbox/          ← publishable NuGet package, net10.0, zero dependencies
  Decoding/
    FrameType.cs            I P S G H E
    FieldDefinition.cs      name, signed, predictor id, encoding id
    Decoders.cs             SignedVB, UnsignedVB, Neg14Bit, Tag8_8Svb, Tag2_3S32,
                            Tag8_4S16V2, Tag2_3SVariable, Null
    Predictors.cs           None, Previous, StraightLine, Average2, MinThrottle, Motor0,
                            Increment, HomeCoord0/1, Const1500, VBatRef,
                            LastMainFrameTime, MinMotor
    ParseContext.cs         3-deep frame history, skipped-frame counting for Increment
    ByteStream.cs           span reader; TryReadByte gives clean EOF instead of throwing
  BlackboxFile.cs           opens a file, locates sessions by repeats of the first header
                            line (this is what yields 8 sessions in btfl_all.bbl)
  BlackboxSession.cs        headers + Decode()
  BlackboxHeaders.cs        raw kv map + typed accessors (PIDs, rates, filters,
                            motorOutput, vbatref, minthrottle, looptime, motor_poles)
  FlightLog.cs              double[] per field (column-major) + double[] TimeSeconds,
                            name→index lookup, headers, diagnostics
  ParseDiagnostics.cs       frames decoded/skipped/invalid, Truncated + byte offset
  BetaflightBlackbox.csproj  package metadata, GPL-3.0-or-later, README, symbols
src/PIDOptimizer.App/            net10.0-windows, WPF, references the library
  ViewModels/  MainViewModel, SessionViewModel, FieldGroupViewModel
  Views/       MainWindow, MetadataPanel, FieldSelector, PlotStack
  Plotting/    AxisLinker, FieldGroups, SeriesStyles
tests/BetaflightBlackbox.Tests/  xUnit + oracle comparison
tools/oracle/                    Python oracle harness (dev-only, not shipped)
```

### Port notes

- Mirror orangebox's structure (decoder/predictor lookup tables, context object) so
  divergences are easy to localise during differential testing. Idiomatic C# naming,
  `switch` expressions over dictionaries where it is on the hot path.
- **Column-major output.** Decode into `double[fieldCount][frameCount]`. 152k × 47 doubles
  ≈ 57 MB — acceptable, and hands ScottPlot its arrays with no copy or transpose. Two-pass
  (count, then fill) to avoid `List<double>` churn.
- **Truncation is a normal outcome.** `ByteStream.TryReadByte` returns false at EOF; the
  frame loop abandons the partial frame, sets `Truncated`, returns everything decoded.
- **Resync** as upstream: on an unrecognised frame-type byte, rewind to last-good-frame + 1
  and rescan, counting it invalid; validate a frame by checking the next byte is a
  plausible frame type before accepting.
- Parsing runs off the UI thread with `IProgress<T>`. Expect well under a second for 152k
  frames (Python does 24k frames/s), so **no caching layer** is needed.

## Oracle differential-testing workflow

The core dev tool: every C# decode is compared field-by-field, frame-by-frame against
orangebox output.

**`tools/oracle/dump_oracle.py`** — walks `TestData/`, and for each file × session emits:
- `headers.json` — parsed headers with types
- `fields.json` — ordered field names
- `frames.bin.gz` — row-major `int64` little-endian, all fields, all frames
- `meta.json` — frame count, `truncated` flag, orangebox version, source SHA256

Crucially it **catches the truncation exception** and records frames-decoded-so-far, so
`btfl_004` becomes a valid fixture asserting our 152416-frame partial decode.

Two tiers, because full dumps are ~70 MB:

| Tier | Contents | Committed | When |
|---|---|---|---|
| `fixtures/sample/` | first 2000 + last 2000 + every 101st frame, per session | yes (~3 MB gz) | every `dotnet test`, CI |
| `fixtures/full/` | every frame, every field | no (gitignored) | `dotnet test --filter Category=Oracle` |

A committed `manifest.json` of per-session SHA256s makes regenerated full dumps verifiable
against what the sample tier was cut from.

**Commands:**
- `tools/oracle/regen.ps1` — creates/updates `.venv`, regenerates both tiers, updates manifest
- `tools/oracle/verify.ps1` — regen + `dotnet test` including the exhaustive tier

**Diagnostics are the point.** On mismatch the comparer reports session, frame index, field
name, expected vs actual, and the 3 preceding frames of that field — enough to identify
which predictor or encoding is wrong without a debugger. It stops after the first 20
divergences so output stays readable.

Also included: a header-equivalence test (every orangebox header key/value matches ours),
and `tools/BlackboxDiff/` — a tiny console app for interactive one-off comparison during
development.

## Verification

1. `dotnet test` — sample-tier oracle comparison across all 16 sessions, plus session
   counts and per-session frame counts from the table above.
2. `tools/oracle/verify.ps1` — exhaustive tier: all 47 fields × ~250k frames × 16 sessions
   byte-identical to orangebox.
3. Header assertions: `rollPID = [45,80,40]`, `pitchPID = [47,84,46]`, `yawPID = [45,80,0]`,
   `motorOutput = [158,2047]`, `motor_poles = 14`.
4. `btfl_004.bbl` reports `Truncated = true` **and** returns 152416 frames — the case that
   crashes the reference parser.
5. Physical sanity: median dt within 1% of 0.992 ms; per-axis gyro/setpoint correlation
   > 0.9 where |setpoint| > 50 deg/s.
6. `dotnet pack` produces a NuGet package with correct GPL-3.0-or-later metadata; install it
   into a scratch console project and decode a log to confirm the public API is usable.
7. Run the app: open `btfl_all.bbl`, confirm 8 sessions, select the 152 s one, toggle field
   groups, confirm linked zoom and that armed sections line up with motor activity.

## Viewer design

- **Session picker** — `btfl_all.bbl` opens as 8 selectable sessions with duration/frame count.
- **Metadata panel** — firmware, craft, board, per-axis PIDs, rates, filters (D-LPF 75/150,
  dyn notch 100–600 Hz ×1, RPM filter 3 harmonics), looptime, cell count. Exactly the values
  the optimizer will later propose changes to.
- **Stacked plots, linked X axis** — Roll / Pitch / Yaw / Motors on a shared time axis; zoom
  or pan one and the rest follow (`AxisLinker`, propagating limits on `RenderStarting` with a
  reentrancy guard). Linked zoom is what makes a log readable.
- **Field groups, not 47 checkboxes** — presets that map to tuning questions:
  - *Tracking*: `setpoint[n]` vs `gyroADC[n]` — the core PID view
  - *PID terms*: `axisP/I/D/F[n]`
  - *Noise*: `gyroUnfilt[n]` vs `gyroADC[n]` — filter effectiveness
  - *Motors*: `motor[0..3]` with saturation shading at the 2047 rail
  - *RPM*: `eRPM` converted to real RPM
  - *Battery*: `vbatLatest`/`amperageLatest` scaled to V and A
- **Armed-section shading** from `flightModeFlags` + a throttle strip, so the flying parts of
  a 151 s log are findable at a glance.
- **Crosshair readout** of visible series at the cursor time.
- **CSV export** of the visible session/fields — useful for cross-checking Blackbox Explorer.

## Out of scope this phase

Step-response/deconvolution, FFT noise spectra, prop-wash detection, PID recommendation.
The decoder and `FlightLog` model are shaped to serve them next.
