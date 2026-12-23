using System.Collections.Concurrent;
using System.Threading.Channels;
using Kritzel.App;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>
/// The processing queue: one meeting at a time, in the order they were queued,
/// and every queued meeting knowing its place, on fake sessions in a temporary
/// recordings folder with an engine the test lets finish.
/// </summary>
public sealed class ProcessingQueueTests
{
    [Fact]
    public async Task Meetings_are_processed_one_after_another_in_the_order_they_were_queued()
    {
        await using var fixture = await Fixture.CreateAsync("c Retro", "a Weekly", "b Planung");
        // Queued in an order that is neither the folders' nor the alphabet's.
        foreach (var name in new[] { "c Retro", "a Weekly", "b Planung" }) fixture.Processor.Enqueue(fixture.Session(name));
        fixture.Processor.Start();
        foreach (var name in new[] { "c Retro", "a Weekly", "b Planung" })
        {
            Assert.Equal(name, await fixture.Engine.NextStarted());
            // Nothing else starts while this one is held.
            await Task.Delay(150);
            Assert.Equal(1, fixture.Engine.Running);
            fixture.Engine.Finish(name);
        }
        await fixture.UntilIdle();
        Assert.Equal(["c Retro", "a Weekly", "b Planung"], fixture.Engine.Order);
        Assert.Equal(1, fixture.Engine.MostAtOnce);
        foreach (var name in fixture.Names) Assert.True(File.Exists(Path.Combine(fixture.Session(name), "transcript.json")));
    }

    [Fact]
    public async Task Every_queued_meeting_knows_its_place_and_moves_up_when_the_one_ahead_is_done()
    {
        await using var fixture = await Fixture.CreateAsync("2026.01.01-0900 Weekly", "2026.01.01-1000 Retro", "2026.01.01-1100 Planung");
        var (first, second, third) = (fixture.Session(fixture.Names[0]), fixture.Session(fixture.Names[1]), fixture.Session(fixture.Names[2]));
        var changes = 0;
        fixture.Processor.QueueChanged += (_, _) => Interlocked.Increment(ref changes);
        foreach (var session in new[] { first, second, third }) fixture.Processor.Enqueue(session);
        Assert.Equal(3, changes);

        // Not started yet: all three wait, the first first.
        var queue = fixture.Processor.Queue;
        Assert.Null(queue.Active);
        Assert.Equal(["Weekly", "Retro", "Planung"], queue.Waiting.Select(session => session.Title));
        Assert.Equal(3, fixture.Processor.StatusFor(third)?.QueuePlace);

        fixture.Processor.Start();
        Assert.Equal(fixture.Names[0], await fixture.Engine.NextStarted());
        queue = fixture.Processor.Queue;
        Assert.Equal("Weekly", queue.Active?.Title);
        Assert.Equal("transcribing", queue.ActiveStatus?.Stage);
        Assert.NotNull(queue.ActiveStatus?.Progress);
        Assert.Equal(["Retro", "Planung"], queue.Waiting.Select(session => session.Title));
        Assert.Equal(0, fixture.Processor.StatusFor(first)?.QueuePlace);
        Assert.Equal(1, fixture.Processor.StatusFor(second)?.QueuePlace);
        Assert.Equal(2, fixture.Processor.StatusFor(third)?.QueuePlace);
        Assert.Equal(2, queue.PlaceOf(third));
        // Waiting meetings have no bar of their own: only the first in the queue fills one.
        Assert.Null(fixture.Processor.StatusFor(second)?.Progress);
        // A rescan, as on the slow clock, finds the meeting being processed unfinished,
        // and must not send it round again to the end of the line.
        fixture.Processor.Rescan();
        Assert.Equal(["Retro", "Planung"], fixture.Processor.Queue.Waiting.Select(session => session.Title));

        fixture.Engine.Finish(fixture.Names[0]);
        Assert.Equal(fixture.Names[1], await fixture.Engine.NextStarted());
        Assert.Null(fixture.Processor.StatusFor(first)?.QueuePlace);
        Assert.Equal(0, fixture.Processor.StatusFor(second)?.QueuePlace);
        Assert.Equal(1, fixture.Processor.StatusFor(third)?.QueuePlace);
        Assert.Equal("Retro", fixture.Processor.Queue.Active?.Title);

        fixture.Engine.Finish(fixture.Names[1]);
        fixture.Engine.Finish(fixture.Names[2]);
        await fixture.UntilIdle();
        Assert.Same(ProcessingQueue.Empty, fixture.Processor.Queue);
    }

    [Fact]
    public async Task A_meeting_cancelled_while_it_waits_leaves_the_queue_at_once_and_the_rest_keep_their_order()
    {
        await using var fixture = await Fixture.CreateAsync("a", "b", "c");
        foreach (var name in fixture.Names) fixture.Processor.Enqueue(fixture.Session(name));
        fixture.Processor.Start();
        Assert.Equal("a", await fixture.Engine.NextStarted());

        Assert.True(fixture.Processor.Cancel(fixture.Session("b")));
        Assert.Equal(["c"], fixture.Processor.Queue.Waiting.Select(session => session.Title));
        Assert.Equal("cancelled", fixture.Processor.StatusFor(fixture.Session("b"))?.Stage);
        Assert.False(fixture.Processor.StatusFor(fixture.Session("b"))?.IsBusy);
        Assert.Equal(1, fixture.Processor.StatusFor(fixture.Session("c"))?.QueuePlace);

        fixture.Engine.Finish("a");
        Assert.Equal("c", await fixture.Engine.NextStarted());
        fixture.Engine.Finish("c");
        await fixture.UntilIdle();
        Assert.Equal(["a", "c"], fixture.Engine.Order);
        Assert.False(File.Exists(Path.Combine(fixture.Session("b"), "transcript.json")));
    }

    [Fact]
    public async Task A_rescan_queues_the_oldest_meeting_first_and_Finish_joins_the_end()
    {
        await using var fixture = await Fixture.CreateAsync("2026.03.02-0900 Später", "2026.03.01-0900 Früher", "2026.03.01-1400 Mittag", "2026.02.01-0800 Fertigstellen");
        var finish = fixture.Session("2026.02.01-0800 Fertigstellen");
        // Cancelled once, so a rescan passes it by until Finish asks for it again.
        await File.WriteAllTextAsync(Path.Combine(finish, ProcessingCoordinator.CancelledMarker), "cancelled");
        fixture.Processor.Rescan();
        fixture.Processor.Finish(finish);
        Assert.Equal(["Früher", "Mittag", "Später", "Fertigstellen"], fixture.Processor.Queue.Waiting.Select(session => session.Title));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "kritzel-queue-order-tests", Guid.NewGuid().ToString("N"));
        private readonly HttpClient http = new();
        private AnalyticsService analytics = null!;
        public GatedEngine Engine { get; } = new();
        public ProcessingCoordinator Processor { get; private set; } = null!;
        public IReadOnlyList<string> Names { get; private set; } = [];
        private string Recordings => Path.Combine(root, "recordings");

        public string Session(string name) => Path.Combine(Recordings, name);

        /// <param name="names">The session folders; the title of each is what follows the date and time, or the whole name.</param>
        public static async Task<Fixture> CreateAsync(params string[] names)
        {
            var fixture = new Fixture { Names = names };
            var settings = AppSettings.CreateConservative(fixture.root);
            settings.RecordingsDirectory = fixture.Recordings;
            settings.Transcription.Engine = "parakeet";
            settings.SpeakerNames.Enabled = false;
            settings.Summary.Enabled = false;
            foreach (var name in names)
            {
                var directory = fixture.Session(name);
                Directory.CreateDirectory(directory);
                var title = name.Length > 16 && name[4] == '.' ? name[16..] : name;
                await File.WriteAllTextAsync(Path.Combine(directory, "meta.json"), System.Text.Json.JsonSerializer.Serialize(new { title }));
                await File.WriteAllBytesAsync(Path.Combine(directory, "source.wav"), [1]);
                await File.WriteAllTextAsync(Path.Combine(directory, "processing.json"), "{\"hook_ran\":true}");
            }
            var models = new ModelManager(fixture.root, fixture.http, fixture.root);
            Directory.CreateDirectory(models.ModelDirectory);
            Directory.CreateDirectory(Path.Combine(fixture.root, "local-runtime"));
            await File.WriteAllBytesAsync(Path.Combine(fixture.root, "local-runtime", "transcribe-cli.exe"), []);
            await File.WriteAllBytesAsync(models.ModelPath("parakeet"), []);
            fixture.analytics = new AnalyticsService(fixture.root, () => settings, () => false, fixture.http);
            fixture.Processor = new(() => settings, () => true, new SecretStore(), models, fixture.http, fixture.analytics,
                (_, _) => fixture.Engine);
            return fixture;
        }

        /// <summary>Until the queue has nothing left, neither working nor waiting.</summary>
        public async Task UntilIdle()
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Processor.IsBusy)
            {
                Assert.True(DateTime.UtcNow < deadline, "The queue did not drain.");
                await Task.Delay(20);
            }
        }

        public async ValueTask DisposeAsync()
        {
            Engine.FinishAll();
            await Processor.DisposeAsync();
            await analytics.DisposeAsync();
            http.Dispose();
            try { Directory.Delete(root, true); }
            catch (IOException) { }
        }
    }

    /// <summary>An engine that holds every transcription until the test lets that meeting finish, and counts how many run at once.</summary>
    private sealed class GatedEngine : ITranscriptionEngine
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource> gates = new();
        private readonly Channel<string> started = Channel.CreateUnbounded<string>();
        private readonly ConcurrentQueue<string> order = new();
        private int running;
        private int mostAtOnce;
        private bool all;

        public string Name => "parakeet";
        public int Running => Volatile.Read(ref running);
        public int MostAtOnce => Volatile.Read(ref mostAtOnce);
        public string[] Order => [.. order];

        public async Task<string> NextStarted() =>
            await started.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        public void Finish(string name) => Gate(name).TrySetResult();

        public void FinishAll()
        {
            all = true;
            foreach (var gate in gates.Values) gate.TrySetResult();
        }

        private TaskCompletionSource Gate(string name)
        {
            var gate = gates.GetOrAdd(name, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            if (all) gate.TrySetResult();
            return gate;
        }

        public async Task<TranscriptDocument> TranscribeAsync(SessionAudio audio, CancellationToken cancellationToken)
        {
            var name = Path.GetFileName(audio.Directory);
            var now = Interlocked.Increment(ref running);
            int most;
            while (now > (most = Volatile.Read(ref mostAtOnce)) && Interlocked.CompareExchange(ref mostAtOnce, now, most) != most) { }
            order.Enqueue(name);
            started.Writer.TryWrite(name);
            try { await Gate(name).Task.WaitAsync(cancellationToken); }
            finally { Interlocked.Decrement(ref running); }
            return new("parakeet", "parakeet", DateTimeOffset.UtcNow, [new(0, 1000, $"Transcript of {name}", "me")]);
        }
    }
}
