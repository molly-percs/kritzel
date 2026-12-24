using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Kritzel.App;
using Kritzel.App.Speech;
using Kritzel.Core.Captions;
using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using NAudio.Wave;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>Private talk on its whole way through the queue: from the recording to the summary, the copies and the page in OneNote.</summary>
public sealed class PrivateTalkProcessingTests : IAsyncDisposable
{
    /// <summary>A word that is said in the private passage and nowhere else.</summary>
    private const string Sentinel = "Zwetschgenkuchen";

    /// <summary>What no line about removed private talk may leave out.</summary>
    private const string Hint = ". Private talk can be missed, read the transcript before passing it on";

    private static readonly TranscriptSegment[] Talk =
    [
        new(0, 1500, $"Am Sonntag gab es {Sentinel} bei meiner Schwester", "them"),
        new(1500, 2000, "Klingt gut", "me"),
        new(3000, 5000, "Der Vertrag geht heute noch raus, danach melde ich mich beim Einkauf", "me"),
        new(5000, 7000, "Gut, dann stelle ich den neuen Zeitplan morgen allen im Team vor", "them"),
        new(8000, 9000, $"Vom {Sentinel} ist etwas da", "them"),
    ];

    private static readonly string[] Work = [Talk[2].Text, Talk[3].Text];

    private readonly ProcessingWorld world;
    private readonly List<string> pages = [];
    private readonly ConcurrentQueue<string> cleared = new();
    private readonly IDisposable english = Localized.Use(InterfaceLanguage.English);
    private (int From, int To)[] found = [(1, 2), (5, 5)];
    private Func<string, string>? privateAnswer;

    public PrivateTalkProcessingTests()
    {
        world = new ProcessingWorld(settings =>
        {
            settings.KeepAudio = true;
            settings.PrivateTalk.Enabled = true;
            settings.Export.Folder = Path.Combine(Path.GetDirectoryName(settings.RecordingsDirectory)!, "copies");
            settings.Export.SummaryFolder = Path.Combine(Path.GetDirectoryName(settings.RecordingsDirectory)!, "notes");
            settings.Export.OneNote = true;
            settings.Export.OneNoteSection = "Meetings";
        });
        world.Hears = _ => new TranscriptDocument("local", "parakeet", world.Clock.Now, Talk);
        world.Answer = (system, prompt) => system == PrivateTalkPrompt.System ? privateAnswer?.Invoke(prompt) ?? Found(prompt, found) : "# Der Vertrag geht raus";
        world.Queue.CreateOneNotePage = (section, title, when, markdown) =>
        {
            lock (pages) pages.Add(string.Join('\n', section, title, when, markdown));
            return Task.CompletedTask;
        };
        world.Queue.LiveTextRemoved += (_, directory) => cleared.Enqueue(directory);
    }

    public async ValueTask DisposeAsync()
    {
        await world.DisposeAsync();
        english.Dispose();
    }

    private static string Found(string prompt, params (int From, int To)[] ranges)
    {
        var lines = prompt.ReplaceLineEndings("\n").Split('\n');
        return JsonSerializer.Serialize(new
        {
            seen = new[] { lines[Array.IndexOf(lines, "") + 1], lines[^1] },
            remove = ranges.Select(range => new { from = range.From, to = range.To, kind = "small_talk", confidence = "high" }),
        });
    }

    /// <summary>A recording as it lies there when the call ends, with everything that was noted during it.</summary>
    private string Recorded(string title = "Einkauf", int day = 1, int microphoneMs = 0, int systemMs = 0)
    {
        var directory = world.Session(title, day);
        var meta = JsonSerializer.Deserialize<Dictionary<string, object>>(ProcessingWorld.Read(directory, "meta.json"))!;
        meta["start_offset_ms"] = new { mic = microphoneMs, system = systemMs };
        File.WriteAllText(Path.Combine(directory, "meta.json"), JsonSerializer.Serialize(meta));
        Tone(Path.Combine(directory, "mic.wav"), 10);
        Tone(Path.Combine(directory, "system.wav"), 10);
        Leave(directory);
        return directory;
    }

    private static void Leave(string directory)
    {
        File.WriteAllText(Path.Combine(directory, CallTranscriber.NotesFile), $"{{\"text\":\"{Sentinel}\"}}");
        File.WriteAllText(Path.Combine(directory, CallVoices.NotesFile), $"{{\"text\":\"{Sentinel}\"}}");
        // What the cloud services leave while they work.
        File.WriteAllText(Path.Combine(directory, ".cache-assemblyai-0123456789abcdef.json"), $"{{\"text\":\"{Sentinel}\"}}");
        File.WriteAllText(Path.Combine(directory, ".assemblyai-job.json"), $"{{\"text\":\"{Sentinel}\"}}");
        File.WriteAllText(Path.Combine(directory, CaptionLog.FileName), string.Concat(new[]
        {
            new CaptionEvent(1400, "1", "Mia Beispiel", $"Am Sonntag gab es {Sentinel} bei meiner Schwester."),
            new CaptionEvent(20_000, "2", "Mia Beispiel", "Bis morgen"),
        }.Select(caption => CaptionLog.Format(caption) + "\n")));
    }

    private static void Tone(string path, int seconds)
    {
        using var writer = new WaveFileWriter(path, new WaveFormat(16_000, 16, 1));
        for (var index = 0; index < seconds * 16_000; index++) writer.WriteSample((float)Math.Sin(index * 2 * Math.PI * 440 / 16_000) * 0.3f);
    }

    /// <summary>The loudest sample of a tenth of a second of the kept sound, by channel.</summary>
    private static (float Microphone, float Call) Loudness(string directory, int atMs)
    {
        using var reader = new AudioFileReader(Path.Combine(directory, "audio.m4a"));
        reader.CurrentTime = TimeSpan.FromMilliseconds(atMs);
        var buffer = new float[reader.WaveFormat.SampleRate / 10 * 2];
        var read = reader.ToSampleProvider().Read(buffer.AsSpan());
        var (left, right) = (0f, 0f);
        for (var index = 0; index + 1 < read; index += 2) (left, right) = (Math.Max(left, Math.Abs(buffer[index])), Math.Max(right, Math.Abs(buffer[index + 1])));
        return (left, right);
    }

    private static void AssertSilent(string directory, params int[] atMs) => Assert.All(atMs, at =>
    {
        var (microphone, call) = Loudness(directory, at);
        Assert.True(microphone < 0.02 && call < 0.02, $"{at} ms: {microphone} {call}");
    });

    /// <summary>The tone is on both tracks, and outside a cut both are heard.</summary>
    private static void AssertHeard(string directory, params int[] atMs) => Assert.All(atMs, at =>
    {
        var (microphone, call) = Loudness(directory, at);
        Assert.True(microphone > 0.1 && call > 0.1, $"{at} ms: {microphone} {call}");
    });

    /// <summary>Everything outside the encrypted files that holds the word: files, their names, the pages in OneNote and what the queue said.</summary>
    private string[] Leaks()
    {
        var files = Directory.EnumerateFiles(world.Root, "*", SearchOption.AllDirectories)
            .Where(path => !path.EndsWith(".bin", StringComparison.Ordinal) || Path.GetDirectoryName(path) != Path.Combine(world.Data, "removed"))
            .Where(path =>
            {
                var bytes = File.ReadAllBytes(path);
                return Holds(path + Encoding.UTF8.GetString(bytes) + Encoding.Unicode.GetString(bytes));
            }).Select(path => Path.GetRelativePath(world.Root, path));
        lock (pages)
            return [.. files, .. pages.Where(Holds).Select(_ => "OneNote"), .. world.Statuses.Where(status => Holds(status.Message)).Select(status => status.Stage)];

        static bool Holds(string text) => text.Contains(Sentinel, StringComparison.OrdinalIgnoreCase);
    }

    private static TranscriptDocument Transcript(string directory) => JsonSerializer.Deserialize<TranscriptDocument>(ProcessingWorld.Read(directory, "transcript.json"))!;

    private static IEnumerable<string> Lines(string directory) => Transcript(directory).Segments.Select(segment => segment.Text);

    private static string Line(string directory) => PrivateTalkStatus.Read(directory)?.Text ?? "";

    private int Asked(bool aboutPrivateTalk)
    {
        lock (world.Model.Asked) return world.Model.Asked.Count(request => request.System == PrivateTalkPrompt.System == aboutPrivateTalk);
    }

    private string[] Copies => Directory.Exists(world.Settings.Export.Folder) ? Directory.GetFiles(world.Settings.Export.Folder!) : [];

    /// <summary>While it is open whether private talk may stay, nothing that would carry it further has run.</summary>
    private void AssertHeldBack(string directory)
    {
        Assert.Equal(Talk.Select(segment => segment.Text), Lines(directory));
        Assert.Equal(0, Asked(aboutPrivateTalk: false));
        Assert.False(ProcessingWorld.Has(directory, "summary.md"));
        Assert.False(ProcessingWorld.Has(directory, "speakers.off"));
        Assert.Empty(Copies);
        Assert.Empty(pages);
        Assert.False(ProcessingCoordinator.Ledger(directory).HookRan);
        Assert.True(PrivateTalkStatus.Read(directory)!.HoldsBack);
        Assert.DoesNotContain("removed", Line(directory));
    }

    private void AssertDone(string directory)
    {
        Assert.Equal(Work, Lines(directory));
        Assert.Empty(Leaks());
        Assert.True(ProcessingWorld.Has(directory, "summary.md"));
        Assert.True(ProcessingCoordinator.Ledger(directory).HookRan);
        Assert.Single(pages);
        Assert.Contains(Work[0], File.ReadAllText(Assert.Single(Copies)));
        Assert.Equal(PrivateTalkState.Removed, PrivateTalkStatus.Read(directory)!.State);
        foreach (var file in new[] { "mic.wav", "system.wav", ".archive.wav", "private.deferred", "private.failed", "private.ask", "private.requested", "private.off" })
            Assert.False(ProcessingWorld.Has(directory, file), file);
        lock (world.Model.Asked) Assert.DoesNotContain(world.Model.Asked, request => request.System != PrivateTalkPrompt.System && request.Prompt.Contains(Sentinel));
    }

    // MARK: a new meeting

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_private_is_in_nothing_kritzel_leaves_of_a_meeting(bool keepAudio)
    {
        world.Settings.KeepAudio = keepAudio;
        var directory = Recorded();
        var early = false;
        privateAnswer = prompt =>
        {
            // The promise: until the answer is there, there is no transcript, not even for a second.
            early = ProcessingWorld.Has(directory, "transcript.json") || ProcessingWorld.Has(directory, "transcript.md");
            return Found(prompt, found);
        };
        Assert.Equal("complete", (await world.ProcessAsync(directory)).Stage);

        Assert.False(early);
        AssertDone(directory);
        Assert.Equal("2 private passages removed" + Hint, Line(directory));
        Assert.Equal([directory], cleared);
        Assert.Contains("private", world.Statuses.Select(status => status.Stage));
        Assert.Equal(keepAudio, ProcessingWorld.Has(directory, "audio.m4a"));
        Assert.Equal(keepAudio, ProcessingWorld.Has(directory, CaptionLog.FileName));
        if (!keepAudio) return;
        AssertSilent(directory, 200, 1200, 1700, 8200, 8700);
        AssertHeard(directory, 3500, 4500, 6000, 7500);
    }

    [Fact]
    public async Task Where_nothing_is_private_the_meeting_is_as_always_and_says_it_was_checked()
    {
        found = [];
        var directory = Recorded();
        await world.ProcessAsync(directory);
        Assert.Equal(Talk.Select(segment => segment.Text), Lines(directory));
        Assert.Equal("Checked for private talk, nothing removed" + Hint, Line(directory));
        Assert.False(ProcessingWorld.Has(directory, "mic.wav"));
        Assert.Single(Copies);
        AssertHeard(directory, 200, 8200);
        Assert.False(Directory.Exists(Path.Combine(world.Data, "removed")));
    }

    [Fact]
    public async Task With_the_switch_off_nothing_is_asked_and_nothing_is_left()
    {
        world.Settings.PrivateTalk.Enabled = false;
        var directory = Recorded();
        await world.ProcessAsync(directory);
        Assert.Equal(0, Asked(aboutPrivateTalk: true));
        Assert.Equal(Talk.Select(segment => segment.Text), Lines(directory));
        // The files 1.2.0 leaves of such a meeting, and in processing.json the fields it had.
        Assert.Equal([".assemblyai-job.json", ".cache-assemblyai-0123456789abcdef.json", "audio.m4a", CaptionLog.FileName, "meta.json", "processing.json", "speakers.json", "speakers.off", "summary.md", "transcript.json", "transcript.md"],
            Directory.GetFiles(directory).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal));
        using var ledger = JsonDocument.Parse(ProcessingWorld.Read(directory, "processing.json"));
        Assert.Equal(["transcribe_attempts", "names_attempts", "summary_attempts", "hook_ran", "names_asked", "last_error"], ledger.RootElement.EnumerateObject().Select(item => item.Name));
        Assert.False(Directory.Exists(Path.Combine(world.Data, "removed")));
        Assert.DoesNotContain("private", world.Statuses.Select(status => status.Stage));
        Assert.Empty(cleared);
        Assert.Null(PrivateTalkStatus.Read(directory));
    }

    [Fact]
    public async Task The_model_is_told_what_kind_of_meeting_it_is_when_that_is_known()
    {
        world.Settings.Summary.MeetingTypes = true;
        await world.ProcessAsync(Recorded("Interview Backend", day: 2));
        await world.ProcessAsync(Recorded("Einkauf", day: 3));
        lock (world.Model.Asked)
            Assert.Equal([true, false], world.Model.Asked.Where(request => request.System == PrivateTalkPrompt.System).Select(request => request.Prompt.Contains("Type of meeting: ")));
    }

    // MARK: when it does not work

    [Fact]
    public async Task Without_an_answer_everything_waits_and_is_done_once_there_is_one()
    {
        var directory = Recorded();
        privateAnswer = _ => throw new HttpRequestException("no route");
        Assert.Equal("deferred", (await world.ProcessAsync(directory)).Stage);
        AssertHeldBack(directory);
        Assert.StartsWith("Private talk is still in this transcript: ", Line(directory));
        // The tracks are needed to make a silent file, and there is no compressed one that holds everything.
        Assert.True(ProcessingWorld.Has(directory, "mic.wav"));
        Assert.False(ProcessingWorld.Has(directory, "audio.m4a"));

        privateAnswer = null;
        Assert.Equal("complete", (await world.SettledAsync(directory, world.Queue.Rescan)).Stage);
        AssertDone(directory);
        AssertSilent(directory, 200, 1700, 8500);
        AssertHeard(directory, 4000, 7500);
    }

    [Fact]
    public async Task Without_kept_sound_it_goes_at_once_even_while_the_check_waits()
    {
        world.Settings.KeepAudio = false;
        var directory = Recorded();
        privateAnswer = _ => throw new HttpRequestException("no route");
        await world.ProcessAsync(directory);
        AssertHeldBack(directory);
        Assert.False(ProcessingWorld.Has(directory, "mic.wav"));
        privateAnswer = null;
        await world.SettledAsync(directory, world.Queue.Rescan);
        AssertDone(directory);
    }

    [Fact]
    public async Task After_five_answers_nobody_can_use_it_gives_up_and_goes_on_waiting()
    {
        var directory = Recorded();
        privateAnswer = _ => $"I would cut {Sentinel}.";
        for (var attempt = 1; attempt < ProcessingCoordinator.LanguageModelAttemptLimit; attempt++)
        {
            Assert.Equal("deferred", (await world.ProcessAsync(directory)).Stage);
            Assert.Equal(attempt, ProcessingCoordinator.Ledger(directory).PrivateAttempts);
        }
        Assert.Equal("failed", (await world.ProcessAsync(directory)).Stage);
        AssertHeldBack(directory);
        Assert.True(ProcessingWorld.Has(directory, PrivateTalkFiles.Failed));
        Assert.DoesNotContain(Sentinel, ProcessingWorld.Read(directory, "transcribe.log"));

        // Neither a rescan nor another reason to look at the meeting asks again or lets it pass.
        var asked = Asked(aboutPrivateTalk: true);
        world.Queue.Rescan();
        Assert.Null(world.Queue.Queue.PlaceOf(directory));
        await world.ProcessAsync(directory);
        Assert.Equal(asked, Asked(aboutPrivateTalk: true));
        AssertHeldBack(directory);

        privateAnswer = null;
        Assert.Equal("complete", (await world.SettledAsync(directory, () => world.Queue.Finish(directory))).Stage);
        AssertDone(directory);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Used_as_it_is_or_with_the_switch_off_again_the_meeting_goes_on_uncut(bool answered)
    {
        var directory = Recorded();
        privateAnswer = _ => throw new HttpRequestException("no route");
        await world.ProcessAsync(directory);
        if (!answered) world.Settings.PrivateTalk.Enabled = false;
        Assert.Equal("complete", (await world.SettledAsync(directory, () =>
        {
            if (answered) world.Queue.AnswerPrivateTalk(directory, remove: false);
            else world.Queue.Rescan();
        })).Stage);
        Assert.Equal(Talk.Select(segment => segment.Text), Lines(directory));
        Assert.True(ProcessingWorld.Has(directory, "summary.md"));
        Assert.Single(Copies);
        Assert.Equal("", Line(directory));
        Assert.False(ProcessingWorld.Has(directory, "mic.wav"));
        AssertHeard(directory, 200, 8500);
    }

    [Fact]
    public async Task With_no_service_chosen_the_meeting_goes_on_and_says_that_nothing_was_removed()
    {
        world.Settings.Summary.Backend = "none";
        var directory = Recorded();
        Assert.Equal("complete", (await world.ProcessAsync(directory)).Stage);
        Assert.Empty(world.Model.Asked);
        Assert.Equal(Talk.Select(segment => segment.Text), Lines(directory));
        Assert.Equal("Private talk was not removed, no language model is chosen", Line(directory));
        Assert.Single(Copies);
        Assert.True(ProcessingWorld.Has(directory, "audio.m4a"));
    }

    [Fact]
    public async Task A_service_that_is_gone_while_a_meeting_waits_does_not_hold_it_for_ever()
    {
        var directory = Recorded();
        privateAnswer = _ => throw new HttpRequestException("no route");
        await world.ProcessAsync(directory);
        world.Settings.PrivateTalk.Backend = "none";
        await world.SettledAsync(directory, world.Queue.Rescan);
        Assert.Equal(PrivateTalkState.NoService, PrivateTalkStatus.Read(directory)!.State);
        Assert.True(ProcessingWorld.Has(directory, "summary.md"));
        Assert.False(ProcessingWorld.Has(directory, "mic.wav"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task So_much_private_talk_goes_only_when_somebody_says_so(bool remove)
    {
        found = [(1, 3), (5, 5)];
        var directory = Recorded();
        var status = await world.ProcessAsync(directory);
        Assert.Equal("asked", status.Stage);
        Assert.Matches("^\\d\\d % of this meeting looks private$", status.Message);
        AssertHeldBack(directory);
        Assert.DoesNotContain(Sentinel, ProcessingWorld.Read(directory, PrivateTalkFiles.Question));
        world.Queue.Rescan();
        Assert.Null(world.Queue.Queue.PlaceOf(directory));

        await world.SettledAsync(directory, () => world.Queue.AnswerPrivateTalk(directory, remove));
        // The answer is enough. The model is not asked a second time.
        Assert.Equal(1, Asked(aboutPrivateTalk: true));
        Assert.True(ProcessingWorld.Has(directory, "summary.md"));
        Assert.Single(Copies);
        Assert.False(ProcessingWorld.Has(directory, PrivateTalkFiles.Question));
        if (!remove)
        {
            Assert.Equal(Talk.Select(segment => segment.Text), Lines(directory));
            Assert.Equal("", Line(directory));
            return;
        }
        Assert.Equal([Talk[3].Text], Lines(directory));
        Assert.Empty(Leaks());
        AssertSilent(directory, 200, 4000, 8500);
        AssertHeard(directory, 6000);
    }

    [Fact]
    public async Task Cancelled_while_it_is_looked_for_there_is_no_transcript_to_find_it_in()
    {
        var directory = Recorded();
        privateAnswer = prompt =>
        {
            world.Queue.Cancel(directory);
            return Found(prompt, found);
        };
        Assert.Equal("cancelled", (await world.ProcessAsync(directory)).Stage);
        Assert.False(ProcessingWorld.Has(directory, "transcript.json"));
        privateAnswer = null;
        await world.SettledAsync(directory, () => world.Queue.Finish(directory));
        AssertDone(directory);
    }

    // MARK: crashes

    private sealed class Crash : Exception;

    public static TheoryData<string> Steps() => new(Enum.GetNames<PrivateTalkStep>());

    [Theory]
    [MemberData(nameof(Steps))]
    public async Task Stopped_after_any_step_the_next_pass_finishes_before_anything_else_reads_the_meeting(string step)
    {
        var directory = Recorded();
        var crashed = false;
        world.Queue.PrivateTalk!.Done = done =>
        {
            if (crashed || done.ToString() != step) return;
            crashed = true;
            throw new Crash();
        };
        Assert.Equal("deferred", (await world.ProcessAsync(directory)).Stage);
        Assert.True(crashed);
        Assert.Equal(0, Asked(aboutPrivateTalk: false));
        Assert.Empty(Copies);
        if (ProcessingWorld.Has(directory, "transcript.json")) Assert.Equal(PrivateTalkState.Unfinished, PrivateTalkStatus.Read(directory)!.State);

        await world.SettledAsync(directory, world.Queue.Rescan);
        AssertDone(directory);
        AssertSilent(directory, 200, 1700, 8500);
        AssertHeard(directory, 4000, 7500);
    }

    // MARK: a meeting that is done already

    /// <summary>A meeting from before the check: the tracks began 300 and 900 ms after the recording, and the kept sound begins with the first of them.</summary>
    private async Task<string> OlderAsync(string summary = $"Es gab {Sentinel}.")
    {
        world.Settings.PrivateTalk.Enabled = false;
        var directory = Recorded(microphoneMs: 300, systemMs: 900);
        await world.ProcessAsync(directory);
        world.Settings.PrivateTalk.Enabled = true;
        // Copies that were filed cannot be cut, which is why the test forgets them here.
        foreach (var copy in Copies) File.Delete(copy);
        lock (pages) pages.Clear();
        lock (world.Model.Asked) world.Model.Asked.Clear();
        Leave(directory);
        File.WriteAllText(Path.Combine(directory, "summary.md"), summary);
        await TranscriptWriter.WriteAsync(Path.Combine(directory, "transcripts", "aaaa"), "Einkauf", new TranscriptDocument("assemblyai", "best", DateTimeOffset.UnixEpoch,
            [new(0, 1400, $"am sonntag gab es {Sentinel}", "them A"), new(3500, 4900, "der vertrag geht heute raus", "me")]));
        File.WriteAllText(Path.Combine(directory, "transcripts", "aaaa", "summary.md"), $"Es gab {Sentinel}.");
        return directory;
    }

    [Fact]
    public async Task An_older_meeting_is_cut_only_when_asked_for_and_then_in_everything_that_is_left_of_it()
    {
        var directory = await OlderAsync();
        // Switching it on asks nothing about what is done.
        world.Queue.Rescan();
        Assert.Null(world.Queue.Queue.PlaceOf(directory));
        Assert.Null(PrivateTalkStatus.Read(directory));

        Assert.Equal("complete", (await world.SettledAsync(directory, () => world.Queue.RemovePrivateTalk(directory))).Stage);
        Assert.Equal(Work, Lines(directory));
        Assert.Empty(Leaks());
        Assert.Contains("der vertrag geht heute raus", ProcessingWorld.Read(directory, "transcripts/aaaa/transcript.md"));
        Assert.Equal("# Der Vertrag geht raus", ProcessingWorld.Read(directory, "summary.md").Trim());
        Assert.Equal("2 private passages removed. Copies already filed stay as they are" + Hint, Line(directory));
        // Not filed a second time.
        Assert.Empty(Copies);
        Assert.Empty(pages);
        Assert.Equal([directory], cleared);
    }

    [Fact]
    public async Task Where_it_is_not_known_when_the_sound_began_more_is_silent_rather_than_less()
    {
        var directory = await OlderAsync();
        await world.SettledAsync(directory, () => world.Queue.RemovePrivateTalk(directory));
        // The second passage is 8 to 9 s. It lies at 7.7 s if the transcript counts from the start of
        // the recording and at 8 s if it counts from the first track, and 900 ms more on both sides are silent.
        AssertSilent(directory, 100, 1700, 2600, 7300, 7700, 8900, 9600);
        AssertHeard(directory, 3500, 6500);
    }

    [Fact]
    public async Task With_summaries_off_the_old_summary_stays_and_the_line_says_so()
    {
        var directory = await OlderAsync("An old note.");
        world.Settings.PrivateTalk.Backend = "ollama";
        world.Settings.Summary.Enabled = false;
        await world.SettledAsync(directory, () => world.Queue.RemovePrivateTalk(directory));
        Assert.Equal(Work, Lines(directory));
        Assert.Equal("An old note.", ProcessingWorld.Read(directory, "summary.md"));
        Assert.Equal("2 private passages removed. The summary is older and may still contain them" + Hint, Line(directory));
    }

    [Fact]
    public async Task Sound_that_cannot_be_silenced_is_said_and_tried_again()
    {
        var directory = await OlderAsync();
        using (new FileStream(Path.Combine(directory, "audio.m4a"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var status = await world.SettledAsync(directory, () => world.Queue.RemovePrivateTalk(directory));
            Assert.Equal("deferred", status.Stage);
            Assert.StartsWith("Private passages were cut from the transcript, but are still in the kept sound", status.Message);
            Assert.Equal(status.Message, Line(directory));
            // Nothing that reads the transcript has to wait for the sound.
            Assert.Equal(Work, Lines(directory));
            Assert.Equal("# Der Vertrag geht raus", ProcessingWorld.Read(directory, "summary.md").Trim());
            Assert.Empty(Leaks());
        }
        await world.SettledAsync(directory, world.Queue.Rescan);
        Assert.StartsWith("2 private passages removed", Line(directory));
        AssertSilent(directory, 700, 8500);
    }

    [Fact]
    public async Task A_new_transcript_is_checked_again_and_the_one_before_it_is_cut_as_well()
    {
        found = [];
        var directory = Recorded();
        await world.ProcessAsync(directory);
        Assert.Contains(Sentinel, ProcessingWorld.Read(directory, "transcript.json"));
        foreach (var copy in Copies) File.Delete(copy);
        lock (pages) pages.Clear();

        found = [(1, 2), (5, 5)];
        await world.Queue.RetranscribeAsync(directory, "parakeet");
        await world.SettledAsync(directory, () => { });
        Assert.Equal(Work, Lines(directory));
        Assert.Empty(Leaks());
        Assert.Single(Directory.GetDirectories(Path.Combine(directory, "transcripts")));
        AssertSilent(directory, 200, 1700, 8500);
    }

    [Fact]
    public async Task A_typed_name_does_not_follow_its_letter_into_another_number_of_voices()
    {
        found = [];
        TranscriptDocument Voices(params string[] labels) => new("local", "parakeet", world.Clock.Now,
            labels.Select((label, index) => new TranscriptSegment(index * 1000, index * 1000 + 900, Work[0], label)).ToArray()) { VoicesTold = true };
        world.Hears = _ => Voices("me", "them A", "them B");
        var directory = Recorded();
        await world.ProcessAsync(directory);
        await world.Queue.SetSpeakerNameAsync(directory, "me", "Sam");
        await world.Queue.SetSpeakerNameAsync(directory, "them B", "Ben");

        world.Hears = _ => Voices("me", "them B", "them A");
        await world.Queue.RetranscribeAsync(directory, "parakeet");
        await world.SettledAsync(directory, () => { });
        Assert.Contains("Ben", ProcessingWorld.Read(directory, "transcript.md"));

        world.Hears = _ => Voices("me", "them A", "them B", "them C");
        await world.Queue.RetranscribeAsync(directory, "parakeet");
        await world.SettledAsync(directory, () => { });
        Assert.DoesNotContain("Ben", ProcessingWorld.Read(directory, "transcript.md"));
        Assert.Contains("Sam", ProcessingWorld.Read(directory, "transcript.md"));
        Assert.DoesNotContain("Ben", ProcessingWorld.Read(directory, "speakers.json"));
    }

    // MARK: bringing back

    [Fact]
    public async Task What_was_removed_comes_back_into_transcript_and_summary_and_not_into_the_copies()
    {
        var directory = Recorded();
        await world.ProcessAsync(directory);
        await world.Queue.SetSpeakerNameAsync(directory, "them", "Mia Beispiel");
        var removed = world.Queue.RemovedPrivateTalk(directory);
        Assert.Equal([0L, 8000L], removed.Select(passage => passage.FromMs));
        var before = Asked(aboutPrivateTalk: false);

        await BringBackAsync(directory, [removed[1].Id]);
        Assert.Equal([.. Work, Talk[4].Text], Lines(directory));
        Assert.Contains("Mia Beispiel", ProcessingWorld.Read(directory, "transcript.md"));
        Assert.Equal("1 private passage removed. Copies already filed stay as they are" + Hint, Line(directory));
        Assert.Equal(before + 1, Asked(aboutPrivateTalk: false));
        lock (world.Model.Asked) Assert.Contains(Sentinel, world.Model.Asked[^1].Prompt);
        Assert.False(ProcessingWorld.Has(directory, "summary.stale"));
        Assert.Equal(1, Asked(aboutPrivateTalk: true));

        await BringBackAsync(directory, null);
        Assert.Equal(Talk.Select(segment => segment.Text), Lines(directory));
        Assert.Equal("Private talk brought back. Copies already filed stay as they are", Line(directory));
        Assert.DoesNotContain(Sentinel, File.ReadAllText(Assert.Single(Copies)));
        Assert.Single(pages);
        AssertSilent(directory, 200, 8500);
        Assert.Equal(0, await world.Queue.BringBackPrivateTalkAsync(directory, null));
    }

    private Task BringBackAsync(string directory, int[]? ids) =>
        world.SettledAsync(directory, () => Assert.Equal(1, Task.Run(() => world.Queue.BringBackPrivateTalkAsync(directory, ids)).GetAwaiter().GetResult()));

    [Fact]
    public async Task After_midnight_nothing_comes_back()
    {
        var directory = Recorded();
        await world.ProcessAsync(directory);
        world.Clock.MoveTo(new DateTimeOffset(2026, 12, 2, 0, 0, 1, TimeSpan.FromHours(1)));
        Assert.Empty(world.Queue.RemovedPrivateTalk(directory));
        Assert.Equal(0, await world.Queue.BringBackPrivateTalkAsync(directory, null));
        Assert.Equal("2 private passages removed" + Hint, Line(directory));
        AssertDone(directory);
    }

    [Fact]
    public async Task A_name_typed_while_a_cut_is_written_does_not_bring_the_uncut_transcript_back()
    {
        var directory = await OlderAsync();
        using var stop = new CancellationTokenSource();
        var typing = Task.Run(async () =>
        {
            for (var index = 0; !stop.IsCancellationRequested; index++) await world.Queue.SetSpeakerNameAsync(directory, "them", $"Mia {index}");
        });
        await world.SettledAsync(directory, () => world.Queue.RemovePrivateTalk(directory));
        await stop.CancelAsync();
        await typing;
        Assert.Equal(Work, Lines(directory));
        Assert.Empty(Leaks());
    }
}
