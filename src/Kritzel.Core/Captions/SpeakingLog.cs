using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kritzel.Core.Captions;

/// <summary>
/// One line of speaking.jsonl. With times it is a turn, by a source's number or,
/// where only the page showed it, by a name. Without times it says whose number
/// a source is, which may become known long after the first turn.
/// </summary>
/// <param name="From">Milliseconds since the recording started, the clock the transcript uses too.</param>
public sealed record SpeakingEntry(
    [property: JsonPropertyName("from")] long? From,
    [property: JsonPropertyName("to")] long? To,
    [property: JsonPropertyName("source")] long? Source,
    [property: JsonPropertyName("name")] string? Name);

/// <summary>A stretch in which somebody was heard. Without a name it is still known that it was somebody else.</summary>
public sealed record SpeakingTurn(long From, long To, string Speaker, string? Name);

/// <summary>
/// speaking.jsonl in the session folder: who the bot heard speak and when, and
/// no word of what was said. One line for each turn, so that a recording that
/// ends abruptly still has every turn up to then.
/// </summary>
public static class SpeakingLog
{
    public const string FileName = "speaking.jsonl";
    /// <summary>Which of the bot's ways to a name worked, in numbers and without a name.</summary>
    public const string DiagnosticFileName = "speaking-diagnostic.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Format(SpeakingEntry entry) => JsonSerializer.Serialize(entry, Options);

    public static IReadOnlyList<SpeakingEntry> Parse(string contents)
    {
        var entries = new List<SpeakingEntry>();
        foreach (var line in contents.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonSerializer.Deserialize<SpeakingEntry>(line.Trim(), Options) is { } entry) entries.Add(entry);
            }
            // The last line of a recording that ended abruptly may be torn.
            catch (JsonException) { }
        }
        return entries;
    }

    /// <summary>The turns in order, each with the name its source was found to have, whenever that was.</summary>
    public static IReadOnlyList<SpeakingTurn> Turns(IReadOnlyList<SpeakingEntry> entries)
    {
        var names = new Dictionary<long, string>();
        foreach (var entry in entries)
            if (entry is { From: null, Source: { } source, Name: { } name }) names[source] = name;
        return
        [
            .. entries
                .Where(entry => entry.From is not null && entry.To > entry.From && (entry.Source is not null || entry.Name is not null))
                .Select(entry =>
                {
                    var name = entry.Source is { } source ? names.GetValueOrDefault(source) : entry.Name;
                    // Somebody who dropped out and came back has a new number and is still one person.
                    return new SpeakingTurn(entry.From!.Value, entry.To!.Value, name ?? $"#{entry.Source}", name);
                })
                .OrderBy(turn => turn.From),
        ];
    }

    public static IReadOnlyList<SpeakingTurn> Read(string sessionDirectory)
    {
        var path = Path.Combine(sessionDirectory, FileName);
        try
        {
            return File.Exists(path) ? Turns(Parse(File.ReadAllText(path, Encoding.UTF8))) : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Appends and closes at once: the folder is renamed when the meeting gets its title.</summary>
    public static void Append(string sessionDirectory, SpeakingEntry entry) =>
        File.AppendAllText(Path.Combine(sessionDirectory, FileName), Format(entry) + "\n", new UTF8Encoding(false));

    /// <summary>Takes these stretches out of the turns, and leaves what was said before and after. Throws when the file cannot be read or written.</summary>
    public static void Remove(string sessionDirectory, IReadOnlyList<(long From, long To)> stretches)
    {
        var path = Path.Combine(sessionDirectory, FileName);
        if (!File.Exists(path)) return;
        IEnumerable<SpeakingEntry> kept = Parse(File.ReadAllText(path, Encoding.UTF8));
        foreach (var stretch in stretches) kept = kept.SelectMany(entry => Outside(entry, stretch.From, stretch.To));
        AtomicFiles.Write(path, string.Concat(kept.Select(entry => Format(entry) + "\n")));
    }

    private static IEnumerable<SpeakingEntry> Outside(SpeakingEntry entry, long from, long to)
    {
        if (entry is not { From: { } start, To: { } end } || end <= from || start >= to) return [entry];
        return new[] { entry with { To = from }, entry with { From = to } }.Where(part => part.To > part.From);
    }
}
