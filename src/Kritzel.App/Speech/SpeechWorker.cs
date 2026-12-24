using System.IO;
using System.Text;
using System.Text.Json;
using Kritzel.Core.Audio;
using Kritzel.Core.Processing;

namespace Kritzel.App.Speech;

/// <summary>One line from the worker to kritzel.</summary>
/// <param name="Kind">ready, progress, words, done, error when a job's files are at fault, or died when the worker is.</param>
internal sealed record SpeechReply(string Kind, double Done = 0, double Total = 0, bool More = false,
    string? Text = null, IReadOnlyList<TimedWord>? Words = null, IReadOnlyList<TimedWord>? Call = null, EchoFinding? Echo = null);

/// <summary>
/// kritzel.exe once more, without a window, with the speech model in its memory:
/// a crash in native code then costs a piece of a transcript and never the
/// recording, and the memory is free again when there is nothing left to do.
/// It reads one job per line and answers in lines.
/// </summary>
internal static class SpeechWorker
{
    public const string Argument = "--speech-worker";
    public const string PrepareArgument = "--speech-prepare";
    /// <summary>In front of every answer, because the native libraries may write to the same stream.</summary>
    public const string Prefix = "KritzelSpeech:";

    public static string VoiceModel => Path.Combine(AppContext.BaseDirectory, "speech", "silero_vad.onnx");

    /// <summary>What a second start of kritzel.exe is meant to be, or null for the app itself.</summary>
    public static int? Run(string[] arguments) => arguments switch
    {
        [Argument, var model, var npuModel] => Work(model, npuModel),
        [PrepareArgument, var npuModel] => new Npu(npuModel).Prepare(),
        _ => null,
    };

    private static int Work(string model, string npuModel)
    {
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        void Reply(SpeechReply reply) => output.WriteLine(Prefix + JsonSerializer.Serialize(reply));
        try
        {
            using var detector = new SileroDetector(VoiceModel);
            using var recognizer = Recognizer(model, npuModel);
            var transcriber = new SpeechTranscriber(recognizer, detector);
            Reply(new SpeechReply("ready", Text: recognizer.Name));
            while (input.ReadLine() is { } line)
            {
                try
                {
                    var job = JsonSerializer.Deserialize<SpeechJob>(line)!;
                    var outcome = transcriber.Run(job,
                        (done, total) => Reply(new SpeechReply("progress", done, total)),
                        (side, words) => Reply(new SpeechReply("words", Text: side, Words: words)));
                    // While the call runs nobody needs all the words so far, and they get many.
                    var complete = job.Finished && !outcome.More;
                    Reply(new SpeechReply("done", outcome.Done, outcome.Total, outcome.More,
                        Words: complete ? outcome.Microphone : null, Call: complete ? outcome.Call : null, Echo: transcriber.Echo));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // The files of this job; the next one may be fine.
                    Reply(new SpeechReply("error", Text: exception.Message));
                }
            }
            return 0;
        }
        catch (Exception exception)
        {
            Reply(new SpeechReply("died", Text: exception.Message));
            return 1;
        }
    }

    private static ISpeechRecognizer Recognizer(string model, string npuModel)
    {
        if (npuModel.Length > 0 && new Npu(npuModel) is { Ready: true } npu)
        {
            try { return npu.Load(); }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or DllNotFoundException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException) { }
        }
        return new SherpaRecognizer(model);
    }
}
