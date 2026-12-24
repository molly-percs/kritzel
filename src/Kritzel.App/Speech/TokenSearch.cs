using Kritzel.Core.Processing;

namespace Kritzel.App.Speech;

/// <summary>
/// Picks the words out of what Parakeet's encoder heard. For one moment after
/// another the joint names the likeliest piece of a word, or none, and how many
/// moments to skip; every piece found changes what the decoder expects next.
/// </summary>
internal static class TokenSearch
{
    /// <summary>The answer that there is nothing to write down, and what the decoder is told before the first word.</summary>
    public const int Blank = 8192;
    private const int FrameMs = 80;
    /// <summary>A model that keeps naming words for one moment is stuck; none says this many at once.</summary>
    private const int MostPerFrame = 10;

    /// <summary>The scores for one moment: every piece of a word, <see cref="Blank"/>, and then how far to go on.</summary>
    public delegate ReadOnlySpan<float> Joint(int frame);

    /// <param name="frames">How many moments of eighty milliseconds there are.</param>
    /// <param name="predict">Tells the decoder the piece just found.</param>
    public static IReadOnlyList<TimedWord> Words(int frames, string[] vocabulary, Action<int> predict, Joint joint)
    {
        var tokens = new List<TimedToken>();
        predict(Blank);
        var frame = 0;
        var here = 0;
        while (frame < frames)
        {
            var scores = joint(frame);
            var token = Largest(scores[..(Blank + 1)]);
            var advance = Largest(scores[(Blank + 1)..]);
            if (token == Blank)
            {
                frame += Math.Max(1, advance);
                here = 0;
                continue;
            }
            tokens.Add(new TimedToken(vocabulary[token], frame * FrameMs, (frame + Math.Max(1, advance)) * FrameMs));
            predict(token);
            here = advance > 0 ? 0 : here + 1;
            if (here >= MostPerFrame) { advance = 1; here = 0; }
            frame += advance;
        }
        return TimedToken.Words(tokens);
    }

    private static int Largest(ReadOnlySpan<float> values)
    {
        var best = 0;
        for (var index = 1; index < values.Length; index++) if (values[index] > values[best]) best = index;
        return best;
    }
}
