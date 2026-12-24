using Kritzel.Core.Processing;

namespace Kritzel.App.Speech;

/// <summary>Tells who speaks when, without knowing who anybody is.</summary>
internal interface IVoiceSeparator : IDisposable
{
    /// <summary>Begins to listen to one side of one recording.</summary>
    IVoiceListener Listen();
}

/// <summary>
/// Hears one side from its first sample on. What it knows of the voices is in
/// its memory only, so one that is gone has to start over.
/// </summary>
internal interface IVoiceListener : IDisposable
{
    /// <summary>The next stretch of the side at 16 kHz, silence included, because its time is counted from what it hears.</summary>
    void Hear(float[] samples, VoiceFrames frames);

    /// <summary>There is no more; what was held back comes now.</summary>
    void End(VoiceFrames frames);
}

/// <summary>Turns "this voice is heard in this frame" into turns, for up to eight voices.</summary>
internal sealed class VoiceFrames
{
    public const int Voices = 8;
    public const int FrameMs = 10;

    private readonly List<VoiceTurn> turns = [];
    private readonly long[] since = Enumerable.Repeat(-1L, Voices).ToArray();
    private long next;

    /// <param name="start">The frame the block begins with, counted from the start of the track.</param>
    /// <param name="activity">One byte for each frame, with a bit for every voice.</param>
    public void Add(long start, ReadOnlySpan<byte> activity)
    {
        // A gap between two blocks is time nobody was heard in.
        if (start != next) Close(next);
        for (var index = 0; index < activity.Length; index++)
            for (var voice = 0; voice < Voices; voice++)
            {
                var heard = (activity[index] >> voice & 1) != 0;
                if (heard && since[voice] < 0) since[voice] = start + index;
                else if (!heard && since[voice] >= 0) Close(voice, start + index);
            }
        next = start + activity.Length;
    }

    /// <summary>All turns so far, in the order they began.</summary>
    public IReadOnlyList<VoiceTurn> Turns()
    {
        Close(next);
        return turns.OrderBy(turn => turn.StartMs).ThenBy(turn => turn.Voice).ToArray();
    }

    private void Close(long end)
    {
        for (var voice = 0; voice < Voices; voice++) if (since[voice] >= 0) Close(voice, end);
    }

    private void Close(int voice, long end)
    {
        turns.Add(new VoiceTurn(since[voice] * FrameMs, end * FrameMs, voice));
        since[voice] = -1;
    }
}
