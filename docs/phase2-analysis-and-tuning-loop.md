# PID Optimizer — Phase 2: Analysis, Recommendation and the Tuning Loop

## Context

Phase 1 shipped: `BetaflightBlackbox` decodes logs bit-exactly, and the WPF viewer shows what
the craft did. Phase 2 closes the loop that makes this a *tuning* tool rather than a viewer.

The premise, which the research confirmed, is that you cannot reliably derive correct PID
values from a single log. So the tool proposes a small set of **candidates**, you fly them,
and it compares the results. Convergence comes from iteration, not from one clever formula.

### Research findings that constrain the design

**PID profiles cannot be switched from a transmitter switch.** Verified three ways:
`adjustmentFunction_e` has `RATE_PROFILE`/`OSD_PROFILE`/`LED_PROFILE`/`BATTERY_PROFILE` but no
PID profile entry; there is no mode box for it; and [betaflight#13976](https://github.com/betaflight/betaflight/issues/13976)
was closed as not planned. Several blog posts claim otherwise — they are AI-generated and
wrong. ELRS is not the limiting factor; it has channels to spare.

So the loop is **one candidate per arm**, switched by stick command while disarmed. This is
actually the better design: each arm produces its own blackbox session with its own header,
so the PID values that were active are recorded *in the log*. Sessions can be matched back to
candidates automatically, with no labelling discipline required from the pilot.

**The craft is on simplified (slider) tuning** — `simplified_pids_mode = 2` (RPY), all sliders
at 100 except `simplified_gyro_filter_multiplier = 110`. All 13 `simplified_*` values are
recorded in the log header **and** are CLI-settable in 4.5 (they are `PARAM_NAME_*` macros in
`fc/parameter_names.h`, which is why a naive grep of `settings.c` misses them — one search
result claimed they were MSP-only; that is wrong). Bounds are 0–200, filters min 10, default
100, from `config/simplified_tuning.h`.

Recommendations are therefore made in **slider space**, not raw PID numbers: it is coordinated
across axes, bounded, interpretable, and it is how this quad is already tuned. Writing raw PIDs
while slider mode is active would be undone anyway. The emitted CLI must end with
`simplified_tuning apply` — `cli.c` only recomputes PIDs from sliders on that command (or on
`defaults`), not on a bare `set`.

**In-flight adjustments are logged.** Every `adjrange` change emits an `INFLIGHT_ADJUSTMENT`
event carrying the new absolute value (`rc_adjustments.c`), including SELECT-mode ones like
`SIMPLIFIED_MASTER_MULTIPLIER` (100 positions). The decoder already parses these. This makes a
future in-flight sweep possible, and means **headers describe only the log start** — the
analysis must reconstruct a tuning timeline from events rather than trusting headers blindly.

## Approach

Candidates **bracket** the current tune: profile 1 keeps it as a control, profiles 2 and 3 go
softer and harder along whichever axis the analysis identifies as limiting. One battery then
reveals both the direction and the rough magnitude of the improvement.

## Structure

```
src/PIDOptimizer.Analysis/          net10.0; references BetaflightBlackbox + MathNet.Numerics 5.0.0
  Metrics/
    StepResponse.cs        Wiener deconvolution of setpoint->gyro; per-axis response + metrics
    NoiseSpectrum.cs       Welch PSD of gyroUnfilt vs gyroADC and axisD; band RMS; peak finding
    MotorMetrics.cs        saturation %, output RMS (heat proxy), per-motor imbalance
    TrackingMetrics.cs     RMS(gyro-setpoint); prop-wash error during throttle drops
    FlightAnalysis.cs      orchestrates the above into one AnalysisResult
  Tuning/
    TuneState.cs           sliders + raw PIDs + filters read from headers, plus event timeline
    SliderSet.cs           the 13 simplified_* values with 0-200 / min-10 clamping
    CandidateGenerator.cs  diagnosis -> bracketed candidates
    CliScript.cs           emits profile/set/simplified_tuning apply/save
  Comparison/
    ExperimentStore.cs     persists proposals to %APPDATA%/PIDOptimizer so later logs can match
    SessionComparison.cs   matches sessions to candidates by header values; ranks per metric
tests/PIDOptimizer.Analysis.Tests/
src/PIDOptimizer.App/                new Analysis, Recommend and Compare views
```

`BetaflightBlackbox` stays a pure decoder — analysis lives outside it so the package keeps its
single, publishable identity.

### Step response — the core measurement

Ported from the method Plasmatree PID-Analyzer uses, which is why it tolerates unscripted
flying: it aggregates over *every* setpoint movement in the log rather than needing a routine.

1. Window setpoint (input) and gyro (output) into ~2 s segments, 50% overlap, Tukey-windowed.
2. Discard windows without meaningful excitation (peak |setpoint| below ~40 deg/s).
3. Wiener deconvolution per window:
   `resp = Re(IFFT( G·conj(H) / (H·conj(H) + 1/SNR) ))`, with SNR a smoothed low-pass mask —
   plain division amplifies noise catastrophically, hence the regularisation.
4. Cumulative sum gives the step response.
5. Bin windows by input magnitude (small-stick vs large-stick) and average within each bin —
   these behave differently and averaging them together hides the distinction.
6. Extract **delay, rise time (10→90%), overshoot %, settling time, steady-state gain**.

### Diagnosis and candidate generation

Metrics map to a limiting factor, which selects the slider to bracket:

| Observation | Limiting factor | Bracketed slider |
|---|---|---|
| Slow rise, no overshoot, gain < 1 | under-gained | `master_multiplier` |
| Overshoot > ~15%, ringing after step | over-gained or D-starved | `master_multiplier` / `d_gain` |
| High 120–400 Hz gyro + D noise | noise-limited | `dterm_filter_multiplier`, `d_gain` |
| Motor saturation > ~5% | authority-limited | `master_multiplier` (down) |
| Slow settle, steady-state error | I-limited | `i_gain` |
| High error during throttle drops | prop wash | `d_gain`, `i_gain` |

Candidates are always: **control (unchanged) + softer + harder**, one slider at a time, clamped
to the firmware's own bounds. Each carries a plain-language reason and the measurements behind
it, so the recommendation can be judged rather than taken on faith.

Quads with `simplified_pids_mode = 0` fall back to bracketing raw PIDs (`set p_roll` etc.).

### Closing the loop

Proposals are persisted with the analysis that produced them. When a later log is opened, each
session's header slider values are compared against stored candidates and matched
automatically; the comparison view then ranks candidates per metric and names a winner, with
the control as the baseline.

## Safety

These recommendations affect a physical aircraft. Bracket steps stay modest by default
(~±10–12 slider points), every value is clamped to firmware bounds, and the generated CLI is
shown in full for review before you copy it — the tool never writes to the FC. Where the
analysis is low-confidence (little excitation, short log, truncated), it says so and widens
nothing.

## Also fixing

- `MetadataBuilder` reads `d_max`, which is not a header key — the real ones are `d_max_gain`
  and `d_max_advance`, so the panel currently shows "D max —" for a quad that has D max active.
- `BlackboxDecoder.TryParseEvent` stores the adjustment `function` byte with the `0x80`
  float-flag still set; it needs masking to `& 0x7F` before mapping to the adjustment enum.

## Verification

1. **Deconvolution against known truth** — drive a simulated second-order system with a
   recorded setpoint trace, deconvolve, and confirm the recovered rise time / overshoot match
   the system's analytic values. This is the one algorithm that could be confidently wrong
   while looking plausible, so it gets tested against a known answer rather than a golden file.
2. **Noise spectra** — a synthetic signal with injected tones at known frequencies must produce
   peaks at those frequencies; filtered-vs-unfiltered attenuation must be positive across the
   stop band.
3. **Real logs** — all 16 sessions analyse without error; metrics land in physically sensible
   ranges; `btfl_004` (152 s, motors saturating around t=70–100 s) must report non-zero
   saturation, matching what the Motors view already shows.
4. **Candidate generation** — every generated slider value within 0–200 (filters ≥10); control
   candidate byte-identical to the input tune; generated CLI parses as valid Betaflight syntax
   and ends with `simplified_tuning apply` + `save`.
5. **Round trip** — feed the tool a synthetic multi-session file whose headers carry known
   slider sets, and confirm sessions match back to the right candidates.
6. **End to end** — run the app on `btfl_all.bbl`, check the analysis view renders, copy the
   CLI text, and confirm the comparison view ranks the sessions.

## Out of scope

In-flight adjustment sweeps (the `adjrange` + master-multiplier path). The event decoding and
tuning timeline are being built now so that this drops in later without rework.
