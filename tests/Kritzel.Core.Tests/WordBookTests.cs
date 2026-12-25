using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

/// <summary>What a new transcript takes from the dictionary.</summary>
public sealed class WordBookTests
{
    private static readonly HashSet<string> German = new(StringComparer.Ordinal) { "Wir", "wir", "reden", "mit", "und", "Horde", "Kritzeln", "Peters", "Meter", "Cloud", "Code", "heute" };

    private static IReadOnlyDictionary<string, string>? Rules(string text, string[] words, Dictionary<string, string>? corrections = null, string[]? names = null, bool speller = true) =>
        WordBook.Rules([new(0, 1000, text, "me")], corrections ?? [], words, names ?? [], word => speller ? German.Contains(word) : null);

    [Theory]
    [InlineData("Wir reden mit Horwart heute", "Horwart")]
    [InlineData("Wir reden mit Horvat", "Horvat")]
    [InlineData("Wir reden mit Horváth", null)]
    [InlineData("Wir reden mit Horváths", null)] // An ending is no mistake.
    [InlineData("Wir reden mit Horde", null)] // A word there is.
    [InlineData("Wir reden mit Morwart", null)] // Somebody else.
    public void A_word_alone_takes_the_place_of_what_sounds_like_it_and_is_none(string text, string? heard)
    {
        var rules = Rules(text, ["Horváth"]);
        if (heard is null) Assert.Null(rules);
        else Assert.Equal(new Dictionary<string, string> { [heard] = "Horváth" }, rules);
    }

    [Fact]
    public void Nothing_is_guessed_for_names_in_the_meeting_or_without_a_spelling_dictionary()
    {
        Assert.Null(Rules("Wir reden mit Horwart", ["Horváth"], names: ["Anna Horwart"]));
        Assert.Null(Rules("Wir reden mit Horwart", ["Horváth"], speller: false));
    }

    [Fact]
    public void A_misspelling_is_taken_along_only_where_it_stands_and_its_word_helps_too()
    {
        var corrections = new Dictionary<string, string> { ["Cloud Code"] = "Claude Code", ["Krützel"] = "kritzel", ["Nirgends"] = "Irgendwo" };
        Assert.Equal(new Dictionary<string, string> { ["Cloud Code"] = "Claude Code", ["Kritzl"] = "kritzel" }, Rules("Wir reden mit Cloud Code und Kritzl und Kritzeln", [], corrections));
        Assert.Null(Rules("Wir reden", [], corrections));
    }
}
