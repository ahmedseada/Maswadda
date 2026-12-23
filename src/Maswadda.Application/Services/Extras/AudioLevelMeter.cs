namespace Maswadda.Application.Services.Extras;

/// <summary>One level reading of a block of recorded sound (S-B2 live input meter).</summary>
/// <param name="RmsDbfs">The average level, dBFS (−∞ for silence is reported as <see cref="AudioLevelMeter.FloorDbfs"/>).</param>
/// <param name="PeakDbfs">The largest sample, dBFS.</param>
/// <param name="ClippedSamples">Samples at or within 0.1 dB of full scale (the meter turns red when any).</param>
public sealed record AudioLevelReading(double RmsDbfs, double PeakDbfs, int ClippedSamples)
{
    public bool IsClipping => ClippedSamples > 0;

    /// <summary>The level as a 0–1 bar length over <see cref="AudioLevelMeter.FloorDbfs"/> … 0 dBFS.</summary>
    public double RmsFraction => AudioLevelMeter.ToFraction(RmsDbfs);

    /// <summary>The peak as a 0–1 bar length (a peak-hold tick).</summary>
    public double PeakFraction => AudioLevelMeter.ToFraction(PeakDbfs);
}

/// <summary>
/// Pure level metering for little-endian 16-bit PCM (S-B2): RMS, peak and clipping per block, so the recorder strip can
/// show a live meter whether or not live cleanup is on.
/// </summary>
public static class AudioLevelMeter
{
    /// <summary>The bottom of the meter.</summary>
    public const double FloorDbfs = -60.0;

    private const double ClipThreshold = 32767 * 0.988553; // −0.1 dBFS

    /// <summary>Measures one block of interleaved 16-bit samples (all channels together).</summary>
    public static AudioLevelReading Measure(ReadOnlySpan<byte> pcm16)
    {
        int samples = pcm16.Length / 2;
        if (samples == 0)
        {
            return new AudioLevelReading(FloorDbfs, FloorDbfs, 0);
        }

        double sumSquares = 0;
        int peak = 0;
        int clipped = 0;
        for (int i = 0; i < samples; i++)
        {
            int value = (short)(pcm16[2 * i] | (pcm16[(2 * i) + 1] << 8));
            int magnitude = Math.Abs(value);
            sumSquares += (double)value * value;
            if (magnitude > peak)
            {
                peak = magnitude;
            }

            if (magnitude >= ClipThreshold)
            {
                clipped++;
            }
        }

        double rms = Math.Sqrt(sumSquares / samples) / 32768.0;
        return new AudioLevelReading(ToDbfs(rms), ToDbfs(peak / 32768.0), clipped);
    }

    /// <summary>An amplitude (0–1 of full scale) in dBFS, clamped to <see cref="FloorDbfs"/>.</summary>
    public static double ToDbfs(double amplitude) =>
        amplitude <= 0 ? FloorDbfs : Math.Max(FloorDbfs, Math.Min(0, 20 * Math.Log10(amplitude)));

    /// <summary>A dBFS value as a 0–1 bar length.</summary>
    public static double ToFraction(double dbfs) =>
        Math.Clamp((dbfs - FloorDbfs) / -FloorDbfs, 0, 1);
}
