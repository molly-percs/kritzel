using Kritzel.Core.Processing;
using Xunit;

namespace Kritzel.Core.Tests;

/// <summary>Words changed in the transcript itself, and what is learned from them.</summary>
public sealed class TranscriptEditsTests
{
    private static readonly HashSet<string> Known =
    [
        "der", "die", "ist", "isst", "eine", "keine", "Haus", "Häuser", "Tür", "Haustür", "cloud", "Claude", "Code", "Essen", "Hessen", "und", "fertig", "Tara", "bella", "Tarabela", "in", "dem", "indem", "gut", "prima",
    ];

    /// <summary>As Windows' own: every word may begin a sentence, a noun is only one with its capital.</summary>
    private static bool? Dictionary(string word) => Known.Contains(word) || char.IsUpper(word[0]) && Known.Contains(char.ToLowerInvariant(word[0]) + word[1..]);

    private static TranscriptSegment Line(string text) => new(0, 1000, text, "me");

    private static Corrections Rules(params (string Heard, string Meant)[] rules) => new(rules.ToDictionary(rule => rule.Heard, rule => rule.Meant));

    [Theory]
    [InlineData("Krützel ist fertig", "kritzel ist fertig")]
    [InlineData("Das ist, na ja, gut.", "Das ist gut!")]
    [InlineData("eins zwei drei", "eins drei")]
    [InlineData("eins drei", "null eins zwei drei vier")]
    [InlineData("Rene r und Kon", "Rener und Kon-Text")]
    [InlineData("ganz  weite   Lücken", "ganz weite Lücken hier")]
    [InlineData("alles", "etwas völlig anderes als vorher")]
    public void An_edit_reads_exactly_as_it_was_typed(string raw, string words)
    {
        foreach (var rules in new[] { Corrections.None, Rules(("Krützel", "Kritzl"), ("gut", "prima"), ("Kon", "Con"), ("drei", "3"), ("alles", "nichts")) })
        {
            var edited = TranscriptEdits.Edit(Line(raw), words, rules);
            Assert.Equal(words, edited.Words(rules));
            Assert.Equal(raw, edited.Text);
        }
    }

    [Fact]
    public void Only_what_the_corrections_do_not_do_is_written_down()
    {
        var rules = Rules(("Krützel", "kritzel"));
        Assert.Null(TranscriptEdits.Edit(Line("Krützel ist fertig"), "kritzel ist fertig", rules).Edits);

        var edited = TranscriptEdits.Edit(Line("Krützel ist fertig"), "kritzel ist prima", rules);
        Assert.Equal("prima", Assert.Single(edited.Edits!).Text);
        // The word follows its correction when that becomes another one, the edit stays.
        Assert.Equal("KRITZEL ist prima", edited.Words(Rules(("Krützel", "KRITZEL"))));

        // Put back by hand, the misheard word stays in this place alone.
        var back = TranscriptEdits.Edit(Line("Krützel und Krützel"), "Krützel und kritzel", rules);
        Assert.Equal("Krützel und kritzel", back.Words(rules));

        // Learned from one of two in a line, it goes for the other too, which was only not reached yet.
        var both = TranscriptEdits.Edit(Line("Krützel und Krützel"), "kritzel und Krützel", Corrections.None, rules);
        Assert.Null(both.Edits);
        Assert.Equal("kritzel und kritzel", both.Words(rules));
    }

    [Fact]
    public void An_edited_transcript_survives_being_written_and_a_writer_who_read_it_earlier()
    {
        var before = new TranscriptDocument("local", "parakeet", DateTimeOffset.UnixEpoch, [Line("Krützel ist fertig"), new(2000, 3000, "Gut", "them")]);
        var after = before with { Segments = [TranscriptEdits.Edit(before.Segments[0], "kritzel ist fertig", Corrections.None), before.Segments[1]] };
        var read = System.Text.Json.JsonSerializer.Deserialize<TranscriptDocument>(System.Text.Json.JsonSerializer.Serialize(after))!;
        Assert.Equal("kritzel ist fertig", read.Segments[0].Words(Corrections.None));
        Assert.DoesNotContain("edits", System.Text.Json.JsonSerializer.Serialize(before));

        var kept = TranscriptEdits.Keep(before with { Segments = [before.Segments[0]] }, read);
        Assert.Equal("kritzel ist fertig", Assert.Single(kept.Segments).Words(Corrections.None));
    }

    [Fact]
    public void Edits_that_belong_to_another_text_are_left_out() =>
        Assert.Equal("kurz", (Line("kurz") with { Edits = [new WordEdit(10, 4, "lang")] }).Words(Corrections.None));

    [Theory]
    // No word at all was heard: wrong wherever it stands.
    [InlineData("Krützel", "kritzel", Lesson.Learn)]
    [InlineData("Voltaris", "Voltaeris", Lesson.Learn)]
    [InlineData("Horwart", "Horváth", Lesson.Learn)]
    // Real words, but not one after the other.
    [InlineData("Tara Bella", "Tarabela", Lesson.Learn)]
    [InlineData("Haus Tür", "Haustür", Lesson.Learn)]
    // A word that exists may be meant elsewhere.
    [InlineData("Cloud", "Claude", Lesson.Offer)]
    [InlineData("Essen", "Hessen", Lesson.Offer)]
    // Grammar, another word, a rewording.
    [InlineData("ist", "isst", Lesson.None)]
    [InlineData("Eine", "Keine", Lesson.None)]
    [InlineData("Haus", "Häuser", Lesson.None)]
    [InlineData("in dem", "indem", Lesson.None)]
    [InlineData("Bergmann", "Bergmanns", Lesson.None)]
    [InlineData("Krützel", "Outlook", Lesson.None)]
    [InlineData("gut", "großartig", Lesson.None)]
    [InlineData("3", "4", Lesson.None)]
    [InlineData("der die ist und fertig", "Der die isst und fertik", Lesson.None)]
    public void Only_misheard_names_and_terms_are_learned(string heard, string meant, Lesson expected) =>
        Assert.Equal(expected, TranscriptEdits.Judge(new WordChange(heard, meant), Dictionary));

    [Fact]
    public void Somebody_who_was_there_is_not_replaced_everywhere() =>
        Assert.Equal(Lesson.Offer, TranscriptEdits.Judge(new WordChange("Marius", "Markus"), _ => false, new HashSet<string> { "Marius" }));

    [Fact]
    public void Without_a_dictionary_it_only_asks_and_only_about_names()
    {
        Assert.Equal(Lesson.Offer, TranscriptEdits.Judge(new WordChange("Voltaris", "Voltaeris"), _ => null));
        Assert.Equal(Lesson.None, TranscriptEdits.Judge(new WordChange("macht", "machte"), _ => null));
        Assert.Equal(Lesson.None, TranscriptEdits.Judge(new WordChange("gehen", "sehen"), _ => null));
    }

    [Fact]
    public void What_is_new_in_a_line_is_told_word_by_word_and_only_once()
    {
        var line = Line("Krützel und Voltaris, dann Rene r.");
        Assert.Equal([new("Krützel", "kritzel"), new("Voltaris", "Voltaeris"), new("Rene r", "Rener")],
            TranscriptEdits.Changes(line, line.Text, "kritzel und Voltaeris, dann Rener."));
        Assert.Equal([new("Voltaris", "Voltaeris")], TranscriptEdits.Changes(line, "kritzel und Voltaris, dann Rene r.", "kritzel und Voltaeris, dann Rene r."));
        Assert.Equal([new("Kritzl", "kritzel"), new("Voltaris", "Voltaeris")], TranscriptEdits.Changes(Line("Die Kritzl Voltaris"), "Die Kritzl Voltaris", "Die kritzel Voltaeris"));
        Assert.Equal([new("dann", "Dann")], TranscriptEdits.Changes(line, line.Text, "Krützel und Voltaris. Dann Rene r!"));
    }

    [Fact]
    public void A_file_somebody_worked_on_keeps_everything_but_the_line()
    {
        const string markdown = "# Weekly\r\n\r\nMeine Notiz\r\n\r\n**[0:00] me:** Krützel ist fertig\r\n\r\n**[0:05] Anna: die Chefin:** Gut\r\n";
        var lines = TranscriptWriter.SpokenLines(markdown);
        Assert.Equal(["[0:00] me:", "[0:05] Anna: die Chefin:"], lines.Select(line => line.Head));
        Assert.Equal(markdown.Replace("Krützel", "kritzel"), TranscriptWriter.Reword(markdown, lines[0], "kritzel ist fertig", null, "", Corrections.None));
        Assert.Equal("neu", TranscriptWriter.Reword(markdown, lines[0], "kritzel ist fertig", markdown, "neu", Corrections.None));
        Assert.Null(TranscriptWriter.Reword(markdown.Replace("fertig", "da"), lines[0], "kritzel ist fertig", null, "", Corrections.None));
        Assert.Null(TranscriptWriter.Reword("# Weekly", lines[0], "kritzel ist fertig", null, "", Corrections.None));
    }
}
