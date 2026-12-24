using System.IO;
using System.Text;
using System.Text.Json;

namespace Kritzel.App.Speech;

/// <summary>One line from the voices worker to kritzel.</summary>
/// <param name="Kind">ready, progress, done, error when a job's files are at fault, or died when the worker is.</param>
internal sealed record VoicesReply(string Kind, double Done = 0, double Total = 0, string? Text = null, VoicesOutcome? Outcome = null);

/// <summary>
/// kritzel.exe once more, only to tell voices apart. It is not the
/// <see cref="SpeechWorker"/>, because it loads other versions of the same
/// libraries, and because whatever happens in here costs the voices of a
/// recording and never a word of it.
/// </summary>
internal static class VoicesWorker
{
    public const string Argument = "--voices-worker";

    /// <summary>What a second start of kritzel.exe is meant to be, or null for something else.</summary>
    public static int? Run(string[] arguments) =>
        arguments is [Argument, var model, var threads] ? Work(model, int.Parse(threads)) : null;

    private static int Work(string model, int threads)
    {
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        void Reply(VoicesReply reply) => output.WriteLine(SpeechWorker.Prefix + JsonSerializer.Serialize(reply));
        try
        {
            using var separator = new SherpaVoices(model, threads);
            using var tracker = new VoiceTracker(separator);
            Reply(new VoicesReply("ready"));
            while (input.ReadLine() is { } line)
            {
                try
                {
                    var outcome = tracker.Run(JsonSerializer.Deserialize<SpeechJob>(line)!, (done, total) => Reply(new VoicesReply("progress", done, total)));
                    Reply(new VoicesReply("done", Outcome: outcome));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // The files of this job; the next one may be fine.
                    Reply(new VoicesReply("error", Text: exception.Message));
                }
            }
            return 0;
        }
        catch (Exception exception)
        {
            Reply(new VoicesReply("died", Text: exception.Message));
            return 1;
        }
    }
}
