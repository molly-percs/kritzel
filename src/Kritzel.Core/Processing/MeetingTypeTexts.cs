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

    /// <summary>Goes before a text that does not say what is to be done with the transcript.</summary>
    private const string Task = "Schreibe aus dem Transkript ein knappes Protokoll in Markdown, und zwar so:";

    private static readonly string[] StandardParagraphs = Normal(SummaryTemplate.Default).Split("\n\n");
    private static readonly string Title = string.Join('\n', StandardParagraphs[1].Split('\n').TakeWhile(line => !line.StartsWith("**Kernbotschaft", StringComparison.Ordinal)));
    private static readonly string Rules = StandardParagraphs[^1];

    /// <summary>What kritzel's own texts begin with, whole and as shown: how the notes are written down is nothing anybody has to know.</summary>
    private static readonly (string Whole, string Shown)[] Beginnings = [.. new[] { MeetingTypes.Standard, MeetingTypes.Client, MeetingTypes.Interview, MeetingTypes.Weekly }
        .Select(id => Normal(MeetingTypes.BuiltIn(id)).Split("\n\n")[0]).Select(whole => (whole, whole.Replace(" in Markdown", "", StringComparison.Ordinal)))];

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
        if (!whole.EndsWith("\n\n" + Rules, StringComparison.Ordinal)) return whole;
        var text = whole[..^(Rules.Length + 2)];
        if (text.StartsWith(Task + "\n\n", StringComparison.Ordinal)) text = text[(Task.Length + 2)..];
        var at = ("\n" + text + "\n").IndexOf("\n" + Title + "\n", StringComparison.Ordinal);
        if (at >= 0) text = (text[..at] + text[Math.Min(text.Length, at + Title.Length + 1)..]).Trim();
        foreach (var (from, to) in Beginnings)
            if (text.StartsWith(from, StringComparison.Ordinal)) text = to + text[from.Length..];
        // Only what comes back by itself may be left out.
        return Whole(text) == whole ? text : whole;
    }

    /// <summary>A template with whatever the text does not say itself: the task, the title lines and the rules.</summary>
    public static string Whole(string text)
    {
        text = Normal(text);
        foreach (var (from, to) in Beginnings)
            if (text.StartsWith(to, StringComparison.Ordinal)) text = from + text[to.Length..];
        if (!text.Contains("**Meetingtitel", StringComparison.Ordinal))
        {
            // Above the first heading, or below a text that has none.
            var heading = ("\n" + text).IndexOf("\n**", StringComparison.Ordinal);
            text = heading < 0 ? $"{text}\n\n{Title}" : $"{text[..heading]}{Title}\n{text[heading..]}";
        }
        if (!text.Contains("transkript", StringComparison.OrdinalIgnoreCase) && !text.Contains("transcript", StringComparison.OrdinalIgnoreCase)) text = $"{Task}\n\n{text}";
        return text.Contains(Rules, StringComparison.Ordinal) ? text : $"{text}\n\n{Rules}";
    }

    /// <summary>Whether a type that comes with kritzel says something else by now.</summary>
    public static bool IsChanged(MeetingType type) => MeetingTypes.IsBuiltIn(type.Id) && Normal(type.Template) != Normal(MeetingTypes.BuiltIn(type.Id));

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
        return MeetingTypes.IsBuiltIn(name) || MeetingTypes.IsBuiltInName(name) || File.Exists(PathOf(folder, name)) ? TypeNameProblem.Taken : null;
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

    private static string PathOf(string folder, string name) => Path.Combine(folder, name + ".md");

    private static string Normal(string text) => text.ReplaceLineEndings("\n").Trim();
}
