// PIDOptimizer.Analysis — GPL-3.0-or-later. See LICENSE.

using System.Numerics;
using MathNet.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace PIDOptimizer.Analysis.Metrics;

/// <summary>
/// Signal-processing helpers shared by the step-response and noise analyses.
/// </summary>
/// <remarks>
/// Transforms use asymmetric scaling — the forward transform is unscaled and the inverse
/// divides by N — matching the convention the reference Python implementations use, so
/// magnitudes are directly comparable with them.
/// </remarks>
internal static class Dsp
{
    private const FourierOptions Scaling = FourierOptions.AsymmetricScaling;

    /// <summary>Smallest power of two greater than or equal to <paramref name="n"/>.</summary>
    public static int NextPowerOfTwo(int n)
    {
        int size = 1;
        while (size < n)
        {
            size <<= 1;
        }

        return size;
    }

    /// <summary>Forward FFT of a real signal, zero-padded to <paramref name="length"/>.</summary>
    public static Complex[] Forward(ReadOnlySpan<double> samples, int length)
    {
        var buffer = new Complex[length];
        for (int i = 0; i < samples.Length && i < length; i++)
        {
            buffer[i] = new Complex(samples[i], 0);
        }

        Fourier.Forward(buffer, Scaling);
        return buffer;
    }

    /// <summary>Inverse FFT, returning the real part.</summary>
    public static double[] InverseReal(Complex[] spectrum)
    {
        Fourier.Inverse(spectrum, Scaling);
        var result = new double[spectrum.Length];
        for (int i = 0; i < spectrum.Length; i++)
        {
            result[i] = spectrum[i].Real;
        }

        return result;
    }

    /// <summary>Frequency in Hz of each FFT bin, following the usual wrap to negative frequencies.</summary>
    public static double[] FftFrequencies(int length, double sampleRateHz)
    {
        var frequencies = new double[length];
        double resolution = sampleRateHz / length;
        for (int i = 0; i < length; i++)
        {
            frequencies[i] = i <= length / 2 ? i * resolution : (i - length) * resolution;
        }

        return frequencies;
    }

    /// <summary>
    /// Tukey (tapered cosine) window. A plain rectangular window would make each segment's
    /// edges look like step discontinuities to the transform; tapering removes that without
    /// throwing away as much of the segment as a full cosine window would.
    /// </summary>
    public static double[] TukeyWindow(int length, double alpha = 0.5)
    {
        var window = new double[length];
        if (length == 1)
        {
            window[0] = 1;
            return window;
        }

        int taper = (int)(alpha * (length - 1) / 2.0);
        for (int i = 0; i < length; i++)
        {
            if (i < taper)
            {
                window[i] = 0.5 * (1 + Math.Cos(Math.PI * ((2.0 * i / (alpha * (length - 1))) - 1)));
            }
            else if (i > length - 1 - taper)
            {
                double x = (2.0 * (length - 1 - i) / (alpha * (length - 1))) - 1;
                window[i] = 0.5 * (1 + Math.Cos(Math.PI * x));
            }
            else
            {
                window[i] = 1;
            }
        }

        return window;
    }

    /// <summary>Hann window, used for spectral estimation.</summary>
    public static double[] HannWindow(int length)
    {
        var window = new double[length];
        for (int i = 0; i < length; i++)
        {
            window[i] = 0.5 * (1 - Math.Cos(2 * Math.PI * i / (length - 1)));
        }

        return window;
    }

    /// <summary>
    /// Frequency-dependent signal-to-noise weighting for Wiener deconvolution: high below
    /// <paramref name="cutoffHz"/> and falling smoothly to zero above it.
    /// </summary>
    /// <remarks>
    /// Deconvolution divides by the input spectrum, which explodes wherever the pilot put no
    /// energy — mostly the high frequencies. This weighting is what keeps that division from
    /// amplifying noise into a meaningless result. The transition is a smooth error function
    /// rather than a hard edge, which would ring in the time domain.
    /// </remarks>
    public static double[] WienerNoiseWeighting(double[] frequencies, double cutoffHz, double amplitude = 10.0)
    {
        double sigma = cutoffHz / 6.0;
        var weighting = new double[frequencies.Length];
        for (int i = 0; i < frequencies.Length; i++)
        {
            double f = Math.Abs(frequencies[i]);
            double blend = 0.5 * (1 + SpecialFunctions.Erf((f - cutoffHz) / (sigma * Math.Sqrt(2))));
            weighting[i] = amplitude * (1 - blend);
        }

        return weighting;
    }

    /// <summary>Root mean square of a span.</summary>
    public static double Rms(ReadOnlySpan<double> values)
    {
        if (values.Length == 0)
        {
            return 0;
        }

        double sum = 0;
        foreach (double v in values)
        {
            sum += v * v;
        }

        return Math.Sqrt(sum / values.Length);
    }

    /// <summary>Arithmetic mean of a span.</summary>
    public static double Mean(ReadOnlySpan<double> values)
    {
        if (values.Length == 0)
        {
            return 0;
        }

        double sum = 0;
        foreach (double v in values)
        {
            sum += v;
        }

        return sum / values.Length;
    }
}
