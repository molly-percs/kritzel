using Kritzel.Core.Processing;

namespace Kritzel.App.Speech;

/// <summary>Speech to words, on whichever part of the computer runs the model.</summary>
internal interface ISpeechRecognizer : IDisposable
{
    /// <summary>What the model runs on, for the log.</summary>
    string Name { get; }

    /// <summary>The most samples at 16 kHz it hears at once.</summary>
    int LongestPiece { get; }

    /// <summary>Whether a pause takes as long to work through as speech. Where every piece costs the same, pauses inside it are free.</summary>
    bool PaysForSilence { get; }

    /// <summary>How many pieces are worth working on at once; <see cref="Recognize"/> can be called from that many threads.</summary>
    int Lanes { get; }

    /// <summary>The words in the sound, timed from its start.</summary>
    IReadOnlyList<TimedWord> Recognize(ReadOnlySpan<float> samples);
}

/// <summary>Tells speech from everything else.</summary>
internal interface IVoiceDetector : IDisposable
{
    /// <summary>The stretches of speech in the sound, from first to last, in samples.</summary>
    IReadOnlyList<(int Start, int End)> Speech(float[] samples);
}
