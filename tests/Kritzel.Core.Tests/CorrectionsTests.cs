using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class CorrectionsTests
{
    private static Corrections Of(params (string Heard, string Meant)[] pairs) => new(pairs.ToDictionary(pair => pair.Heard, pair => pair.Meant));

    [Theory]
    [InlineData("Krützel", "kritzel", "Krützel, Krützel-App und „Krützel“.", "kritzel, kritzel-App und „kritzel“.")]
    // Whole words only, and in the case they were corrected in.
    [InlineData("Essen", "Hessen", "In Essen essen wir Mittagessen, Essener auch.", "In Hessen essen wir Mittagessen, Essener auch.")]
    [InlineData("promt", "Prompt", "Promt oder promt?", "Prompt oder Prompt?")]
    [InlineData("Cloud Code", "Claude Code", "Cloud  Code und Cloud", "Claude Code und Cloud")]
    // A term of several words in any case, which no ordinary word can be mistaken for.
    [InlineData("Cloud Code", "Claude Code", "cloud code und CLOUD Code, Claude Code", "Claude Code und Claude Code, Claude Code")]
    [InlineData("Don", "Dawn", "Don's car, but Don’t and Don't", "Dawn's car, but Don’t and Don't")]
    // What holds the wrong word itself is not lengthened twice.
    [InlineData("Bergmann", "Johanna Bergmann", "Bergmann und Johanna Bergmann", "Johanna Bergmann und Johanna Bergmann")]
    // Nothing in either word is a pattern.
    [InlineData("C.", "C$1", "C. Co", "C$1 Co")]
    public void A_correction_replaces_the_word_and_nothing_else(string heard, string meant, string text, string expected) =>
        Assert.Equal(expected, Of((heard, meant)).Apply(text));

    [Fact]
    public void Corrections_work_on_what_was_heard_and_never_on_each_other()
    {
        var learned = Of(("Cloud", "Wolke"), ("Cloud Code", "Claude Code"), ("Wolke", "Cloud"));
        Assert.Equal("Claude Code, Wolke, Cloud", learned.Apply("Cloud Code, Cloud, Wolke"));
        Assert.Equal(3, learned.Count("Cloud Code, Cloud, Wolke, Himmel"));
    }

    [Fact]
    public void Correcting_a_result_again_changes_what_led_to_it()
    {
        var first = Corrections.Learn(new Dictionary<string, string>(), "Krützel", "Kritzel");
        var second = Corrections.Learn(first, "Kritzel", "kritzel");
        Assert.Equal("kritzel und kritzel", new Corrections(second).Apply("Krützel und Kritzel"));
        // One word of a longer result, which the longer one would otherwise keep to itself.
        var term = Corrections.Learn(Corrections.Learn(first, "Cloud Code", "Claude Code"), "Code", "Codex");
        Assert.Equal("Claude Codex", new Corrections(term).Apply("Cloud Code"));
    }

    [Fact]
    public void Corrected_back_to_what_was_heard_it_is_forgotten()
    {
        var first = Corrections.Learn(new Dictionary<string, string>(), "Main", "Mein");
        Assert.Empty(Corrections.Learn(first, "Mein", "Main"));
        Assert.Empty(Corrections.Learn(new Dictionary<string, string>(), "gleich", " gleich "));
        Assert.Empty(Corrections.Learn(new Dictionary<string, string>(), "etwas", " "));
    }

    [Theory]
    [InlineData("Krützel ", "Krützel")]
    [InlineData("„Krützel“, ", "Krützel")]
    [InlineData("Cloud  Code\r\n", "Cloud Code")]
    [InlineData("Ein Satz.\r\n[0:12] Noch einer.", "")]
    [InlineData(" ... ", "")]
    [InlineData("", "")]
    public void A_selection_gives_its_word(string selection, string expected) => Assert.Equal(expected, Corrections.Chosen(selection));

    [Fact]
    public void A_transcript_somebody_edited_keeps_the_edit_and_gets_the_word()
    {
        var transcript = new TranscriptDocument("local", "parakeet", DateTimeOffset.UnixEpoch, [new(0, 1000, "Krützel läuft", "me"), new(1000, 2000, "Gut", "them")]);
        var rules = new Dictionary<string, string> { ["Krützel"] = "kritzel" };
        var learned = new Corrections(rules);
        var raw = TranscriptWriter.RenderMarkdown("Krützel", transcript);
        var right = TranscriptWriter.RenderMarkdown("Krützel", transcript with { Rules = rules });

        var written = TranscriptWriter.Recorrect(raw, raw, right, learned)!;
        Assert.Contains("me:** kritzel läuft", written);
        Assert.StartsWith("# Krützel", written); // The title is a person's or the calendar's.
        Assert.Null(TranscriptWriter.Recorrect(written, raw, right, learned));
        Assert.Equal(raw, TranscriptWriter.Recorrect(written, right, raw, Corrections.None));

        var edited = raw.Replace("Gut", "Sehr gut");
        Assert.Equal(edited.Replace("Krützel läuft", "kritzel läuft"), TranscriptWriter.Recorrect(edited, raw, right, learned));
    }

    [Fact]
    public void What_was_learned_is_unlearned_and_nothing_else()
    {
        var before = new Dictionary<string, string> { ["Krützel"] = "Kritzel" };
        var after = new Dictionary<string, string> { ["Krützel"] = "kritzel", ["Horwart"] = "Horváth", ["Tarabeler"] = "Tarabela" };
        Assert.Equal(new() { ["Krützel"] = "Kritzel", ["Tarabeler"] = "Tarabela" }, Corrections.Unlearn(after, [new("Krützel", "kritzel"), new("Horwart", "Horváth")], before));
    }

    [Fact]
    public void Corrections_are_kept_in_config_json_and_a_broken_entry_costs_only_them()
    {
        using var folder = new TemporaryDirectory();
        var path = Path.Combine(folder.Path, "config.json");
        var store = new AppSettingsStore(path, folder.Path);
        var settings = store.Load().Settings;
        settings.Transcription.Corrections = new() { ["z. B. Krützel"] = "kritzel" };
        settings.KeepAudio = true;
        store.Save(settings);
        Assert.Equal("kritzel", store.Load().Settings.Transcription.Corrections["z. B. Krützel"]);

        File.WriteAllText(path, """{"keep_audio":true,"transcription":{"corrections":{"Krützel":5}}}""");
        var broken = store.Load();
        Assert.Single(broken.Problems);
        Assert.Empty(broken.Settings.Transcription.Corrections);
        Assert.True(broken.Settings.KeepAudio);
        File.WriteAllText(path, """{"transcription":{"corrections":null}}""");
        Assert.Empty(store.Load().Settings.Transcription.Corrections);
    }

    /// <summary>What a download starts on: everything that makes a transcript runs here, and no service is asked for anything.</summary>
    [Fact]
    public void A_new_installation_needs_no_service()
    {
        var settings = AppSettings.CreateDefault("C:\\Home");
        Assert.True(settings.Transcription.Enabled);
        Assert.Equal(TranscriptionSettings.OnThisComputer, settings.Transcription.Engine);
        Assert.False(settings.Summary.IsOn);
        foreach (var purpose in Enum.GetValues<EgressPurpose>()) Assert.Null(MeetingEgress.Route(purpose, settings));
    }

    /// <summary>A correction rewrites many transcripts while others are being read.</summary>
    [Fact]
    public async Task A_file_that_is_being_replaced_is_waited_for_and_a_missing_one_is_not()
    {
        using var folder = new TemporaryDirectory();
        var path = Path.Combine(folder.Path, "transcript.md");
        File.WriteAllText(path, "Hallo");
        var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var reading = AtomicFiles.ReadTextAsync(path);
        await Task.Delay(60);
        Assert.False(reading.IsCompleted);
        held.Dispose();
        Assert.Equal("Hallo", await reading);
        await Assert.ThrowsAsync<FileNotFoundException>(() => AtomicFiles.ReadTextAsync(path + ".none"));
    }
}
