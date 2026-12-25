namespace Kritzel.Core.Processing;

public sealed record DownloadArtifact(string Url, string Sha256, long Size, string FileName);

/// <summary>The files one way of running the speech model needs, in a folder of their own.</summary>
public sealed record SpeechModel(string Id, IReadOnlyList<DownloadArtifact> Files)
{
    public long Size => Files.Sum(file => file.Size);
}

/// <summary>
/// NVIDIA's Parakeet v3 in the three forms kritzel runs it in, and the model
/// that tells voices apart. Every file is pinned to one revision and checked
/// against its SHA-256 after the download.
/// </summary>
public static class SpeechModels
{
    /// <summary>For the processor, on every computer.</summary>
    public const string Parakeet = "parakeet";
    /// <summary>For the NPU of an Intel Core Ultra, several times as fast and with the processor nearly idle.</summary>
    public const string ParakeetNpu = "parakeet-npu";
    /// <summary>For the Hexagon NPU of a Snapdragon X, faster still.</summary>
    public const string ParakeetHexagon = "parakeet-hexagon";
    /// <summary>NVIDIA's Nemotron-3-Diarization, which hears who speaks when. It writes no words.</summary>
    public const string Voices = "voices";
    public const string VoicesFile = "nemotron-3-diarization.int8.onnx";

    private const string OnnxSource = "https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/resolve/47ae16ffe8296c615b38407145d645adf5f9e8c0/";
    private const string NpuSource = "https://huggingface.co/FluidInference/parakeet-tdt-0.6b-v3-ov/resolve/b299728668074299b2d19208d30d28460ad81adb/";

    /// <summary>Made by scripts/speech-model from the version Qualcomm publishes, in a release of kritzel's own.</summary>
    private const string HexagonSource = "https://github.com/palatine-dev/kritzel/releases/download/speech-model-1/";

    /// <summary>A copy of sherpa-onnx's conversion, unpacked, by .github/workflows/voice-model.yml.</summary>
    private const string VoicesSource = "https://github.com/palatine-dev/kritzel/releases/download/voice-model-1/";

    public static IReadOnlyDictionary<string, SpeechModel> All { get; } = new[]
    {
        new SpeechModel(Parakeet,
        [
            File(OnnxSource, "tokens.txt", 93_939, "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
            File(OnnxSource, "joiner.int8.onnx", 6_355_277, "cbd02f3696e9944970111fb439d9c3fd365a80374565f13f2b9c7007d253fc98"),
            File(OnnxSource, "decoder.int8.onnx", 11_845_274, "0222a86147299d4dee90edf95b6d13827edb42ad8b7c9cf0b2582f030937c0b5"),
            File(OnnxSource, "encoder.int8.onnx", 653_312_901, "269c3819b33395c9a85b68afa6378d76cb52ccb2f38cb9e657285c23e0a1ebe8"),
        ]),
        new SpeechModel(ParakeetNpu,
        [
            File(NpuSource, "parakeet_v3_vocab.json", 159_315, "aa841f7ac0dc33f1d066e88c1f1bb879a06cc8ece2b77427b49462b0afd5a1d6"),
            File(NpuSource, "parakeet_joint.xml", 13_798, "40eed670feca317031450f9700f3813b2e7d3d634780a6ca418ee5d09c8ab56c"),
            File(NpuSource, "parakeet_joint.bin", 12_642_332, "e88f298ad8ca8d90ff50b0147281a3ca8cf677550619513c0013a3160b57f001"),
            File(NpuSource, "parakeet_decoder.xml", 35_652, "56f7b82cd7b92f015f015f127c03244a13b157f3fef9dd931ae8e598fa892e56"),
            File(NpuSource, "parakeet_decoder.bin", 23_604_560, "d32d703eed045f38564362b3f07a2405ff274b192001b9088d363b7b832edf8d"),
            File(NpuSource, "parakeet_encoder.xml", 2_087_748, "bc7369ef23f15e2f40049c808419f0cf33a996f546f678f3058eb29b1d54344b"),
            File(NpuSource, "parakeet_encoder.bin", 1_185_869_036, "52999e4ed1595470a80b9e0666ddcf9948c0b36f437967cb319c5c332c13e88e"),
        ]),
        new SpeechModel(ParakeetHexagon,
        [
            File(OnnxSource, "tokens.txt", 93_939, "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
            File(HexagonSource, "joint.onnx", 6_099, "4455d3bfb9d4c5cae22fe6992c01e75b10fa6fb0891b96b3af4b1af1fac9013f"),
            File(HexagonSource, "joint.data", 21_019_672, "527923f493b5679307b788f91a7c469a91decc0dffc75446854fbb09588041dd"),
            File(HexagonSource, "decoder.onnx", 36_145, "4c64331c9a78a0c8bbf1437e37d49f97d52645da2e659f97f2beab9a9b945aad"),
            File(HexagonSource, "decoder.data", 48_870_400, "b85453f6a1bdae960f6cd9c0b361f3f5ef6b768a6db18f0b2423ca699983afc1"),
            File(HexagonSource, "encoder.onnx", 989, "2c43866260671d1c6f6d96c990262de35b130dc70d4ecffbed87c5f97461ae56"),
            File(HexagonSource, "encoder_qnn.bin", 1_208_496_128, "b6c80b4bdff308a7665ce734a754a1d76f7b56656b19f7d06a2fbacae8eca180"),
        ]),
        new SpeechModel(Voices,
        [
            File(VoicesSource, VoicesFile, 104_148_546, "f8080df07a3d4f9410cca87d2af09f07d0d71eb293665a7913ae13a262af3040"),
        ]),
    }.ToDictionary(model => model.Id, StringComparer.OrdinalIgnoreCase);

    private static DownloadArtifact File(string source, string name, long size, string sha256) => new(source + name, sha256, size, name);
}
