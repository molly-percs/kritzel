using System.IO;
using System.Runtime.InteropServices;

namespace Kritzel.App.Speech;

/// <summary>
/// NVIDIA's Nemotron-3-Diarization through a sherpa-onnx of its own. No
/// release has the function yet, so kritzel brings one build of 23.12.2026 in
/// the folder "voices" and keeps it away from the one that recognises: only
/// the process of <see cref="VoicesWorker"/> loads it. The declarations are
/// those of exactly that build's c-api.h and have to be compared with the
/// next one's before it takes its place.
/// </summary>
internal sealed unsafe class SherpaVoices : IVoiceSeparator
{
    public static string Folder => Path.Combine(AppContext.BaseDirectory, "voices");

    /// <summary>Whether this copy of kritzel came with the libraries. One built without them works as if there was no such thing.</summary>
    public static bool Installed => Files.All(file => File.Exists(Path.Combine(Folder, file)));

    /// <summary>In the order they are loaded: Windows has an onnxruntime.dll as well, and the one that is loaded first is the one that is used.</summary>
    private static readonly string[] Files = ["onnxruntime.dll", "sherpa-onnx-c-api.dll"];

    /// <summary>
    /// How much sound the model takes in one step. The longest of its four
    /// presets is the most exact and by far the cheapest; its answer comes half
    /// a minute late, and nobody is waiting for it.
    /// </summary>
    private const int StepMs = 27_200;
    private const int Rate = 16_000;

    private readonly delegate* unmanaged[Cdecl]<Config*, nint> create;
    private readonly delegate* unmanaged[Cdecl]<nint, void> destroy;
    private readonly delegate* unmanaged[Cdecl]<nint, nint> createStream;
    private readonly delegate* unmanaged[Cdecl]<nint, void> destroyStream;
    private readonly delegate* unmanaged[Cdecl]<nint, int, float*, int, void> accept;
    private readonly delegate* unmanaged[Cdecl]<nint, void> finished;
    private readonly delegate* unmanaged[Cdecl]<nint, nint, int> isReady;
    private readonly delegate* unmanaged[Cdecl]<nint, nint, int> decode;
    private readonly delegate* unmanaged[Cdecl]<nint, nint, Block*, int> result;
    private nint model;

    public SherpaVoices(string file, int threads)
    {
        nint library = 0;
        foreach (var name in Files) library = NativeLibrary.Load(Path.Combine(Folder, name));
        nint Find(string function) => NativeLibrary.GetExport(library, "SherpaOnnx" + function);
        create = (delegate* unmanaged[Cdecl]<Config*, nint>)Find("CreateOnlineSpeakerDiarization");
        destroy = (delegate* unmanaged[Cdecl]<nint, void>)Find("DestroyOnlineSpeakerDiarization");
        createStream = (delegate* unmanaged[Cdecl]<nint, nint>)Find("OnlineSpeakerDiarizationCreateStream");
        destroyStream = (delegate* unmanaged[Cdecl]<nint, void>)Find("DestroyOnlineStream");
        accept = (delegate* unmanaged[Cdecl]<nint, int, float*, int, void>)Find("OnlineStreamAcceptWaveform");
        finished = (delegate* unmanaged[Cdecl]<nint, void>)Find("OnlineStreamInputFinished");
        isReady = (delegate* unmanaged[Cdecl]<nint, nint, int>)Find("OnlineSpeakerDiarizationIsReady");
        decode = (delegate* unmanaged[Cdecl]<nint, nint, int>)Find("OnlineSpeakerDiarizationDecodeStream");
        result = (delegate* unmanaged[Cdecl]<nint, nint, Block*, int>)Find("OnlineSpeakerDiarizationGetResult");

        var (path, provider) = (Marshal.StringToCoTaskMemUTF8(file), Marshal.StringToCoTaskMemUTF8("cpu"));
        try
        {
            var config = new Config { Model = path, ChunkSizeMs = StepMs, Threads = threads, Provider = provider };
            model = create(&config);
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
            Marshal.FreeCoTaskMem(provider);
        }
        if (model == 0) throw new InvalidOperationException("The voice model could not be loaded.");
    }

    public IVoiceListener Listen() => new Listener(this);

    public void Dispose()
    {
        if (model != 0) destroy(model);
        model = 0;
    }

    private sealed class Listener : IVoiceListener
    {
        private readonly SherpaVoices voices;
        private nint stream;

        public Listener(SherpaVoices voices)
        {
            this.voices = voices;
            stream = voices.createStream(voices.model);
            if (stream == 0) throw new InvalidOperationException("The voice model does not listen.");
        }

        public void Hear(float[] samples, VoiceFrames frames)
        {
            // A packet with a single broken sample would be thrown away as a
            // whole, and everything after it would be heard too early.
            for (var index = 0; index < samples.Length; index++) if (!float.IsFinite(samples[index])) samples[index] = 0;
            fixed (float* first = samples) voices.accept(stream, Rate, first, samples.Length);
            Decode(frames);
        }

        public void End(VoiceFrames frames)
        {
            voices.finished(stream);
            Decode(frames);
        }

        private void Decode(VoiceFrames frames)
        {
            while (voices.isReady(voices.model, stream) is var ready && ready != 0)
            {
                Block block;
                if (ready < 0 || voices.decode(voices.model, stream) != 1 || voices.result(voices.model, stream, &block) != 1)
                    throw new InvalidOperationException("The voice model failed.");
                if (block.Slots != VoiceFrames.Voices || Math.Abs(block.FrameShift * 1000 - VoiceFrames.FrameMs) > 0.01)
                    throw new InvalidOperationException($"The voice model answers in {block.Slots} voices and frames of {block.FrameShift} s.");
                // Valid only until the next step.
                frames.Add(block.StartFrame, new ReadOnlySpan<byte>(block.Activity, block.Frames));
            }
        }

        public void Dispose()
        {
            if (stream != 0) voices.destroyStream(stream);
            stream = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Config
    {
        public nint Model;
        public int ChunkSizeMs;
        public int Threads;
        public int Debug;
        public nint Provider;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Block
    {
        public long StartFrame;
        public float FrameShift;
        public int Slots;
        public byte* Activity;
        public int Frames;
    }
}
