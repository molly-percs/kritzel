using System.Diagnostics;
using System.IO;
using System.Media;
using System.Net.Http;
using Kritzel.App;
using Kritzel.App.Speech;
using Kritzel.Core.Processing;
using Kritzel.Core.Sessions;

// The real speech models and devices. scripts/Test-Speech.ps1 runs the first of these with a text it knows.
//
//   transcribe <data directory> <microphone.wav or -> <call.wav or ->
//       Words and speed of the pass after a call.
//   transcribe-npu ...
//       The same on this computer's NPU, whose libraries have to be beside this program.
//   voices <data directory> <microphone.wav or -> <call.wav or ->
//       The finished transcript with the voices told apart, what that took, and who spoke when.
//   follow <data directory> <microphone.wav or -> <call.wav or -> [words]
//       Lets the two files grow as if they were being recorded, transcribes and tells
//       voices apart meanwhile, and finishes after. Reports how late the live text comes
//       and what the workers take; with "words" the voices are left out, to compare.
//   record <data directory> <playback.wav> <seconds>
//       Records this computer's microphone and speakers while it plays the file,
//       transcribes during the recording, and finishes it after.
//
// The data directory is kritzel's own, or one like it, with the models in "models";
// a model that is missing is fetched. The worker is this program once more, as it is
// kritzel.exe in the app.
if ((SpeechWorker.Run(args) ?? VoicesWorker.Run(args)) is { } code) return code;
Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args is ["private-talk", ..]) return await PrivateTalkCheck.RunAsync(args);

using var http = new HttpClient();
var models = new ModelManager(args[1], http);
await models.EnsureReadyAsync(SpeechModels.Parakeet);
if (args[0] == "transcribe-npu")
{
    if (Npu.Model is not { } model)
    {
        Console.Error.WriteLine("This computer has no NPU kritzel can use, or its libraries are not here.");
        return 1;
    }
    await models.EnsureReadyAsync(model);
    var npu = new Npu(models.PathOf(model));
    if (!npu.Ready && npu.Prepare() != 0)
    {
        Console.Error.WriteLine(File.ReadAllText(Path.Combine(models.PathOf(model), "npu.state")));
        return 1;
    }
}
var folder = Directory.CreateTempSubdirectory("kritzel-harness-").FullName;
try
{
    if (args[0] is "transcribe" or "transcribe-npu")
    {
        await using var speech = new SpeechService(models, () => false);
        await FinishAsync(speech, Files(args[2]), Files(args[3]), Path.Combine(folder, CallTranscriber.NotesFile));
        return 0;
    }

    if (args[0] is "voices" or "follow") return await VoicesCheck.RunAsync(args, models, folder);

    await using var capture = new WindowsAudioCapture();
    await using var service = new SpeechService(models, () => capture.IsRunning);
    await using var during = new CallTranscriber(capture, service, () => true);
    var clock = Stopwatch.StartNew();
    during.LineReady += (_, line) => Console.WriteLine($"{clock.Elapsed.TotalSeconds,4:0} s  [{line.At:mm\\:ss}] {line.Speaker}: {line.Text}");
    var session = new SessionStore(folder, Environment.ProcessId).Start(DateTimeOffset.Now, "harness", SessionTrigger.Manual, null);
    await capture.StartAsync(session, null, CancellationToken.None);
    using (var player = new SoundPlayer(args[2]))
    {
        player.PlayLooping();
        await Task.Delay(TimeSpan.FromSeconds(int.Parse(args[3])));
        player.Stop();
    }
    await capture.StopAsync(CancellationToken.None);
    Console.WriteLine("--- after the recording");
    await FinishAsync(service, Files(session.MicrophoneTrack), Files(session.SystemTrack), Path.Combine(session.Directory, CallTranscriber.NotesFile));
    return 0;
}
finally { Directory.Delete(folder, true); }

static string[] Files(string path) => File.Exists(path) ? [path] : [];

static async Task FinishAsync(SpeechService speech, string[] microphone, string[] call, string notes)
{
    var watch = Stopwatch.StartNew();
    var outcome = await speech.RunAsync(new SpeechJob(microphone, call, notes, Finished: true, Budget: double.MaxValue), null, null, CancellationToken.None);
    foreach (var line in TimedWords.Segments(outcome.Microphone, "me").Concat(TimedWords.Segments(outcome.Call, "them")).OrderBy(line => line.StartMs))
        Console.WriteLine($"[{TimeSpan.FromMilliseconds(line.StartMs):mm\\:ss}] {line.Speaker}: {line.Text}");
    Console.WriteLine($"{outcome.Total:0} s of sound in {watch.Elapsed.TotalSeconds:0.0} s on {speech.Device}");
}
