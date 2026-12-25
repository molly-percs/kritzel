using Kritzel.Core.Localization;

namespace Kritzel.Core.Processing;

public enum TypeNameProblem
{
    /// <summary>Nothing to complain about yet, and nothing to save either.</summary>
    Empty,
    Characters,
    Reserved,
    Taken,
}

/// <summary>
/// The templates as somebody edits them in the window: without what every one of
/// them has in common, which goes back in when it is saved. So two sentences in
/// one's own words still make a whole instruction, and a file written by hand is
/// used as it is until somebody saves it here.
/// </summary>
public static class MeetingTypeTexts
{
    public const int LongestName = 60;
    /// <summary>Far more than anybody writes, and well under what is read from the folder.</summary>
    public const int LongestText = 40_000;

    /// <summary>What the templates of one language have in common.</summary>
    /// <param name="Task">Goes before a text that does not say what is to be done with the transcript.</param>
    /// <param name="Mark">What a text with title lines of its own has in it.</param>
    /// <param name="Beginnings">What kritzel's own texts begin with, whole and as shown: how the notes are written down is nothing anybody has to know.</param>
    private sealed record Common(InterfaceLanguage Language, string Task, string Mark, string Title, string Rules, (string Whole, string Shown)[] Beginnings);

    private static readonly Common[] Languages =
    [
        In(InterfaceLanguage.English, "Write concise meeting notes from the transcript in Markdown, as follows:", "**Meeting title | "),
        In(InterfaceLanguage.German, "Schreibe aus dem Transkript ein knappes Protokoll in Markdown, und zwar so:", "**Meetingtitel"),
    ];

    private static Common In(InterfaceLanguage language, string task, string mark) => new(language, task, mark,
        MeetingTypes.TitleLines(language), Normal(SummaryTemplate.In(language)).Split("\n\n")[^1],
        [.. new[] { MeetingTypes.Standard, MeetingTypes.Client, MeetingTypes.Interview, MeetingTypes.Weekly }
            .Select(id => Normal(MeetingTypes.BuiltIn(id, language)).Split("\n\n")[0])
            .Select(whole => (whole, whole.Replace(" in Markdown", "", StringComparison.Ordinal)))]);

    /// <summary>The language of a text, as far as something of kritzel's own in it tells. How it begins counts first: that is what somebody sees.</summary>
    private static Common? LanguageOf(string text) =>
        Languages.FirstOrDefault(language => language.Beginnings.Any(beginning => text.StartsWith(beginning.Whole, StringComparison.Ordinal) || text.StartsWith(beginning.Shown, StringComparison.Ordinal)))
        ?? Languages.FirstOrDefault(language => text.Contains(language.Rules, StringComparison.Ordinal));

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>What of a template somebody would want to change. Saved again unchanged, it gives the same template.</summary>
    public static string Shown(string template)
    {
        var whole = Normal(template);
        if (Languages.FirstOrDefault(language => whole.EndsWith("\n\n" + language.Rules, StringComparison.Ordinal)) is not { } common) return whole;
        var text = whole[..^(common.Rules.Length + 2)];
        if (text.StartsWith(common.Task + "\n\n", StringComparison.Ordinal)) text = text[(common.Task.Length + 2)..];
        var at = ("\n" + text + "\n").IndexOf("\n" + common.Title + "\n", StringComparison.Ordinal);
        if (at >= 0) text = (text[..at] + text[Math.Min(text.Length, at + common.Title.Length + 1)..]).Trim();
        foreach (var (from, to) in common.Beginnings)
            if (text.StartsWith(from, StringComparison.Ordinal)) text = to + text[from.Length..];
        // Only what comes back by itself may be left out.
        return Whole(text, whole) == whole ? text : whole;
    }

    /// <summary>
    /// A template with whatever the text does not say itself: the task, the title lines
    /// and the rules. A whole one stays as it is.
    /// </summary>
    /// <param name="earlier">The template the text was made from. What is added stays in its language, whatever the windows are in by now.</param>
    public static string Whole(string text, string? earlier = null)
    {
        text = Normal(text);
        var common = LanguageOf(text) ?? LanguageOf(Normal(earlier ?? "")) ?? Languages.Single(language => language.Language == Localized.Current);
        foreach (var (from, to) in common.Beginnings)
            if (text.StartsWith(to, StringComparison.Ordinal)) text = from + text[to.Length..];
        if (!Languages.Any(language => text.Contains(language.Mark, StringComparison.Ordinal)))
        {
            // Above the first heading, or below a text that has none.
            var heading = ("\n" + text).IndexOf("\n**", StringComparison.Ordinal);
            text = heading < 0 ? $"{text}\n\n{common.Title}" : $"{text[..heading]}{common.Title}\n{text[heading..]}";
        }
        if (!text.Contains("transkript", StringComparison.OrdinalIgnoreCase) && !text.Contains("transcript", StringComparison.OrdinalIgnoreCase)) text = $"{common.Task}\n\n{text}";
        return Languages.Any(language => text.Contains(language.Rules, StringComparison.Ordinal)) ? text : $"{text}\n\n{common.Rules}";
    }

    /// <summary>Whether a type that comes with kritzel says something else by now than it does in either language.</summary>
    public static bool IsChanged(MeetingType type) => MeetingTypes.IsBuiltIn(type.Id) && !MeetingTypes.IsBuiltInText(type.Id, type.Template);

    /// <summary>What keeps a name from being one for somebody's own type, or null. The name is that of a file.</summary>
    /// <param name="earlier">The name the type has now, which it may keep.</param>
    public static TypeNameProblem? Check(string name, string folder, string? earlier)
    {
        name = name.Trim();
        if (name.Length == 0) return TypeNameProblem.Empty;
        // The list of Windows on every system; a dot or ~ in front is what editors call their own files.
        if (name.Length > LongestName || name.AsSpan().ContainsAny("<>:\"/\\|?*") || name.Any(char.IsControl) || name[0] is '.' or '~' || name[^1] == '.') return TypeNameProblem.Characters;
        if (Reserved.Contains(name.Split('.')[0].TrimEnd())) return TypeNameProblem.Reserved;
        if (name.Equals(earlier, StringComparison.OrdinalIgnoreCase)) return null;
        // Also what one calls a built-in type in the other language, and a file that is no type at the moment.
        return MeetingTypes.IsBuiltIn(name) || MeetingTypes.IsBuiltInName(name) || HasFile(folder, name) ? TypeNameProblem.Taken : null;
    }

    /// <summary>
    /// Writes a type into the folder, under a new name if it got one. A built-in type
    /// that says what it always did needs no file.
    /// </summary>
    /// <param name="earlier">The name the type had, or null for a new one.</param>
    /// <param name="text">As somebody edited it: <see cref="Shown"/>.</param>
    public static void Save(string folder, string? earlier, string name, string text)
    {
        name = name.Trim();
        var type = new MeetingType(name, name, Whole(text));
        if (MeetingTypes.IsBuiltIn(name) && !IsChanged(type))
        {
            Remove(folder, name);
            return;
        }
        Directory.CreateDirectory(folder);
        // Another case alone is the same file, which would keep its old name.
        if (earlier is not null && earlier != name && earlier.Equals(name, StringComparison.OrdinalIgnoreCase) && File.Exists(PathOf(folder, earlier)))
            File.Move(PathOf(folder, earlier), PathOf(folder, name));
        AtomicFiles.Write(PathOf(folder, name), type.Template.ReplaceLineEndings("\r\n") + "\r\n");
        if (earlier is not null && !earlier.Equals(name, StringComparison.OrdinalIgnoreCase)) Remove(folder, earlier);
    }

    /// <summary>Takes one of somebody's own types away, or gives a built-in one its own text back.</summary>
    public static void Remove(string folder, string name)
    {
        if (File.Exists(PathOf(folder, name))) File.Delete(PathOf(folder, name));
    }

    /// <summary>Whether two texts of a template are the same but for how their lines end.</summary>
    public static bool Same(string one, string other) => Normal(one) == Normal(other);

    /// <summary>Whether a type still says the same. What kritzel says by itself is the same in either language.</summary>
    public static bool Same(MeetingType one, MeetingType other) =>
        Same(one.Template, other.Template) || MeetingTypes.IsBuiltIn(one.Id) && one.Id == other.Id && !IsChanged(one) && !IsChanged(other);

    private static bool HasFile(string folder, string name) =>
        File.Exists(PathOf(folder, name)) || (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.md")
            .Any(path => Path.GetFileNameWithoutExtension(path).Equals(name, StringComparison.OrdinalIgnoreCase)));

    private static string PathOf(string folder, string name) => Path.Combine(folder, name + ".md");

    private static string Normal(string text) => text.ReplaceLineEndings("\n").Trim();
}
