using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class TranscriptEchoFilterTests
{
    private static TranscriptSegment Them(long start, long end, string text) => new(start, end, text, "them");
    private static TranscriptSegment Me(long start, long end, string text) => new(start, end, text, "me");

    private static string[] Mine(params TranscriptSegment[] segments) =>
        TranscriptEchoFilter.Filter(segments).Where(segment => segment.Speaker == "me").Select(segment => segment.Text).ToArray();

    [Fact]
    public void The_other_side_heard_by_the_microphone_goes_and_the_answer_stays() => Assert.Equal(["Einverstanden, machen wir."], Mine(
        Them(0, 2_000, "Wir müssen die Testversion am Freitag ausliefern."),
        Me(300, 2_300, "wir müssen die Testversion Freitag ausliefern"),
        Me(2_600, 3_500, "Einverstanden, machen wir.")));

    [Theory]
    [InlineData("me", "them", true)]
    [InlineData("me A", "them B", true)]
    [InlineData("me\u001F1", "them\u001F0", true)]
    [InlineData("Melanie", "them", false)]
    [InlineData("me", "Themis", false)]
    public void An_echo_is_found_whatever_form_the_labels_of_the_two_sides_have(string mine, string theirs, bool gone)
    {
        var left = TranscriptEchoFilter.Filter(
        [
            new(0, 2_000, "Wir müssen die Testversion am Freitag ausliefern.", theirs),
            new(300, 2_300, "wir müssen die Testversion Freitag ausliefern", mine),
        ]);

        Assert.Equal(gone ? 1 : 2, left.Count);
        Assert.Equal(theirs, left[0].Speaker);
    }

    [Fact]
    public void One_echo_of_several_lines_of_the_other_side_is_still_an_echo() => Assert.Empty(Mine(
        Them(0, 1_500, "Das Angebot geht heute raus."),
        Them(1_600, 3_000, "Morgen sprechen wir über den Preis."),
        Me(200, 3_200, "Das Angebot geht heute raus, morgen sprechen wir über den Preis.")));

    [Fact]
    public void Common_words_alone_do_not_make_an_echo() => Assert.Single(Mine(
        Them(0, 3_000, "Und die Rechnung ist da und ich habe sie geprüft."),
        Me(500, 3_200, "Ich finde und das meine ich ernst die Zahlen sind falsch.")));

    [Fact]
    public void The_same_words_much_later_are_somebody_repeating_them() => Assert.Single(Mine(
        Them(0, 2_000, "Der Termin ist am Montag um zehn."),
        Me(9_000, 11_000, "Der Termin ist am Montag um zehn.")));

    [Fact]
    public void A_short_yes_said_at_the_same_moment_stays() => Assert.Equal(["Ja."], Mine(
        Them(0, 800, "Ja."), Me(100, 700, "Ja."),
        Them(5_000, 6_000, "Vielen Dank."), Me(5_200, 6_100, "Vielen Dank.")));
}
