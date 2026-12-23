namespace Kritzel.Core.Audio;

/// <summary>What <see cref="EchoSuppressor"/> found in one stretch of a recording.</summary>
/// <param name="Found">Whether the microphone heard the speakers at all.</param>
/// <param name="Likeness">How alike the two tracks rise and fall, from 0 to 1.</param>
/// <param name="DelayMs">How much later the microphone hears what the speakers play.</param>
public readonly record struct EchoFinding(bool Found, double Likeness, int DelayMs);

/// <summary>
/// Takes out of the microphone what the speakers played. In a call without
/// headphones the microphone hears everybody else a second time, and their
/// words would stand in the transcript as if the person at the computer had
/// said them.
/// </summary>
/// <remarks>
/// A canceller for a live call has to subtract the echo and leave the voice
/// underneath untouched, which the distortion of small speakers and two clocks
/// that drift apart make hard. A transcript only has to know which sounds were
/// echo. So this compares how loud each band is on both sides: where the
/// microphone is about as loud as the speakers' sound arriving there would be,
/// it hears an echo and is turned down, and where it is clearly louder, someone
/// is talking. With headphones the two sides have nothing in common and the
/// microphone is returned as it came, sample for sample.
/// </remarks>
public sealed class EchoSuppressor
{
    public const int SampleRate = 16_000;
    private const int Size = 512;
    private const int Hop = 256;
    private const int Bins = Hop + 1;
    private const int Bands = 24;
    /// <summary>An echo may arrive this many hops late, about a second: Bluetooth speakers take a third of one.</summary>
    private const int LatestHop = 64;
    /// <summary>The two tracks are stamped on their own, so the echo can seem to come slightly early.</summary>
    private const int EarliestHop = -4;
    private const float Silence = 1e-9f;

    private readonly Fft fft = new(Size);
    private readonly float[] window = new float[Size];
    private readonly int[] edges = new int[Bands + 1];
    private readonly float[] re = new float[Size], im = new float[Size];

    /// <summary>The likeness from which on the microphone is taken to hear the speakers.</summary>
    public double Threshold { get; init; } = 0.3;
    /// <summary>How far above the expected echo a sound must be to count as somebody talking.</summary>
    public float Margin { get; init; } = 4;

    public EchoSuppressor()
    {
        for (var index = 0; index < Size; index++) window[index] = (float)Math.Sin(Math.PI * (index + 0.5) / Size);
        // Bands as wide as the ear's, from 150 Hz up to 7 kHz.
        static double Mel(double hertz) => 2595 * Math.Log10(1 + hertz / 700);
        static double Hertz(double mel) => 700 * (Math.Pow(10, mel / 2595) - 1);
        double low = Mel(150), high = Mel(7000);
        for (var band = 0; band <= Bands; band++)
            edges[band] = (int)Math.Round(Hertz(low + (high - low) * band / Bands) * Size / SampleRate);
        for (var band = 1; band <= Bands; band++) edges[band] = Math.Max(edges[band], edges[band - 1] + 1);
    }

    /// <summary>The microphone without the speakers' echo; both sides start at the same moment, at 16 kHz.</summary>
    /// <param name="from">
    /// Where the part to clean begins. What lies before only helps to learn how
    /// the speakers sound at the microphone, and is not returned.
    /// </param>
    public (float[] Microphone, EchoFinding Finding) Clean(float[] microphone, float[] speakers, int from = 0)
    {
        var frames = microphone.Length / Hop + 1;
        var (near, far) = Powers(microphone, speakers, frames);
        var arriving = Reverberate(far, frames);
        var (delay, likeness) = Delay(near, arriving, frames);
        var finding = new EchoFinding(likeness >= Threshold, likeness, delay * Hop * 1000 / SampleRate);
        if (!finding.Found) return (microphone[from..], finding);
        var loudness = Loudness(near, arriving, frames, delay);
        return (Apply(microphone, near, arriving, loudness, frames, delay, from), finding);
    }

    /// <summary>
    /// The power in each band on both sides, one row per hop. The two go through
    /// one transform as its real and imaginary part and are told apart after it.
    /// </summary>
    private (float[] Near, float[] Far) Powers(float[] microphone, float[] speakers, int frames)
    {
        var near = new float[frames * Bands];
        var far = new float[frames * Bands];
        for (var frame = 0; frame < frames; frame++)
        {
            Load(microphone, frame, re);
            Load(speakers, frame, im);
            fft.Transform(re, im, inverse: false);
            for (var band = 0; band < Bands; band++)
            {
                float a = 0, b = 0;
                for (var bin = edges[band]; bin < edges[band + 1]; bin++)
                {
                    var other = Size - bin;
                    float evenRe = re[bin] + re[other], oddIm = im[bin] - im[other], evenIm = im[bin] + im[other], oddRe = re[other] - re[bin];
                    a += evenRe * evenRe + oddIm * oddIm;
                    b += evenIm * evenIm + oddRe * oddRe;
                }
                var scale = 0.25f / ((edges[band + 1] - edges[band]) * Size);
                near[frame * Bands + band] = a * scale;
                far[frame * Bands + band] = b * scale;
            }
        }
        return (near, far);
    }

    private void Load(float[] samples, int frame, float[] into)
    {
        // The frame is centred on its hop, so nothing is lost at either end.
        var start = frame * Hop - Hop;
        for (var index = 0; index < Size; index++)
        {
            var at = start + index;
            into[index] = at >= 0 && at < samples.Length ? samples[at] * window[index] : 0;
        }
    }

    /// <summary>A sound stays in the room for a moment: each row carries some of the one before.</summary>
    private static float[] Reverberate(float[] far, int frames)
    {
        const float decay = 0.6f;
        var result = (float[])far.Clone();
        for (var index = Bands; index < frames * Bands; index++) result[index] = Math.Max(result[index], decay * result[index - Bands]);
        return result;
    }

    /// <summary>
    /// The delay at which the microphone follows the speakers best, and how
    /// well it does: the correlation of the two loudness curves, band by band,
    /// over the moments in which the speakers are playing.
    /// </summary>
    private static (int Hops, double Likeness) Delay(float[] near, float[] arriving, int frames)
    {
        var playing = Playing(arriving, frames);
        if (playing.Count < SampleRate / Hop) return (0, 0);
        var nearLog = Logarithms(near);
        var farLog = Logarithms(arriving);
        var best = (Hops: 0, Likeness: 0.0);
        for (var delay = EarliestHop; delay <= LatestHop; delay++)
        {
            double total = 0;
            for (var band = 0; band < Bands; band++)
            {
                double x = 0, y = 0, xx = 0, yy = 0, xy = 0;
                var count = 0;
                foreach (var frame in playing)
                {
                    var at = frame + delay;
                    if (at < 0 || at >= frames) continue;
                    double a = farLog[frame * Bands + band], b = nearLog[at * Bands + band];
                    x += a; y += b; xx += a * a; yy += b * b; xy += a * b;
                    count++;
                }
                if (count < 2) continue;
                var spread = Math.Sqrt(Math.Max(0, xx - x * x / count) * Math.Max(0, yy - y * y / count));
                if (spread > 1e-6) total += (xy - x * y / count) / spread;
            }
            total /= Bands;
            if (total > best.Likeness) best = (delay, total);
        }
        return best;
    }

    private static float[] Logarithms(float[] powers)
    {
        var result = new float[powers.Length];
        for (var index = 0; index < powers.Length; index++) result[index] = MathF.Log(powers[index] + Silence);
        return result;
    }

    /// <summary>The hops in which the speakers play something, within 35 dB of their loudest.</summary>
    private static List<int> Playing(float[] far, int frames)
    {
        var energy = new float[frames];
        for (var frame = 0; frame < frames; frame++)
            for (var band = 0; band < Bands; band++) energy[frame] += far[frame * Bands + band];
        var limit = Math.Max(energy.Max() * 3e-4f, Silence * Bands * 10);
        return Enumerable.Range(0, frames).Where(frame => energy[frame] > limit).ToList();
    }

    /// <summary>
    /// How loud the speakers arrive at the microphone in each band: the middle
    /// of the ratios seen while they play. Somebody talking over them only
    /// raises the upper half, and does not move the middle much.
    /// </summary>
    private static float[] Loudness(float[] near, float[] arriving, int frames, int delay)
    {
        var playing = Playing(arriving, frames);
        var result = new float[Bands];
        var ratios = new List<float>(playing.Count);
        for (var band = 0; band < Bands; band++)
        {
            var loudest = playing.Max(frame => arriving[frame * Bands + band]);
            ratios.Clear();
            foreach (var frame in playing)
            {
                var at = frame + delay;
                var played = arriving[frame * Bands + band];
                if (at >= 0 && at < frames && played > loudest * 1e-3f && played > Silence) ratios.Add(near[at * Bands + band] / played);
            }
            if (ratios.Count == 0) continue;
            ratios.Sort();
            result[band] = ratios[ratios.Count / 2];
        }
        return result;
    }

    private float[] Apply(float[] microphone, float[] near, float[] arriving, float[] loudness, int frames, int delay, int from)
    {
        var output = new float[microphone.Length - from];
        var gains = new float[Bands];
        for (var frame = from / Hop; frame < frames; frame++)
        {
            float heard = 0, echo = 0;
            for (var band = 0; band < Bands; band++)
            {
                // The echo wanders by a hop or two as the clocks drift, so its
                // neighbours count as well.
                var played = 0f;
                for (var at = Math.Max(0, frame - delay - 2); at <= Math.Min(frames - 1, frame - delay + 2); at++)
                    played = Math.Max(played, arriving[at * Bands + band]);
                var expected = Margin * loudness[band] * played;
                var power = near[frame * Bands + band];
                heard += power;
                echo += Math.Min(power, expected);
                gains[band] = Math.Max(0, 1 - expected / (power + Silence));
            }
            // Nothing clearly louder than the echo in any part of the voice: nobody at the microphone spoke.
            if (echo > 0.7f * heard) continue;
            Load(microphone, frame, re);
            Array.Clear(im);
            fft.Transform(re, im, inverse: false);
            for (var bin = 0; bin < Bins; bin++)
            {
                var gain = bin < edges[0] ? gains[0] : bin >= edges[Bands] ? gains[Bands - 1] : 0;
                if (gain == 0 && bin >= edges[0] && bin < edges[Bands])
                {
                    var band = Array.BinarySearch(edges, bin);
                    gain = gains[band >= 0 ? Math.Min(band, Bands - 1) : ~band - 1];
                }
                // Enough is left of the quieter parts for a voice to sound like one.
                gain = Math.Max(gain, 0.15f);
                re[bin] *= gain;
                im[bin] *= gain;
                if (bin is 0 or Hop) continue;
                re[Size - bin] = re[bin];
                im[Size - bin] = -im[bin];
            }
            fft.Transform(re, im, inverse: true);
            var start = frame * Hop - Hop - from;
            for (var index = 0; index < Size; index++)
            {
                var at = start + index;
                if (at >= 0 && at < output.Length) output[at] += re[index] * window[index];
            }
        }
        return output;
    }
}
