using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Kritzel.App;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>
/// A processing queue over folders of its own, with an engine that hears what the
/// test says and an Ollama that answers what the test says. Nothing leaves the computer.
/// </summary>
internal sealed class ProcessingWorld : IAsyncDisposable
{
    private readonly HttpClient http;
    private readonly ConcurrentQueue<ProcessingStatus> statuses = new();

    public ProcessingWorld(Action<AppSettings>? change = null, Func<ProcessingWorld, HttpClient, ProcessingCoordinator>? create = null)
    {
        Directory.CreateDirectory(Recordings);
        Settings = AppSettings.CreateDefault(Root);
        Settings.RecordingsDirectory = Recordings;
        Settings.SpeakerNames.Enabled = false;
        TestOllama.Use(Settings);
        change?.Invoke(Settings);
        Model = new TestOllama((system, prompt) => Answer(system, prompt));
        Removed = new RemovedTalkStore(Path.Combine(Data, "removed"), Clock);
        http = new HttpClient(Model);
        Queue = create?.Invoke(this, http) ?? Coordinator(http);
        Queue.StatusChanged += (_, status) => statuses.Enqueue(status);
    }

    public string Root { get; } = Directory.CreateTempSubdirectory("kritzel-processing-").FullName;
    public string Recordings => Path.Combine(Root, "recordings");
    public string Data => Path.Combine(Root, "data");
    public string Templates => Path.Combine(Data, "templates");
    public AppSettings Settings { get; }
    public TestOllama Model { get; }
    public TestClock Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 15, 30, 0, TimeSpan.FromHours(1)), TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"));
    public RemovedTalkStore Removed { get; }
    public ProcessingCoordinator Queue { get; }
    public Func<string, string, string> Answer { get; set; } = (_, _) => "The note";
    public Func<SessionAudio, TranscriptDocument> Hears { get; set; } = _ => throw new InvalidOperationException("Nothing to hear in this test.");
    public IEnumerable<ProcessingStatus> Statuses => statuses;

    public ProcessingCoordinator Coordinator(HttpClient client) => new(() => Settings, () => true, new SecretStore(),
        TestSpeech.Models(Data, client), client, new TestSpeech.Unused(), (_, _) => new Engine(this), templates: Templates, removed: Removed, time: Clock);

    internal sealed class Engine(ProcessingWorld world) : ITranscriptionEngine
    {
        public string Name => "local";
        public string Model => "parakeet";
        public Task<TranscriptDocument> TranscribeAsync(SessionAudio audio, CancellationToken cancellationToken) => Task.FromResult(world.Hears(audio));
    }

    public string Session(string title, int day = 1)
    {
        var started = new DateTimeOffset(2026, 12, day, 9, 0, 0, TimeSpan.FromHours(1));
        var directory = Path.Combine(Recordings, $"2026.12.{day:00}-0900 {title}");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "meta.json"), JsonSerializer.Serialize(new { started, ended = started.AddMinutes(10), duration_seconds = 600, title, trigger = "manual" }));
        return directory;
    }

    /// <summary>A meeting that is transcribed already, and has had its turn with the on_stop command.</summary>
    public async Task<string> TranscribedAsync(string title, IReadOnlyList<TranscriptSegment> segments, string? summary = null, int day = 1)
    {
        var directory = Session(title, day);
        await TranscriptWriter.WriteAsync(directory, title, new TranscriptDocument("local", "parakeet", new DateTimeOffset(2026, 12, day, 10, 0, 0, TimeSpan.Zero), segments));
        File.WriteAllText(Path.Combine(directory, "speakers.off"), "disabled");
        File.WriteAllText(Path.Combine(directory, "processing.json"), """{"hook_ran":true}""");
        if (summary is not null) File.WriteAllText(Path.Combine(directory, "summary.md"), summary);
        return directory;
    }

    /// <summary>Waits until the queue has done with the session, and gives back what it said last.</summary>
    public async Task<ProcessingStatus> SettledAsync(string directory, Action start)
    {
        statuses.Clear();
        start();
        Queue.Start();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < until)
        {
            if (statuses.LastOrDefault(status => status.SessionDirectory == directory) is { IsBusy: false } last && Queue.StatusFor(directory) is { IsBusy: false }) return last;
            await Task.Delay(20);
        }
        throw new TimeoutException("The queue did not get done: " + string.Join(", ", statuses.Select(status => status.Stage + " " + status.Message)));
    }

    public Task<ProcessingStatus> ProcessAsync(string directory) => SettledAsync(directory, () => Queue.Enqueue(directory));

    public static string Read(string directory, string name) => File.ReadAllText(Path.Combine(directory, name));
    public static bool Has(string directory, string name) => File.Exists(Path.Combine(directory, name));

    public async ValueTask DisposeAsync()
    {
        await Queue.DisposeAsync();
        Removed.Dispose();
        http.Dispose();
        Directory.Delete(Root, true);
    }
}
