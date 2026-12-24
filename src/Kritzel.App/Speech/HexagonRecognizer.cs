using System.Collections.Concurrent;
using System.IO;
using Kritzel.Core.Audio;
using Kritzel.Core.Processing;
using Microsoft.ML.OnnxRuntime;

namespace Kritzel.App.Speech;

/// <summary>
/// Parakeet on the Hexagon NPU of a Snapdragon X. The heavy part, the encoder,
/// always hears thirteen seconds and takes less than a tenth of one for them. It
/// comes translated for this NPU, so unlike on Intel's nothing has to be set up.
/// </summary>
/// <remarks>
/// It runs through the ONNX Runtime sherpa-onnx brings along and Qualcomm's
/// addition to it, whose libraries are in a folder of their own. While the NPU
/// hears one piece, the processor prepares the next and picks the words out of
/// the last, each in a lane of its own.
/// </remarks>
internal sealed class HexagonRecognizer : ISpeechRecognizer
{
    private const int Columns = 1320;
    private const int Moments = Columns / 8;
    private const int Features = 640;
    private const int Durations = 5;
    private const string Provider = "QNNExecutionProvider";

    private readonly InferenceSession encoder, decoder, joint;
    private readonly string[] vocabulary;
    private readonly ConcurrentBag<Lane> idle = [];
    private readonly Lock npu = new();

    /// <param name="runtime">The folder with Qualcomm's libraries.</param>
    public HexagonRecognizer(string runtime, string model)
    {
        var environment = OrtEnv.Instance();
        // Microsoft's builds report how they are used, and kritzel promises that nothing does.
        environment.DisableTelemetryEvents();
        if (environment.GetEpDevices().All(device => device.EpName != Provider))
            environment.RegisterExecutionProviderLibrary(Provider, Path.Combine(runtime, "onnxruntime_providers_qnn.dll"));
        var device = environment.GetEpDevices().FirstOrDefault(device => device.EpName == Provider && device.HardwareDevice.Type == OrtHardwareDeviceType.NPU)
            ?? throw new InvalidOperationException("This computer has no NPU Qualcomm's libraries can use.");
        Name = "Qualcomm Hexagon NPU";
        using (var options = new SessionOptions())
        {
            options.AppendExecutionProvider(environment, [device], new Dictionary<string, string>
            {
                ["backend_path"] = Path.Combine(runtime, "QnnHtp.dll"),
                ["htp_performance_mode"] = "burst",
            });
            encoder = new InferenceSession(Path.Combine(model, "encoder.onnx"), options);
        }
        // The other two are asked several times a second and small: the way to the NPU and back would take longer than the answer.
        using (var options = new SessionOptions { IntraOpNumThreads = 1 })
        {
            decoder = new InferenceSession(Path.Combine(model, "decoder.onnx"), options);
            joint = new InferenceSession(Path.Combine(model, "joint.onnx"), options);
        }
        // One word piece per line and its number after a space; the numbers count from nought.
        vocabulary = File.ReadLines(Path.Combine(model, "tokens.txt")).Select(line => line[..line.LastIndexOf(' ')]).ToArray();
    }

    public string Name { get; }
    public int LongestPiece => Columns * MelSpectrogram.Hop;
    public bool PaysForSilence => false;
    public int Lanes => 3;

    public IReadOnlyList<TimedWord> Recognize(ReadOnlySpan<float> samples)
    {
        if (!idle.TryTake(out var lane)) lane = new Lane();
        try { return Recognize(lane, samples[..Math.Min(samples.Length, LongestPiece)]); }
        finally { idle.Add(lane); }
    }

    private IReadOnlyList<TimedWord> Recognize(Lane lane, ReadOnlySpan<float> samples)
    {
        var columns = lane.Listen(samples);
        lock (npu) lane.Encoder.Run(encoder);
        lane.Forget();
        return TokenSearch.Words(Math.Min(Moments, (columns + 7) / 8), vocabulary,
            token => lane.Predict(decoder, token), frame => lane.Score(joint, frame));
    }

    public void Dispose()
    {
        foreach (var lane in idle) lane.Dispose();
        joint.Dispose();
        decoder.Dispose();
        encoder.Dispose();
    }

    /// <summary>The numbers that go into the three parts of the model and come out of them, for one piece at a time.</summary>
    private sealed class Lane : IDisposable
    {
        private readonly MelSpectrogram mel = new();
        private readonly float[] bands = new float[MelSpectrogram.Bands * Columns];
        private readonly float[] picture = new float[Columns * MelSpectrogram.Bands];
        private readonly int[] mask = new int[Columns];
        private readonly float[] heard = new float[Moments * Features];
        private readonly int[] token = new int[1];
        private readonly float[] expected = new float[Features], moment = new float[Features];
        private readonly float[] h = new float[2 * Features], c = new float[2 * Features], nextH = new float[2 * Features], nextC = new float[2 * Features];
        private readonly float[] scores = new float[TokenSearch.Blank + 1 + Durations];
        private readonly Call predict, score;

        public Lane()
        {
            Encoder = new Call()
                .In("input_features", picture, 1, Columns, MelSpectrogram.Bands).In("attention_mask", mask, 1, Columns)
                .Out("encoder_out", heard, 1, Moments, Features);
            predict = new Call()
                .In("token_id", token, 1, 1).In("h_in", h, 2, 1, Features).In("c_in", c, 2, 1, Features)
                .Out("decoder_out", expected, 1, 1, Features).Out("h_out", nextH, 2, 1, Features).Out("c_out", nextC, 2, 1, Features);
            score = new Call()
                .In("enc_frame", moment, 1, 1, Features).In("dec_out", expected, 1, 1, Features)
                .Out("logits", scores, 1, 1, scores.Length);
        }

        public Call Encoder { get; }

        /// <summary>Turns the sound into the picture the encoder reads, one row per moment.</summary>
        /// <returns>How many columns hold sound.</returns>
        public int Listen(ReadOnlySpan<float> samples)
        {
            var columns = mel.Compute(samples, bands, Columns);
            for (var column = 0; column < Columns; column++)
                for (var band = 0; band < MelSpectrogram.Bands; band++)
                    picture[column * MelSpectrogram.Bands + band] = bands[band * Columns + column];
            for (var column = 0; column < Columns; column++) mask[column] = column < columns ? 1 : 0;
            return columns;
        }

        /// <summary>Lets the decoder start anew, for the next piece has nothing to do with the last.</summary>
        public void Forget()
        {
            Array.Clear(h);
            Array.Clear(c);
        }

        public void Predict(InferenceSession decoder, int found)
        {
            token[0] = found;
            predict.Run(decoder);
            nextH.CopyTo(h, 0);
            nextC.CopyTo(c, 0);
        }

        public ReadOnlySpan<float> Score(InferenceSession joint, int frame)
        {
            heard.AsSpan(frame * Features, Features).CopyTo(moment);
            score.Run(joint);
            return scores;
        }

        public void Dispose()
        {
            score.Dispose();
            predict.Dispose();
            Encoder.Dispose();
        }
    }

    /// <summary>What one part of the model reads and writes, in arrays that stay in place from run to run.</summary>
    private sealed class Call : IDisposable
    {
        private readonly List<string> inputNames = [], outputNames = [];
        private readonly List<OrtValue> inputs = [], outputs = [];
        private readonly RunOptions options = new();

        public Call In<T>(string name, T[] values, params long[] shape) where T : unmanaged => Add(inputNames, inputs, name, values, shape);

        public Call Out<T>(string name, T[] values, params long[] shape) where T : unmanaged => Add(outputNames, outputs, name, values, shape);

        private Call Add<T>(List<string> names, List<OrtValue> all, string name, T[] values, long[] shape) where T : unmanaged
        {
            names.Add(name);
            all.Add(OrtValue.CreateTensorValueFromMemory(values, shape));
            return this;
        }

        public void Run(InferenceSession session) => session.Run(options, inputNames, inputs, outputNames, outputs);

        public void Dispose()
        {
            foreach (var value in inputs.Concat(outputs)) value.Dispose();
            options.Dispose();
        }
    }
}
