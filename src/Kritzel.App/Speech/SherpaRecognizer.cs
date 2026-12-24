using System.IO;
using Kritzel.Core.Processing;
using SherpaOnnx;

namespace Kritzel.App.Speech;

/// <summary>Parakeet on the processor, through sherpa-onnx: the way that works on every computer.</summary>
internal sealed class SherpaRecognizer : ISpeechRecognizer
{
    private readonly OfflineRecognizer recognizer;

    public SherpaRecognizer(string model)
    {
        var config = new OfflineRecognizerConfig();
        config.ModelConfig.Transducer.Encoder = Path.Combine(model, "encoder.int8.onnx");
        config.ModelConfig.Transducer.Decoder = Path.Combine(model, "decoder.int8.onnx");
        config.ModelConfig.Transducer.Joiner = Path.Combine(model, "joiner.int8.onnx");
        config.ModelConfig.Tokens = Path.Combine(model, "tokens.txt");
        config.ModelConfig.ModelType = "nemo_transducer";
        config.ModelConfig.NumThreads = Threads;
        config.DecodingMethod = "greedy_search";
        recognizer = new OfflineRecognizer(config);
    }

    /// <summary>
    /// Four threads where there are enough: on a Core Ultra 7 155U with other
    /// programs at work six were slower than four, because every step waits for
    /// its slowest thread.
    /// </summary>
    internal static int Threads => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    /// <summary>
    /// A second piece at a time on the other half of the processor. On eight ARM cores
    /// that takes a third off the time, on an Intel processor whose four threads share
    /// two cores a tenth. It takes up to a gigabyte, so a computer with little memory
    /// does without.
    /// </summary>
    public int Lanes { get; } =
        Environment.ProcessorCount >= 2 * Threads && GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >= 12L << 30 ? 2 : 1;

    public string Name => $"CPU, {Threads * Lanes} threads";

    /// <summary>Twenty-four seconds: enough around a word to understand it, and half the memory of a minute.</summary>
    public int LongestPiece => 24 * 16_000;

    public bool PaysForSilence => true;

    public IReadOnlyList<TimedWord> Recognize(ReadOnlySpan<float> samples)
    {
        using var stream = recognizer.CreateStream();
        stream.AcceptWaveform(16_000, samples.ToArray());
        recognizer.Decode(stream);
        var result = stream.Result;
        var tokens = result.Tokens ?? [];
        var times = result.Timestamps ?? [];
        var end = samples.Length / 16;
        return TimedToken.Words(Enumerable.Range(0, Math.Min(tokens.Length, times.Length)).Select(index =>
        {
            var start = (long)(times[index] * 1000);
            var next = index + 1 < times.Length ? (long)(times[index + 1] * 1000) : end;
            // How long a piece of a word lasts is not said; until the next one, and at most what one takes.
            return new TimedToken(tokens[index], start, Math.Min(next, start + 320));
        }));
    }

    public void Dispose() => recognizer.Dispose();
}

/// <summary>Where in the sound somebody speaks, told by Silero's small model in about a hundredth of the time it lasts.</summary>
internal sealed class SileroDetector : IVoiceDetector
{
    private const int Step = 512;
    private readonly VoiceActivityDetector detector;

    public SileroDetector(string model)
    {
        var config = new VadModelConfig();
        config.SileroVad.Model = model;
        // A little keener than Silero's own half: a word too many costs time, a word too few is gone.
        config.SileroVad.Threshold = 0.35f;
        config.SileroVad.MinSilenceDuration = 0.25f;
        config.SileroVad.MinSpeechDuration = 0.1f;
        config.SileroVad.MaxSpeechDuration = 60;
        config.SileroVad.WindowSize = Step;
        config.SampleRate = 16_000;
        config.NumThreads = 1;
        detector = new VoiceActivityDetector(config, 60);
    }

    public IReadOnlyList<(int Start, int End)> Speech(float[] samples)
    {
        detector.Reset();
        // One window at a time: given more at once, the detector answers for all of it together.
        var window = new float[Step];
        for (var at = 0; at < samples.Length; at += Step)
        {
            var length = Math.Min(Step, samples.Length - at);
            Array.Copy(samples, at, window, 0, length);
            Array.Clear(window, length, Step - length);
            detector.AcceptWaveform(window);
        }
        detector.Flush();
        var spans = new List<(int, int)>();
        while (!detector.IsEmpty())
        {
            var span = detector.Front();
            var start = (int)span.Start;
            spans.Add((start, Math.Min(samples.Length, start + span.Samples.Length)));
            detector.Pop();
        }
        return spans;
    }

    public void Dispose() => detector.Dispose();
}
