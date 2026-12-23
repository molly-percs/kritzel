namespace Kritzel.Core.Audio;

/// <summary>
/// The picture of the sound Parakeet reads: 128 bands, a hundred columns a
/// second, computed as NVIDIA's NeMo does it for training. sherpa-onnx does this
/// itself; the NPU's encoder takes the finished picture.
/// </summary>
public sealed class MelSpectrogram
{
    public const int Bands = 128;
    public const int Hop = 160;
    private const int Size = 512;
    private const int WindowLength = 400;
    private const float Preemphasis = 0.97f;

    private readonly Fft fft = new(Size);
    private readonly float[] window = new float[Size];
    /// <summary>For each band the first bin it hears and how much it takes of each bin from there.</summary>
    private readonly (int First, float[] Weights)[] filters = new (int, float[])[Bands];
    private readonly float[] re = new float[Size], im = new float[Size];

    public MelSpectrogram()
    {
        for (var index = 0; index < WindowLength; index++)
            window[(Size - WindowLength) / 2 + index] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * index / (WindowLength - 1)));
        // Slaney's scale: straight up to 1 kHz, logarithmic above.
        const double linear = 200.0 / 3, corner = 1000 / linear;
        var step = Math.Log(6.4) / 27;
        double Mel(double hertz) => hertz < 1000 ? hertz / linear : corner + Math.Log(hertz / 1000) / step;
        double Hertz(double mel) => mel < corner ? mel * linear : 1000 * Math.Exp(step * (mel - corner));
        var top = Mel(8000);
        for (var band = 0; band < Bands; band++)
        {
            double low = Hertz(top * band / (Bands + 1)), middle = Hertz(top * (band + 1) / (Bands + 1)), high = Hertz(top * (band + 2) / (Bands + 1));
            var weights = Enumerable.Range(0, Size / 2 + 1).Select(bin =>
            {
                var hertz = bin * 16000.0 / Size;
                return (float)(Math.Max(0, Math.Min((hertz - low) / (middle - low), (high - hertz) / (high - middle))) * 2 / (high - low));
            }).ToArray();
            var first = Array.FindIndex(weights, weight => weight > 0);
            filters[band] = first < 0 ? (0, []) : (first, weights[first..(Array.FindLastIndex(weights, weight => weight > 0) + 1)]);
        }
    }

    /// <summary>
    /// Fills <paramref name="picture"/>, one row per band and <paramref name="columns"/>
    /// long, from 16 kHz sound. Columns past the end of the sound stay empty.
    /// </summary>
    /// <returns>How many columns hold sound.</returns>
    public int Compute(ReadOnlySpan<float> samples, Span<float> picture, int columns)
    {
        picture.Clear();
        var used = Math.Min(columns, samples.Length / Hop + 1);
        var power = new float[Size / 2 + 1];
        for (var column = 0; column < used; column++)
        {
            var start = column * Hop - Size / 2;
            for (var index = 0; index < Size; index++)
            {
                var at = start + index;
                re[index] = at < 0 || at >= samples.Length ? 0
                    : (at == 0 ? samples[0] : samples[at] - Preemphasis * samples[at - 1]) * window[index];
            }
            Array.Clear(im);
            fft.Transform(re, im, inverse: false);
            for (var bin = 0; bin < power.Length; bin++) power[bin] = re[bin] * re[bin] + im[bin] * im[bin];
            for (var band = 0; band < Bands; band++)
            {
                var (first, weights) = filters[band];
                var sum = 0f;
                for (var index = 0; index < weights.Length; index++) sum += weights[index] * power[first + index];
                picture[band * columns + column] = MathF.Log(sum + 5.9604645e-8f);
            }
        }
        // Every band around its own middle, so loud and quiet recordings look alike.
        var counted = Math.Clamp(samples.Length / Hop, 1, used);
        for (var band = 0; band < Bands; band++)
        {
            var row = picture.Slice(band * columns, columns);
            double mean = 0, spread = 0;
            foreach (var value in row[..counted]) mean += value;
            mean /= counted;
            foreach (var value in row[..counted]) spread += (value - mean) * (value - mean);
            var deviation = Math.Sqrt(spread / Math.Max(1, counted - 1)) + 1e-5;
            for (var column = 0; column < columns; column++) row[column] = column < counted ? (float)((row[column] - mean) / deviation) : 0;
        }
        return counted;
    }
}
