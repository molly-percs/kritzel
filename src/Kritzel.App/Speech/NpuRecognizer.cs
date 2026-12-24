using System.IO;
using System.Text.Json;
using Kritzel.Core.Audio;
using Kritzel.Core.Processing;

namespace Kritzel.App.Speech;

/// <summary>
/// Parakeet on the NPU of an Intel Core Ultra: more than ten times as fast as
/// speech, with the processor nearly idle. The heavy part, the encoder, always hears
/// fifteen seconds; <see cref="TokenSearch"/> picks the words out of what it returns.
/// </summary>
internal sealed class NpuRecognizer : ISpeechRecognizer
{
    private const int Window = 240_000;
    private const int Columns = Window / MelSpectrogram.Hop + 1;
    private const int Features = 1024;

    private readonly OpenVino openVino;
    private readonly OpenVino.Model encoder, decoder, joint;
    private readonly MelSpectrogram mel = new();
    private readonly string[] vocabulary;

    public NpuRecognizer(string runtime, string model, string cache)
    {
        openVino = new OpenVino(runtime, cache);
        var device = openVino.NpuName() ?? throw new InvalidOperationException("This computer has no NPU OpenVINO can use.");
        Name = device;
        using (var words = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(model, "parakeet_v3_vocab.json"))))
        {
            vocabulary = new string[TokenSearch.Blank];
            foreach (var item in words.RootElement.EnumerateObject())
                if (int.Parse(item.Name) is var id && id < TokenSearch.Blank) vocabulary[id] = item.Value.GetString() ?? "";
        }
        encoder = openVino.Load(Path.Combine(model, "parakeet_encoder.xml"), "NPU");
        // The other two are asked several times a second and small: the way to the NPU and back would take longer than the answer.
        decoder = openVino.Load(Path.Combine(model, "parakeet_decoder.xml"), "CPU");
        joint = openVino.Load(Path.Combine(model, "parakeet_joint.xml"), "CPU");
    }

    public string Name { get; }
    public int LongestPiece => Window;
    public bool PaysForSilence => false;
    public int Lanes => 1;

    public IReadOnlyList<TimedWord> Recognize(ReadOnlySpan<float> samples)
    {
        if (samples.Length > Window) samples = samples[..Window];
        // The length is a whole number for the model, stored in four or eight bytes depending on how it was exported.
        var frames = mel.Compute(samples, encoder.Input<float>(0), Columns);
        SetNumber(encoder.Input<byte>(1), frames);
        encoder.Run();
        var length = encoder.Output<float>(0).Length / Features;
        var used = Math.Min(length, (frames + 7) / 8);

        decoder.Input<float>(1).Clear();
        decoder.Input<float>(2).Clear();
        return TokenSearch.Words(used, vocabulary, Predict, frame =>
        {
            var heard = encoder.Output<float>(0);
            var moment = joint.Input<float>(0);
            for (var feature = 0; feature < Features; feature++) moment[feature] = heard[feature * length + frame];
            joint.Run();
            return joint.Output<float>(0);
        });
    }

    /// <summary>Tells the decoder the word piece just found and hands its expectation of the next one to the joint.</summary>
    private void Predict(int token)
    {
        SetNumber(decoder.Input<byte>(0), token);
        decoder.Run();
        decoder.Output<float>(0).CopyTo(joint.Input<float>(1));
        decoder.Output<float>(1).CopyTo(decoder.Input<float>(1));
        decoder.Output<float>(2).CopyTo(decoder.Input<float>(2));
    }

    private static void SetNumber(Span<byte> input, long value)
    {
        if (input.Length >= 8) BitConverter.TryWriteBytes(input, value);
        else BitConverter.TryWriteBytes(input, (int)value);
    }

    public void Dispose()
    {
        joint.Dispose();
        decoder.Dispose();
        encoder.Dispose();
        openVino.Dispose();
    }
}
