using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class TimedWordsTests
{
    [Fact]
    public void Word_pieces_join_to_words_with_the_time_of_the_whole_word()
    {
        TimedToken[] tokens =
        [
            new("▁Gu", 100, 180), new("ten", 180, 260), new("▁Mor", 340, 420), new("gen", 420, 500), new(".", 500, 580),
            new("<unk>", 600, 640), new(" Ja", 700, 780), new("▁", 800, 820),
        ];

        Assert.Equal([new(100, 260, "Guten"), new(340, 580, "Morgen."), new(700, 780, "Ja")], TimedToken.Words(tokens));
    }

    [Fact]
    public void A_line_ends_with_a_sentence_and_before_a_pause_of_over_a_second()
    {
        TimedWord[] words =
        [
            new(0, 400, "Guten"), new(450, 900, "Morgen."), new(950, 1_200, "Wir"), new(1_250, 1_600, "fangen"), new(2_800, 3_000, "an"),
        ];

        Assert.Equal(
            [new(0, 900, "Guten Morgen.", "me"), new(950, 1_600, "Wir fangen", "me"), new(2_800, 3_000, "an", "me")],
            TimedWords.Segments(words, "me"));
        Assert.Empty(TimedWords.Segments([]));
    }

    [Fact]
    public void A_line_also_ends_where_the_speaker_changes()
    {
        TimedWord[] words =
        [
            new(0, 400, "Wer"), new(450, 900, "fängt"), new(950, 1_200, "an"), new(1_250, 1_600, "Ich"), new(1_650, 2_000, "gern."), new(2_050, 2_400, "Gut"),
        ];

        Assert.Equal(
            [new(0, 1_200, "Wer fängt an", "A"), new(1_250, 2_000, "Ich gern.", "B"), new(2_050, 2_400, "Gut", "B")],
            TimedWords.Segments(words, ["A", "A", "A", "B", "B", "B"]));
        // Sixty words are counted from where the line began.
        var many = Enumerable.Range(0, 130).Select(index => new TimedWord(index * 300, index * 300 + 250, "wort")).ToArray();
        Assert.Equal([10, 60, 60], TimedWords.Segments(many, many.Select((_, index) => index < 10 ? "A" : "B").ToArray()).Select(segment => segment.Text.Split(' ').Length));
    }

    [Fact]
    public void Somebody_who_never_stops_gets_a_line_every_sixty_words()
    {
        var words = Enumerable.Range(0, 130).Select(index => new TimedWord(index * 300, index * 300 + 250, "wort")).ToArray();
        Assert.Equal([60, 60, 10], TimedWords.Segments(words).Select(segment => segment.Text.Split(' ').Length));
    }
}
