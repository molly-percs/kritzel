namespace Kritzel.Core.Audio;

/// <summary>A radix-2 Fourier transform of one fixed size, its tables made once.</summary>
public sealed class Fft
{
    private readonly int size;
    private readonly int[] order;
    private readonly float[] cos;
    private readonly float[] sin;

    public Fft(int size)
    {
        if (size < 2 || (size & (size - 1)) != 0) throw new ArgumentOutOfRangeException(nameof(size));
        this.size = size;
        order = new int[size];
        var bits = System.Numerics.BitOperations.Log2((uint)size);
        for (var index = 0; index < size; index++)
        {
            var reversed = 0;
            for (var bit = 0; bit < bits; bit++) if ((index & (1 << bit)) != 0) reversed |= 1 << (bits - 1 - bit);
            order[index] = reversed;
        }
        cos = new float[size / 2];
        sin = new float[size / 2];
        for (var index = 0; index < size / 2; index++)
        {
            cos[index] = (float)Math.Cos(-2 * Math.PI * index / size);
            sin[index] = (float)Math.Sin(-2 * Math.PI * index / size);
        }
    }

    /// <summary>Transforms in place; the inverse is scaled by 1/size, so a round trip returns the input.</summary>
    public void Transform(float[] re, float[] im, bool inverse)
    {
        for (var index = 0; index < size; index++)
        {
            var other = order[index];
            if (other <= index) continue;
            (re[index], re[other]) = (re[other], re[index]);
            (im[index], im[other]) = (im[other], im[index]);
        }
        for (var length = 2; length <= size; length <<= 1)
        {
            var half = length / 2;
            var step = size / length;
            for (var start = 0; start < size; start += length)
            {
                for (int k = 0, t = 0; k < half; k++, t += step)
                {
                    var c = cos[t];
                    var s = inverse ? -sin[t] : sin[t];
                    var a = start + k;
                    var b = a + half;
                    var tr = re[b] * c - im[b] * s;
                    var ti = re[b] * s + im[b] * c;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                }
            }
        }
        if (!inverse) return;
        var scale = 1f / size;
        for (var index = 0; index < size; index++)
        {
            re[index] *= scale;
            im[index] *= scale;
        }
    }
}
