using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Kritzel.App;
using Kritzel.App.Speech;
using Kritzel.Core.Processing;
using NAudio.Wave;

/// <summary>The way from sound to a transcript with voices, after a call and during one.</summary>
internal static class VoicesCheck
{
    public static async Task<int> RunAsync(string[] args, ModelManager models, string folder)
    {
        if (!SherpaVoices.Installed)
        {
            Console.Error.WriteLine("This build came without the libraries that tell voices apart.");
            return 1;
        }
        await models.EnsureReadyAsync(SpeechModels.Voices);
        var withVoices = args is not [.., "words"];
        var running = false;
        await using var speech = new SpeechService(models, () => running);
        await using var voices = new VoiceService(models, () => withVoices, () => running);
        var meter = new Meter();
        // These stay until the end, as in the app: letting go of them stops the worker in the middle of a step.
        var call = new GrowingCall(folder, args[2], args[3]);
        await using var words = new CallTranscriber(call, speech, () => true);
        await using var during = new CallVoices(call, voices, () => true);
        if (args[0] == "follow")
        {
            running = true;
            var late = new List<(double At, LiveLine Line)>();
            words.LineReady += (_, line) => { lock (late) late.Add((call.Clock.Elapsed.TotalSeconds, line)); };
            await call.PlayAsync(meter);
            running = false;
            lock (late)
            {
                foreach (var (at, line) in late) Console.WriteLine($"live {at:0.0} s, {line.Speaker} from {line.At.TotalSeconds:0.0} s on");
                var behind = late.Select(line => line.At - line.Line.At.TotalSeconds).Order().ToArray();
                if (behind.Length > 0) Console.WriteLine($"live lines: {behind.Length}, behind their first word {behind[behind.Length / 2]:0.0} s in the middle, {behind[^1]:0.0} s at most");
            }
            Console.WriteLine($"during the call: {meter}");
        }
        else
        {
            foreach (var (name, path) in new[] { ("mic.wav", args[2]), ("system.wav", args[3]) })
                if (File.Exists(path)) File.Copy(path, Path.Combine(folder, name));
        }

        string? Track(string name) => File.Exists(Path.Combine(folder, name)) ? Path.Combine(folder, name) : null;
        var watch = Stopwatch.StartNew();
        double? wordsDone = null;
        double sound = 0;
        var engine = new LocalTranscriptionEngine(speech, voices) { TellingVoicesApart = total => (wordsDone, sound) = (watch.Elapsed.TotalSeconds, total) };
        var measuring = new CancellationTokenSource();
        var measured = meter.FollowAsync(measuring.Token);
        var transcript = await engine.TranscribeAsync(new SessionAudio(folder, "harness", Track("mic.wav"), Track("system.wav"), null, 0, 0), CancellationToken.None);
        var all = watch.Elapsed.TotalSeconds;
        await measuring.CancelAsync();
        await measured;

        foreach (var line in transcript.Segments) Console.WriteLine($"[{TimeSpan.FromMilliseconds(line.StartMs):hh\\:mm\\:ss}] {line.Speaker}: {line.Text}");
        var notes = Path.Combine(folder, CallVoices.NotesFile);
        if (File.Exists(notes))
            foreach (var side in JsonSerializer.Deserialize<VoiceTracker.SideTurns[]>(File.ReadAllBytes(notes))!)
                foreach (var turn in side.Turns) Console.WriteLine($"turn {side.Name} {turn.Voice} {turn.StartMs} {turn.EndMs}");
        if (File.Exists(Path.Combine(folder, "transcribe.log"))) Console.WriteLine(File.ReadAllText(Path.Combine(folder, "transcribe.log")));
        Console.WriteLine($"in all: {meter}");
        Console.WriteLine(wordsDone is { } words_
            ? $"{sound:0} s of sound: words {words_:0.0} s, voices {all - words_:0.0} s, {(all - words_) / sound:P1} of the sound"
            : $"words {all:0.0} s, no voices");
        return 0;
    }

    /// <summary>Two files that grow as fast as time goes by.</summary>
    private sealed class GrowingCall(string folder, string microphone, string call) : ICallTracks
    {
        private bool over;
        public Stopwatch Clock { get; } = new();
        public event EventHandler? CaptureStarted;

        public (string Directory, IReadOnlyList<string> Microphone, IReadOnlyList<string> Call)? CallTracks() =>
            over ? null : (folder, Files("mic.wav"), Files("system.wav"));

        private string[] Files(string name) => File.Exists(Path.Combine(folder, name)) ? [Path.Combine(folder, name)] : [];

        public async Task PlayAsync(Meter meter)
        {
            var sources = new List<(WaveFileReader From, WaveFileWriter To, FileStream File)>();
            foreach (var (path, name) in new[] { (microphone, "mic.wav"), (call, "system.wav") })
            {
                if (!File.Exists(path)) continue;
                var reader = new WaveFileReader(path);
                var file = new FileStream(Path.Combine(folder, name), FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite);
                sources.Add((reader, new WaveFileWriter(file, reader.WaveFormat), file));
            }
            foreach (var (_, to, _) in sources) to.Flush();
            Clock.Start();
            CaptureStarted?.Invoke(this, EventArgs.Empty);
            using var measuring = new CancellationTokenSource();
            var measured = meter.FollowAsync(measuring.Token);
            var open = true;
            while (open)
            {
                await Task.Delay(200);
                open = false;
                foreach (var (from, to, _) in sources)
                {
                    var until = Math.Min(from.Length, (long)(Clock.Elapsed.TotalSeconds * from.WaveFormat.SampleRate) * from.WaveFormat.BlockAlign);
                    var piece = new byte[until - from.Position];
                    from.ReadExactly(piece);
                    to.Write(piece);
                    to.Flush();
                    open |= until < from.Length;
                }
            }
            await measuring.CancelAsync();
            await measured;
            over = true;
            // The writer leaves a stream it was given open.
            foreach (var (from, to, file) in sources) { from.Dispose(); to.Dispose(); file.Dispose(); }
        }
    }

    /// <summary>Processor time and memory of the two workers.</summary>
    private sealed class Meter
    {
        private readonly Dictionary<int, (string Kind, double Seconds, long Memory, long Own)> workers = [];

        public async Task FollowAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                Look();
                try { await Task.Delay(500, cancellationToken); }
                catch (OperationCanceledException) { Look(); return; }
            }
        }

        private void Look()
        {
            using var self = Process.GetCurrentProcess();
            foreach (var process in Process.GetProcessesByName(self.ProcessName))
            {
                using (process)
                {
                    try
                    {
                        if (process.Id == self.Id || process.MainModule?.FileName != Environment.ProcessPath || process.StartTime < self.StartTime) continue;
                        var known = workers.GetValueOrDefault(process.Id);
                        // Only one of them has the libraries in the folder "voices".
                        var kind = known.Kind == "voices" || process.Modules.Cast<ProcessModule>().Any(module => module.FileName.StartsWith(SherpaVoices.Folder)) ? "voices" : "words";
                        workers[process.Id] = (kind, process.TotalProcessorTime.TotalSeconds, Math.Max(known.Memory, process.PeakWorkingSet64), Math.Max(known.Own, process.PrivateMemorySize64));
                    }
                    catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
        }

        public override string ToString() => string.Join(", ", workers.Values.OrderBy(worker => worker.Kind)
            .Select(worker => $"{worker.Kind} {worker.Seconds:0.0} s of processor and {worker.Memory / 1e6:0} MB, {worker.Own / 1e6:0} of its own"));
    }
}
