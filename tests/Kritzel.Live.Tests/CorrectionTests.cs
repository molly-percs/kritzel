using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Kritzel.App;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>A word corrected once, in the transcripts there are and in the ones to come.</summary>
public sealed class CorrectionTests
{
    private static Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> Learn(string heard, string meant) => rules => Corrections.Learn(rules, heard, meant);

    [Fact]
    public async Task A_correction_reaches_every_version_of_its_call_and_no_other_call()
    {
        await using var world = new ProcessingWorld();
        var one = await world.TranscribedAsync("Weekly", [new(0, 1000, "Krützel ist fertig", "me")], summary: "Krützel");
        await TranscriptVersions.ArchiveCurrentAsync(one);
        var earlier = Directory.GetDirectories(Path.Combine(one, "transcripts")).Single();
        var other = await world.TranscribedAsync("Retro", [new(0, 1000, "Krützel auch", "me")], day: 2);
        var (before, untouched) = (ProcessingWorld.Read(one, "transcript.md"), ProcessingWorld.Read(other, "transcript.md"));
        var told = 0;
        world.Queue.SessionsChanged += (_, _) => told++;

        await world.Queue.TeachAsync(one, Learn("Krützel", "kritzel"));

        Assert.Contains("kritzel ist fertig", ProcessingWorld.Read(one, "transcript.md"));
        Assert.Contains("kritzel ist fertig", ProcessingWorld.Read(earlier, "transcript.md"));
        Assert.Contains("Krützel", System.Text.RegularExpressions.Regex.Unescape(ProcessingWorld.Read(one, "transcript.json"))); // As recognised.
        Assert.Equal("Krützel", ProcessingWorld.Read(one, "summary.md"));
        Assert.Equal(untouched, ProcessingWorld.Read(other, "transcript.md"));
        Assert.Equal(1, told);
        Assert.Empty(world.Model.Asked);

        // What the dictionary says by now is not for a transcript that is there, whoever writes it again.
        world.Settings.Transcription.Corrections = new() { ["Krützel"] = "Kreide" };
        await world.Queue.SetSpeakerNameAsync(other, "me", "Anna");
        await world.Queue.SetSpeakerNameAsync(one, "me", "Anna");
        Assert.Contains("Anna:** Krützel auch", ProcessingWorld.Read(other, "transcript.md"));
        Assert.Contains("Anna:** kritzel ist fertig", ProcessingWorld.Read(one, "transcript.md"));

        await world.Queue.SetSpeakerNameAsync(one, "me", "");
        await world.Queue.TeachAsync(one, _ => new Dictionary<string, string>());
        Assert.Equal(before, ProcessingWorld.Read(one, "transcript.md"));
        Assert.Contains("Krützel", ProcessingWorld.Read(earlier, "transcript.md"));
    }

    [Fact]
    public async Task Words_changed_in_a_transcript_stay_changed()
    {
        await using var world = new ProcessingWorld();
        var directory = await world.TranscribedAsync("Weekly", [new(0, 1000, "Krützel ist fertig", "me"), new(2000, 3000, "Krützel ist gut", "them")]);
        SpokenLine Line(int number) => TranscriptWriter.SpokenLines(ProcessingWorld.Read(directory, "transcript.md"))[number];

        Assert.Equal("Kritzl ist da", (await world.Queue.EditAsync(directory, Line(0), "Kritzl ist da"))?.Words);
        Assert.Contains("**[0:00] me:** Kritzl ist da", ProcessingWorld.Read(directory, "transcript.md"));

        // Whatever writes the transcript next still has them.
        await world.Queue.SetSpeakerNameAsync(directory, "me", "Anna");
        await world.Queue.TeachAsync(directory, Learn("Krützel", "kritzel"));
        var text = ProcessingWorld.Read(directory, "transcript.md");
        Assert.Contains("Anna:** Kritzl ist da", text);
        Assert.Contains("them:** kritzel ist gut", text);
        Assert.Equal("Krützel ist fertig", (await world.Queue.SpokenAsync(directory, Line(0)))!.Text);

        // In a file somebody worked on, the rest of it stays theirs.
        File.WriteAllText(Path.Combine(directory, "transcript.md"), text.Replace("# Weekly", "# Weekly mit Notiz"));
        Assert.NotNull(await world.Queue.EditAsync(directory, Line(1), "kritzel ist prima"));
        Assert.Contains("# Weekly mit Notiz", ProcessingWorld.Read(directory, "transcript.md"));
        Assert.Contains("them:** kritzel ist prima", ProcessingWorld.Read(directory, "transcript.md"));

        // A line that reads otherwise by now is not written over.
        Assert.Null(await world.Queue.EditAsync(directory, Line(1) with { Words = "etwas anderes" }, "neu"));
    }

    [Fact]
    public void The_dictionaries_know_words_and_not_names_misheard() => WindowThread.Run(() =>
    {
        if (Spelling.IsWord("Haus") is null) return; // A Windows without either dictionary.
        Assert.False(Spelling.IsWord("Krützel"));
        Assert.True(Spelling.IsWord("Haus") == true || Spelling.IsWord("house") == true);
        Assert.False(Spelling.IsWord("claude")); // Which is how a name in the dictionary is told from a word.
    });

    /// <summary>Typed as a person does, into a window nobody sees.</summary>
    [Fact]
    public void Only_the_words_of_a_line_can_be_written_in() => WindowThread.Run(() =>
    {
        const string text = "# Weekly\n\nengine: local (parakeet)\n\n**[0:00] me:** Krützel ist *fertig*\n\n**[0:05] them:** Gut so\n";
        var view = new TranscriptView();
        var window = new Window { Width = 400, Height = 300, Left = -12000, Top = -12000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false, Content = view };
        window.Show();
        var edits = new List<(int Line, string Words)>();
        view.Edited += (line, words) => edits.Add((line.Number, words));
        view.ShowMarkdown(text);
        window.UpdateLayout();
        string All() => new TextRange(view.Document.ContentStart, view.Document.ContentEnd).Text.Replace("\r\n", "\n");
        var untouched = All();
        Assert.Contains("[0:00] me: Krützel ist *fertig*", untouched); // As in the file, not as Markdown.

        // In the title, the time and across two lines nothing happens.
        foreach (var (from, to) in new[] { ("Weekly", "Weekly"), ("0:00", "0:00"), ("me", "Krützel"), ("fertig", "Gut") })
        {
            view.Selection.Select(Find(view, from), End(view, to));
            Type(view, "x");
            EditingCommands.Backspace.Execute(null, view);
            EditingCommands.Delete.Execute(null, view);
            EditingCommands.EnterParagraphBreak.Execute(null, view);
            EditingCommands.ToggleBold.Execute(null, view);
            System.Windows.Input.ApplicationCommands.Cut.Execute(null, view);
            Assert.Equal(untouched, All());
        }
        view.CaretPosition = Find(view, "Krützel");
        EditingCommands.Backspace.Execute(null, view);
        EditingCommands.DeletePreviousWord.Execute(null, view);
        view.CaretPosition = End(view, "*fertig*");
        EditingCommands.Delete.Execute(null, view);
        EditingCommands.DeleteNextWord.Execute(null, view);
        Assert.Equal(untouched, All());
        Assert.Empty(edits);

        // Typed over, and done when the caret goes elsewhere.
        view.Selection.Select(Find(view, "Krützel"), End(view, "Krützel"));
        Type(view, "kritzel");
        Assert.Contains("me: kritzel ist", All());
        Assert.Empty(edits);
        view.ShowMarkdown(text.Replace("Gut", "Sehr gut"), again: true); // Not under somebody's hands.
        Assert.Contains("me: kritzel ist", All());
        view.CaretPosition = Find(view, "so");
        Assert.Equal((0, "kritzel ist *fertig*"), Assert.Single(edits));

        // Read again, the caret stays where it was.
        var caret = view.CaretPosition;
        view.ShowMarkdown(text.Replace("Krützel", "kritzel"), again: true);
        Assert.Equal(0, caret.CompareTo(view.CaretPosition));

        // At the very start of the words and with Enter.
        view.CaretPosition = Find(view, "Gut");
        Type(view, "Sehr ");
        EditingCommands.EnterParagraphBreak.Execute(null, view);
        Assert.Equal((1, "Sehr Gut so"), edits[^1]);
        Assert.Equal(2, edits.Count);

        // A line emptied comes back, and so does one after Escape or undone.
        view.Selection.Select(Find(view, "Sehr"), End(view, "so"));
        EditingCommands.Delete.Execute(null, view);
        view.Commit();
        Assert.Contains("them: Sehr Gut so", All());
        view.CaretPosition = Find(view, "Gut");
        Type(view, "x");
        System.Windows.Input.ApplicationCommands.Undo.Execute(null, view);
        view.Commit();
        Assert.Contains("them: Sehr Gut so", All());
        Assert.Equal(2, edits.Count);
        window.Close();
    });

    internal static void Type(RichTextBox view, string text)
    {
        foreach (var letter in text)
            System.Windows.Input.TextCompositionManager.StartComposition(new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, view, letter.ToString()));
        // WPF puts letters in once nothing more urgent waits.
        view.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    internal static TextPointer Find(RichTextBox view, string words)
    {
        for (var at = view.Document.ContentStart; at is not null; at = at.GetNextContextPosition(LogicalDirection.Forward))
            if (at.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text && at.GetTextInRun(LogicalDirection.Forward).IndexOf(words, StringComparison.Ordinal) is var index and >= 0)
                return at.GetPositionAtOffset(index)!;
        throw new InvalidOperationException(words);
    }

    internal static TextPointer End(RichTextBox view, string words) => Find(view, words).GetPositionAtOffset(words.Length)!;

    /// <summary>The settings a download starts on, but for where the recordings are.</summary>
    [Fact]
    public async Task A_new_meeting_is_corrected_and_finished_with_no_service_at_all()
    {
        await using var world = new ProcessingWorld(settings =>
        {
            settings.Summary = new SummarySettings();
            settings.SpeakerNames = new SpeakerNameSettings();
            settings.PrivateTalk = new PrivateTalkSettings();
            settings.Transcription.Corrections = new() { ["Krützel"] = "kritzel", ["Nirgends"] = "Irgendwo" };
            settings.Transcription.Words = ["Horváth"];
        })
        { Hears = _ => new TranscriptDocument("local", "parakeet", DateTimeOffset.UtcNow, [new(0, 1000, "Krützel ist fertig für Horwart", "me")]) };
        var directory = world.Session("Weekly");
        PrivateTalkProcessingTests.Tone(Path.Combine(directory, "mic.wav"), 2);

        Assert.Equal("complete", (await world.ProcessAsync(directory)).Stage);
        var text = ProcessingWorld.Read(directory, "transcript.md");
        Assert.Contains(Spelling.IsWord("Haus") is null ? "kritzel ist fertig" : "kritzel ist fertig für Horváth", text);
        Assert.DoesNotContain("Nirgends", ProcessingWorld.Read(directory, "transcript.json"));
        Assert.Empty(world.Model.Asked);

        // The transcript there is stays as it was made, whatever becomes of the dictionary.
        world.Settings.Transcription.Corrections = [];
        world.Settings.Transcription.Words = [];
        await world.Queue.SetSpeakerNameAsync(directory, "me", "Anna");
        Assert.Contains("Anna:** kritzel ist fertig", ProcessingWorld.Read(directory, "transcript.md"));
    }

    [Fact]
    public void A_text_shown_again_keeps_its_place_and_its_selection() => WindowThread.Run(() =>
    {
        var text = string.Join("\n\n", Enumerable.Range(0, 200).Select(number => $"Zeile {number}"));
        var preview = new MarkdownPreview();
        var window = new Window { Width = 400, Height = 300, Left = -12000, Top = -12000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false, Content = preview };
        window.Show();
        preview.ShowMarkdown(text);
        window.UpdateLayout();
        preview.ScrollToVerticalOffset(900);
        window.UpdateLayout();
        var place = preview.VerticalOffset;
        Assert.True(place > 800);
        preview.Selection.Select(preview.Document.ContentStart, preview.Document.ContentStart.GetPositionAtOffset(8)!);

        preview.ShowMarkdown(text, again: true);
        Assert.False(preview.Selection.IsEmpty);
        preview.ShowMarkdown(text.Replace("Zeile 150", "Satz 150"), again: true);
        window.UpdateLayout();
        Assert.Equal(place, preview.VerticalOffset, 1.0);
        preview.ShowMarkdown(text);
        window.UpdateLayout();
        Assert.Equal(0, preview.VerticalOffset);
        window.Close();
    });
}
