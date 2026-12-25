using System.IO;
using System.Text;
using System.Text.Json;
using Kritzel.App;
using Kritzel.Core.Captions;
using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Xunit;

namespace Kritzel.Live.Tests;

public sealed class PrivateTalkServiceTests : IDisposable
{
    /// <summary>A word that is said in the private passage and nowhere else.</summary>
    private const string Sentinel = "Zwetschgenkuchen";
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly DateTimeOffset Afternoon = new(2026, 12, 1, 15, 30, 0, TimeSpan.FromHours(1));

    private static readonly TranscriptDocument Uncut = new("local", "parakeet", Afternoon,
    [
        new(0, 4000, $"Am Sonntag gab es {Sentinel} bei meiner Schwester", "them A"),
        new(4000, 6000, "Klingt gut, und das Wetter hat gehalten", "me"),
        new(10_000, 14_000, "Der Vertrag geht heute raus", "me"),
        new(14_500, 18_000, "Dann melde ich mich morgen beim Einkauf", "them A"),
        new(20_000, 24_000, $"Vom {Sentinel} ist noch etwas da", "them A"),
    ]);

    private static readonly PrivatePassage[] Passages = [new(1, 2, 0, 6000), new(5, 5, 20_000, 24_000)];

    private readonly string root = Directory.CreateTempSubdirectory("kritzel-private-").FullName;
    private readonly string session;
    private readonly string removed;
    private readonly AppSettings settings = new() { KeepAudio = true };
    private readonly TestClock clock = new(Afternoon, Berlin);
    private readonly RemovedTalkStore store;
    private readonly List<PrivateTalkSilences> silenced = [];
    private int cleared;
    private Exception? soundTrouble;

    public PrivateTalkServiceTests()
    {
        Localized.Use(InterfaceLanguage.English);
        session = Path.Combine(root, "recordings", "2026.12.01-1530 Einkauf");
        removed = Path.Combine(root, "data", "removed");
        Directory.CreateDirectory(session);
        store = new RemovedTalkStore(removed, clock);
        settings.Summary.Enabled = true;
        settings.Summary.Backend = "ollama";
        File.WriteAllText(Path.Combine(session, "meta.json"), """{"title":"Einkauf"}""");
    }

    public void Dispose()
    {
        store.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private PrivateTalkService Service(Func<string, string, CancellationToken, Task<string>>? ask = null, string? backend = "claude-cli") =>
        new(() => backend, ask ?? ((_, _, _) => throw new InvalidOperationException("Nobody should ask a model here.")), store, () => settings, clock);

    private Task Write(TranscriptDocument transcript, CancellationToken cancellationToken) =>
        TranscriptWriter.WriteAsync(session, "Einkauf", transcript, null, cancellationToken);

    private PrivateTalkWork Work() => new(session, "Einkauf", Write, (silences, _) =>
    {
        if (soundTrouble is { } trouble) throw trouble;
        silenced.Add(silences);
        return Task.CompletedTask;
    }, () => cleared++);

    private TranscriptDocument Current() => JsonSerializer.Deserialize<TranscriptDocument>(File.ReadAllText(Path.Combine(session, "transcript.json")))!;

    private void Put(string name, string text)
    {
        var path = Path.Combine(session, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private bool Has(string name) => File.Exists(Path.Combine(session, name));

    private static string Captions() => string.Concat(new[]
    {
        new CaptionEvent(900, "1", "Mia Beispiel", "Am Sonntag gab es"),
        new CaptionEvent(5200, "1", "Mia Beispiel", $"Am Sonntag gab es {Sentinel} bei meiner Schwester."),
        // Began before the second passage and grew into it.
        new CaptionEvent(16_000, "2", "Mia Beispiel", "Dann melde ich mich"),
        new CaptionEvent(18_500, "2", "Mia Beispiel", $"Dann melde ich mich morgen beim Einkauf. Vom {Sentinel}"),
        new CaptionEvent(12_000, "3", "Mia Beispiel", "Einverstanden"),
        new CaptionEvent(26_500, "4", "Mia Beispiel", $"Vom {Sentinel} ist noch etwas da"),
        new CaptionEvent(40_000, "5", "Mia Beispiel", "Bis morgen"),
    }.Select(caption => CaptionLog.Format(caption) + "\n"));

    /// <summary>Everything that ever holds the words of a meeting.</summary>
    private async Task LeaveTracesAsync()
    {
        Put(".cache-assemblyai-0123456789abcdef.json", $"{{\"text\":\"{Sentinel}\"}}");
        Put(".assemblyai-job.json", $"{{\"text\":\"{Sentinel}\"}}");
        Put(".speech.json", $"{{\"text\":\"{Sentinel}\"}}");
        Put(".voices.json", "{}");
        Put(CaptionLog.FileName, Captions());
        SpeakingLog.Append(session, new SpeakingEntry(4000, 12_000, 201, null));
        Put("private.deferred", "waiting");
        Put("private.requested", "");
        // Another engine wrote other lines: one that is private, one that reaches into a passage, and work.
        await TranscriptWriter.WriteAsync(Path.Combine(session, "transcripts", "aaaa"), "Einkauf", new TranscriptDocument("assemblyai", "best", Afternoon.AddHours(-1),
        [
            new(200, 5800, $"am sonntag gab es {Sentinel}", "them A"),
            new(10_100, 13_900, "der vertrag geht heute raus", "me"),
            new(14_600, 21_500, $"dann melde ich mich morgen, vom {Sentinel}", "them A"),
        ]), new Dictionary<string, string> { ["them A"] = "Mia Beispiel" });
        Put("transcripts/aaaa/summary.md", $"Es gab {Sentinel}.");
        Put("transcripts/.staging/transcript.md", Sentinel);
        await TranscriptWriter.WriteAsync(Path.Combine(session, "transcripts", "bbbb"), "Einkauf",
            new TranscriptDocument("openai", "x", Afternoon.AddHours(-2), [new(10_100, 13_900, "Der Vertrag geht raus", "me")]));
        Put("transcripts/bbbb/summary.md", "Der Vertrag geht raus.");
    }

    /// <summary>Every file but the encrypted ones that holds the sentinel, or carries it in its name.</summary>
    private string[] Leaks() => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Where(path => !path.EndsWith(".bin", StringComparison.Ordinal) || !path.StartsWith(removed, StringComparison.Ordinal))
        .Where(path =>
        {
            var bytes = File.ReadAllBytes(path);
            return (path + Encoding.UTF8.GetString(bytes) + Encoding.Unicode.GetString(bytes)).Contains(Sentinel, StringComparison.OrdinalIgnoreCase);
        }).Select(path => Path.GetRelativePath(root, path)).ToArray();

    private void AssertCut()
    {
        Assert.Equal(["Der Vertrag geht heute raus", "Dann melde ich mich morgen beim Einkauf"], Current().Segments.Select(segment => segment.Text));
        Assert.Empty(Leaks());
        var record = PrivateTalkFiles.Read(session)!;
        Assert.Equal(2, record.Removed);
        Assert.Null(record.Pending);
        Assert.Equal([1, 2], record.Passages.Select(passage => passage.Id));
        Assert.Equal([1, 2], Service().Removed(session).Select(passage => passage.Id));
        foreach (var marker in new[] { "private.deferred", "private.failed", "private.ask", "private.requested" }) Assert.False(Has(marker));
    }

    // MARK: finding

    [Fact]
    public async Task The_service_asked_first_decides_how_much_goes_into_one_request()
    {
        var long_ = Uncut with { Segments = Enumerable.Range(0, 600).Select(index => new TranscriptSegment(index * 1000, index * 1000 + 900, new string('a', 90), "me")).ToArray() };
        async Task<int> Longest(string? backend)
        {
            var longest = 0;
            var service = Service((_, prompt, _) =>
            {
                longest = Math.Max(longest, prompt.Length);
                var lines = prompt.ReplaceLineEndings("\n").Trim().Split('\n');
                return Task.FromResult("not JSON, " + lines.Length);
            }, backend);
            await Assert.ThrowsAsync<ProcessingFailure>(() => service.FindAsync(session, "Einkauf", long_, null, null, CancellationToken.None));
            return longest;
        }
        Assert.InRange(await Longest("ollama"), 20_000, 25_000);
        Assert.InRange(await Longest("claude-cli"), 50_000, 62_000);
        Assert.InRange(await Longest(null), 50_000, 62_000);
    }

    [Fact]
    public void Ollama_is_told_how_much_it_has_to_read_and_only_for_this()
    {
        // As 1.2.0 sent it for summaries and names.
        Assert.Equal("""{"model":"qwen3:8b","stream":false,"messages":[{"role":"system","content":"s"},{"role":"user","content":"p"}]}""",
            JsonSerializer.Serialize(LanguageModels.OllamaRequest("qwen3:8b", "s", "p", null), JsonSerializerOptions.Web));
        Assert.EndsWith(""","options":{"num_ctx":8192}}""",
            JsonSerializer.Serialize(LanguageModels.OllamaRequest("qwen3:8b", "s", "p", 8192), JsonSerializerOptions.Web));

        // The largest request for Ollama, which qwen3:8b has room for: it takes 40,960 tokens.
        var largest = LanguageModels.OllamaContext(PrivateTalkPrompt.System, new string('a', PrivateTalkPrompt.LimitFor("ollama")));
        Assert.InRange(largest, 24_000 / 3 + 4096, 40_960);
        Assert.Equal(0, largest % 4096);
        Assert.Equal(8192, LanguageModels.OllamaContext("", new string('a', 100)));
    }

    [Fact]
    public void A_question_is_answered_for_the_transcript_it_was_asked_about()
    {
        var plan = new PrivateTalkPlan(Passages, 0.52);
        Assert.True(plan.Ask);
        PrivateTalkService.Ask(session, Uncut, plan);
        Assert.Empty(Leaks());
        Assert.Equal(0.52, PrivateTalkFiles.ReadQuestion(session)!.Share);
        Assert.Equal(Passages, PrivateTalkService.Answered(session, Uncut));
        Assert.Null(PrivateTalkService.Answered(session, Uncut with { Segments = Uncut.Segments.Skip(1).ToArray() }));
    }

    // MARK: cutting

    [Fact]
    public async Task What_was_cut_is_nowhere_but_in_the_encrypted_file()
    {
        await LeaveTracesAsync();
        await Service().CutAsync(Work(), Uncut, Passages, CancellationToken.None);

        AssertCut();
        Assert.Equal(1, cleared);
        var silences = Assert.Single(silenced);
        Assert.Equal([new Silence(0, 6000), new Silence(20_000, 24_000)], silences.Call);
        Assert.Equal(silences.Call, silences.Microphone);

        // The other versions keep their work, and one without anything private keeps its summary.
        Assert.Contains("der vertrag geht heute raus", File.ReadAllText(Path.Combine(session, "transcripts", "aaaa", "transcript.md")));
        Assert.False(Has("transcripts/aaaa/summary.md"));
        Assert.True(Has("transcripts/bbbb/summary.md"));
        Assert.False(Directory.Exists(Path.Combine(session, "transcripts", ".staging")));

        // Captions of the work are still there for a new transcript.
        Assert.Equal(["3", "5"], CaptionLog.Read(session).Select(caption => caption.Line).Order());
        // So is who spoke, but for the passages.
        Assert.Equal((6000L, 12_000L), Assert.Single(SpeakingLog.Read(session).Select(turn => (turn.From, turn.To))));
        Assert.False(Has(".voices.json"));
    }

    [Fact]
    public async Task Without_kept_sound_all_captions_go()
    {
        settings.KeepAudio = false;
        await LeaveTracesAsync();
        await Service().CutAsync(Work(), Uncut, Passages, CancellationToken.None);
        AssertCut();
        Assert.False(Has(CaptionLog.FileName));
        Assert.False(Has(SpeakingLog.FileName));
    }

    private sealed class Crash : Exception;

    public static TheoryData<string, bool> Crashes()
    {
        var data = new TheoryData<string, bool>();
        foreach (var step in Enum.GetNames<PrivateTalkStep>())
        {
            data.Add(step, false);
            data.Add(step, true);
        }
        return data;
    }

    /// <summary>What the pass over a meeting does when kritzel starts again: finish, or check the uncut transcript once more.</summary>
    private async Task PassAsync(PrivateTalkService service, bool older)
    {
        if (await service.ResumeAsync(Work(), CancellationToken.None)) return;
        await service.CutAsync(Work(), older ? Current() : Uncut, Passages, CancellationToken.None);
    }

    [Theory]
    [MemberData(nameof(Crashes))]
    public async Task A_crash_after_any_step_leaves_nothing_behind_once_kritzel_runs_again(string step, bool older)
    {
        await LeaveTracesAsync();
        // A meeting from before has its uncut transcript and summary on the disk; a new one has not.
        if (older)
        {
            await Write(Uncut, CancellationToken.None);
            Put("summary.md", $"Es gab {Sentinel}.");
        }
        var first = Service();
        first.Done = done => { if (done.ToString() == step) throw new Crash(); };
        await Assert.ThrowsAsync<Crash>(() => PassAsync(first, older));
        // Whoever looks now is offered only what is really out of the transcript.
        if (Enum.Parse<PrivateTalkStep>(step) < PrivateTalkStep.Written) Assert.Empty(Service().Removed(session));

        await PassAsync(Service(), older);
        AssertCut();
        Assert.False(Has("summary.md"));
        Assert.False(await Service().ResumeAsync(Work(), CancellationToken.None));

        // Even what the first try stored is gone after midnight.
        clock.MoveTo(Afternoon.AddDays(1));
        Assert.True(store.Purge());
        Assert.Empty(Directory.GetFiles(removed));
        Assert.Empty(Service().Removed(session));
        Assert.Equal(2, PrivateTalkFiles.Read(session)!.Removed);
    }

    [Fact]
    public async Task Sound_that_cannot_be_silenced_is_said_and_tried_again()
    {
        await LeaveTracesAsync();
        soundTrouble = new IOException("audio.m4a is open");
        var failure = await Assert.ThrowsAsync<ProcessingFailure>(() => Service().CutAsync(Work(), Uncut, Passages, CancellationToken.None));
        Assert.Equal(FailureKind.Environmental, failure.Kind);
        Assert.Contains("still present in audio", failure.Message);
        // All the rest is done all the same.
        Assert.Empty(Leaks());
        Assert.True(PrivateTalkFiles.Read(session)!.Pending!.OnlySound);
        await Assert.ThrowsAsync<ProcessingFailure>(() => Service().ResumeAsync(Work(), CancellationToken.None));

        // A summary written from the clean transcript meanwhile stays.
        Put("summary.md", "Der Vertrag geht raus.");
        soundTrouble = null;
        Assert.True(await Service().ResumeAsync(Work(), CancellationToken.None));
        AssertCut();
        Assert.True(Has("summary.md"));
        Assert.Equal([new Silence(0, 6000), new Silence(20_000, 24_000)], Assert.Single(silenced).Call);
        Assert.Equal(1, cleared);
    }

    [Fact]
    public async Task Nothing_private_is_written_down_as_checked()
    {
        await LeaveTracesAsync();
        await Service().CutAsync(Work(), Uncut, [], CancellationToken.None);
        Assert.Equal(5, Current().Segments.Count);
        var record = PrivateTalkFiles.Read(session)!;
        Assert.Equal(0, record.Removed);
        Assert.Null(record.Store);
        Assert.False(Directory.Exists(removed));
        Assert.False(Has("private.requested"));
        Assert.True(Has(CaptionLog.FileName));
        Assert.Empty(silenced);
    }

    [Theory]
    [InlineData("ollama", false)]
    [InlineData("none", true)]
    public async Task An_old_summary_goes_when_another_will_be_written(string backend, bool stays)
    {
        settings.Summary.Backend = backend;
        await Write(Uncut, CancellationToken.None);
        Put("summary.md", $"Es gab {Sentinel}.");
        Put("summary.off", "disabled");
        await Service().CutAsync(Work(), Uncut, Passages, CancellationToken.None);
        Assert.Equal(stays, Has("summary.md"));
        Assert.Equal(stays, Has("summary.off"));
    }

    // MARK: bringing back

    [Fact]
    public async Task Everything_can_be_brought_back_as_it_was()
    {
        await Service().CutAsync(Work(), Uncut, Passages, CancellationToken.None);
        Put("summary.md", "Der Vertrag geht raus.");
        Assert.Equal([new RemovedTalk(1, 0, $"Am Sonntag gab es {Sentinel} bei…"), new RemovedTalk(2, 20_000, $"Vom {Sentinel} ist noch etwas da")], Service().Removed(session));

        Assert.Equal(2, await Service().BringBackAsync(session, null, Write, CancellationToken.None));
        Assert.Equal(Uncut.Segments, Current().Segments);
        Assert.True(Has("summary.stale"));
        Assert.Equal(0, PrivateTalkFiles.Read(session)!.Removed);
        Assert.Empty(Service().Removed(session));
        Assert.Empty(Directory.GetFiles(removed));
        Assert.Equal(0, await Service().BringBackAsync(session, null, Write, CancellationToken.None));
    }

    [Fact]
    public async Task One_passage_comes_back_and_the_other_stays_away()
    {
        await Service().CutAsync(Work(), Uncut, Passages, CancellationToken.None);
        Assert.Equal(1, await Service().BringBackAsync(session, [2], Write, CancellationToken.None));
        Assert.Equal(Uncut.Segments.Skip(2), Current().Segments);
        Assert.Equal(1, PrivateTalkFiles.Read(session)!.Removed);
        Assert.Equal([1], Service().Removed(session).Select(passage => passage.Id));
        Assert.False(Has("summary.stale"));
    }

    [Fact]
    public async Task After_a_crash_a_passage_does_not_come_back_twice()
    {
        await Service().CutAsync(Work(), Uncut, Passages, CancellationToken.None);
        await Assert.ThrowsAsync<Crash>(() => Service().BringBackAsync(session, null, async (transcript, token) =>
        {
            await Write(transcript, token);
            throw new Crash();
        }, CancellationToken.None));
        Assert.Equal(2, await Service().BringBackAsync(session, null, Write, CancellationToken.None));
        Assert.Equal(Uncut.Segments, Current().Segments);
    }

    [Fact]
    public async Task Nothing_comes_back_after_midnight()
    {
        await Service().CutAsync(Work(), Uncut, Passages, CancellationToken.None);
        clock.MoveTo(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.FromHours(1)));
        Assert.Empty(Service().Removed(session));
        Assert.Equal(0, await Service().BringBackAsync(session, null, Write, CancellationToken.None));
        Assert.Equal(2, Current().Segments.Count);
    }

    [Fact]
    public async Task A_new_transcript_adds_to_what_was_cut_before()
    {
        await Service().CutAsync(Work(), Uncut, Passages, CancellationToken.None);
        clock.MoveTo(Afternoon.AddHours(1));
        // The sound is silent where it was cut, so another engine hears only the rest, and finds one more.
        var again = new TranscriptDocument("assemblyai", "best", Afternoon.AddHours(1),
        [
            new(10_000, 13_900, "Der Vertrag geht heute raus.", "me"),
            new(14_500, 18_000, "Mein Knie macht wieder Ärger.", "them B"),
        ]);
        await Service().CutAsync(Work(), again, [new(2, 2, 14_500, 18_000)], CancellationToken.None);

        var record = PrivateTalkFiles.Read(session)!;
        Assert.Equal([1, 2, 3], record.Passages.Select(passage => passage.Id));
        Assert.Equal([new Silence(14_500, 18_000)], silenced[^1].Call);
        Assert.Single(Directory.GetFiles(removed));
        Assert.Equal([1, 3, 2], Service().Removed(session).Select(passage => passage.Id));

        Assert.Equal(3, await Service().BringBackAsync(session, null, Write, CancellationToken.None));
        // Letters from the earlier transcript may mean others in this one. A side stays a side.
        Assert.Equal(["them", "me", "me", "them B", "them"], Current().Segments.Select(segment => segment.Speaker));
    }

    [Fact]
    public async Task What_was_brought_back_while_the_sound_waits_stays_audible()
    {
        soundTrouble = new IOException("open");
        await Assert.ThrowsAsync<ProcessingFailure>(() => Service().CutAsync(Work(), Uncut, Passages, CancellationToken.None));
        await Service().BringBackAsync(session, [1], Write, CancellationToken.None);
        soundTrouble = null;
        await Service().ResumeAsync(Work(), CancellationToken.None);
        Assert.Equal([new Silence(20_000, 24_000)], Assert.Single(silenced).Call);
        Assert.Equal(4, Current().Segments.Count);
    }

    [Fact]
    public async Task Deleting_a_meeting_deletes_what_was_cut_from_it()
    {
        await Service().CutAsync(Work(), Uncut, Passages, CancellationToken.None);
        Service().Forget(session);
        Assert.Empty(Directory.GetFiles(removed));
        Service().Forget(session);
        Service().Forget(Path.Combine(root, "nowhere"));
    }

    [Fact]
    public void A_broken_file_counts_as_never_checked()
    {
        foreach (var text in new[] { "", "{", "{}", "null", "[]", """{"passages":[],"brought_back":[],"pending":{}}""" })
        {
            Put("private.json", text);
            Assert.Null(PrivateTalkFiles.Read(session));
            Assert.Empty(Service().Removed(session));
        }
    }

    [Fact]
    public async Task The_file_beside_the_recording_holds_times_and_no_words()
    {
        await Service().CutAsync(Work(), Uncut, Passages, CancellationToken.None);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(session, "private.json")));
        Assert.Equal(["at", "passages", "brought_back", "store", "expires"], json.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal("""{"id":1,"from_ms":0,"to_ms":6000}""", JsonSerializer.Serialize(json.RootElement.GetProperty("passages")[0]));
    }
}
