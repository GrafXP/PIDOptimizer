// PIDOptimizer.Analysis — GPL-3.0-or-later. See LICENSE.

using System.Numerics;
using BetaflightBlackbox;

namespace PIDOptimizer.Analysis.Metrics;

/// <summary>A power spectrum, with the RMS in a band recoverable by integrating over it.</summary>
/// <param name="FrequenciesHz">Bin centre frequencies, ascending from 0 to Nyquist.</param>
/// <param name="PowerDensity">One-sided power spectral density, in units²/Hz.</param>
/// <param name="ResolutionHz">Spacing between bins.</param>
public sealed record Spectrum(double[] FrequenciesHz, double[] PowerDensity, double ResolutionHz)
{
    /// <summary>RMS amplitude within a frequency band, in the signal's own units.</summary>
    public double BandRms(double lowHz, double highHz)
    {
        double sum = 0;
        for (int i = 0; i < FrequenciesHz.Length; i++)
        {
            if (FrequenciesHz[i] >= lowHz && FrequenciesHz[i] < highHz)
            {
                sum += PowerDensity[i] * ResolutionHz;
            }
        }

        return Math.Sqrt(Math.Max(0, sum));
    }

    /// <summary>Total RMS across the whole spectrum.</summary>
    public double TotalRms() => BandRms(0, double.MaxValue);
}

/// <summary>A named frequency band and how much energy the signal carries in it.</summary>
/// <param name="Name">What this band represents physically.</param>
/// <param name="LowHz">Lower bound.</param>
/// <param name="HighHz">Upper bound.</param>
/// <param name="Rms">RMS amplitude in the band.</param>
public sealed record NoiseBand(string Name, double LowHz, double HighHz, double Rms);

/// <summary>A distinct peak in a spectrum.</summary>
/// <param name="FrequencyHz">Where the peak is.</param>
/// <param name="Amplitude">RMS amplitude in a narrow window around it.</param>
public sealed record SpectralPeak(double FrequencyHz, double Amplitude);

/// <summary>Noise behaviour of one axis, before and after Betaflight's filters.</summary>
/// <param name="Axis">0 roll, 1 pitch, 2 yaw.</param>
/// <param name="AxisName">Human-readable axis name.</param>
/// <param name="Unfiltered">Spectrum of the raw gyro, when the log recorded it.</param>
/// <param name="Filtered">Spectrum of the gyro the PID controller actually sees.</param>
/// <param name="DTerm">Spectrum of the D term, which is what turns gyro noise into motor heat.</param>
/// <param name="Bands">Energy of the filtered gyro across the named bands.</param>
/// <param name="Peaks">Strongest narrow peaks in the unfiltered gyro.</param>
/// <param name="DTermRms">Overall D-term RMS.</param>
public sealed record AxisNoise(
    int Axis,
    string AxisName,
    Spectrum? Unfiltered,
    Spectrum? Filtered,
    Spectrum? DTerm,
    IReadOnlyList<NoiseBand> Bands,
    IReadOnlyList<SpectralPeak> Peaks,
    double DTermRms)
{
    /// <summary>
    /// How much the filters removed in the motor-noise band, as a ratio. Values near 1 mean the
    /// filters are barely working; very small values mean heavy filtering, which costs latency.
    /// </summary>
    public double? MotorBandAttenuation
    {
        get
        {
            if (Unfiltered is null || Filtered is null)
            {
                return null;
            }

            double raw = Unfiltered.BandRms(NoiseAnalyzer.MotorBandLowHz, NoiseAnalyzer.MotorBandHighHz);
            return raw < 1e-9 ? null : Filtered.BandRms(NoiseAnalyzer.MotorBandLowHz, NoiseAnalyzer.MotorBandHighHz) / raw;
        }
    }
}

/// <summary>
/// Measures where a craft's gyro noise lives, before and after filtering.
/// </summary>
/// <remarks>
/// Noise matters for tuning because it sets the ceiling on D gain: D differentiates the gyro
/// signal, so it amplifies high-frequency noise into motor output, which shows up as heat
/// rather than as control. Separating the spectrum into bands tells you whether a craft is
/// limited by mechanical problems, by motor noise, or not by noise at all.
/// </remarks>
public static class NoiseAnalyzer
{
    /// <summary>Control band — real flight movement lives here, not noise.</summary>
    public const double ControlBandHighHz = 40;

    /// <summary>Frame resonance and prop wash.</summary>
    public const double FrameBandHighHz = 120;

    /// <summary>Motor noise; the band D gain is usually limited by.</summary>
    public const double MotorBandLowHz = 120;

    /// <summary>Upper edge of the motor band.</summary>
    public const double MotorBandHighHz = 400;

    private const int SegmentLength = 1024;

    private static readonly string[] AxisNames = ["Roll", "Pitch", "Yaw"];

    /// <summary>Analyses noise on all three axes.</summary>
    public static IReadOnlyList<AxisNoise> Analyze(FlightLog log)
    {
        var results = new List<AxisNoise>(3);
        for (int axis = 0; axis < 3; axis++)
        {
            results.Add(AnalyzeAxis(log, axis));
        }

        return results;
    }

    /// <summary>Analyses noise on one axis.</summary>
    public static AxisNoise AnalyzeAxis(FlightLog log, int axis)
    {
        string name = AxisNames[axis];
        double sampleRate = log.SampleRateHz;

        Spectrum? unfiltered = TryCompute(log, $"gyroUnfilt[{axis}]", sampleRate);
        Spectrum? filtered = TryCompute(log, $"gyroADC[{axis}]", sampleRate);
        Spectrum? dTerm = TryCompute(log, $"axisD[{axis}]", sampleRate);

        var bands = new List<NoiseBand>();
        if (filtered is not null)
        {
            bands.Add(new NoiseBand("control", 0, ControlBandHighHz,
                filtered.BandRms(0, ControlBandHighHz)));
            bands.Add(new NoiseBand("frame", ControlBandHighHz, FrameBandHighHz,
                filtered.BandRms(ControlBandHighHz, FrameBandHighHz)));
            bands.Add(new NoiseBand("motor", MotorBandLowHz, MotorBandHighHz,
                filtered.BandRms(MotorBandLowHz, MotorBandHighHz)));
            bands.Add(new NoiseBand("high", MotorBandHighHz, sampleRate / 2,
                filtered.BandRms(MotorBandHighHz, sampleRate / 2)));
        }

        IReadOnlyList<SpectralPeak> peaks = unfiltered is not null
            ? FindPeaks(unfiltered, ControlBandHighHz, sampleRate / 2)
            : [];

        double dTermRms = log.TryGetField($"axisD[{axis}]", out double[]? d) ? Dsp.Rms(d) : 0;

        return new AxisNoise(axis, name, unfiltered, filtered, dTerm, bands, peaks, dTermRms);
    }

    private static Spectrum? TryCompute(FlightLog log, string field, double sampleRate) =>
        log.TryGetField(field, out double[]? values) ? ComputeWelch(values, sampleRate) : null;

    /// <summary>
    /// Welch's method: split into overlapping windowed segments and average their periodograms.
    /// A single transform of a whole 150-second flight would be far too noisy to read peaks
    /// from; averaging trades frequency resolution for a stable estimate.
    /// </summary>
    public static Spectrum? ComputeWelch(double[] samples, double sampleRateHz, int segmentLength = SegmentLength)
    {
        if (sampleRateHz <= 0 || samples.Length < segmentLength)
        {
            return null;
        }

        double[] window = Dsp.HannWindow(segmentLength);
        double windowPower = 0;
        foreach (double w in window)
        {
            windowPower += w * w;
        }

        int bins = (segmentLength / 2) + 1;
        var accumulated = new double[bins];
        int segments = 0;
        int stride = segmentLength / 2;
        var segment = new double[segmentLength];

        for (int start = 0; start + segmentLength <= samples.Length; start += stride)
        {
            double mean = Dsp.Mean(samples.AsSpan(start, segmentLength));
            for (int i = 0; i < segmentLength; i++)
            {
                // Removing the mean stops a constant offset from dominating the lowest bin.
                segment[i] = (samples[start + i] - mean) * window[i];
            }

            Complex[] spectrum = Dsp.Forward(segment, segmentLength);
            for (int k = 0; k < bins; k++)
            {
                double magnitudeSquared = (spectrum[k] * Complex.Conjugate(spectrum[k])).Real;
                // One-sided density: interior bins carry the energy of their mirror twin too.
                double scale = k is 0 || k == bins - 1 ? 1.0 : 2.0;
                accumulated[k] += scale * magnitudeSquared / (sampleRateHz * windowPower);
            }

            segments++;
        }

        if (segments == 0)
        {
            return null;
        }

        double resolution = sampleRateHz / segmentLength;
        var frequencies = new double[bins];
        for (int k = 0; k < bins; k++)
        {
            frequencies[k] = k * resolution;
            accumulated[k] /= segments;
        }

        return new Spectrum(frequencies, accumulated, resolution);
    }

    /// <summary>
    /// Finds the strongest narrow peaks above the control band. These identify what the noise
    /// actually is — a peak that tracks motor RPM is motor noise the RPM filter should be
    /// catching, while a fixed-frequency peak usually means a mechanical resonance.
    /// </summary>
    public static IReadOnlyList<SpectralPeak> FindPeaks(Spectrum spectrum, double lowHz, double highHz,
                                                        int maxPeaks = 4)
    {
        var candidates = new List<SpectralPeak>();

        for (int i = 1; i < spectrum.PowerDensity.Length - 1; i++)
        {
            double f = spectrum.FrequenciesHz[i];
            if (f < lowHz || f >= highHz)
            {
                continue;
            }

            double value = spectrum.PowerDensity[i];
            if (value > spectrum.PowerDensity[i - 1] && value > spectrum.PowerDensity[i + 1])
            {
                double amplitude = spectrum.BandRms(f - (spectrum.ResolutionHz * 2), f + (spectrum.ResolutionHz * 2));
                candidates.Add(new SpectralPeak(f, amplitude));
            }
        }

        return [.. candidates
            .OrderByDescending(p => p.Amplitude)
            .Take(maxPeaks)
            .OrderBy(p => p.FrequencyHz)];
    }
}
