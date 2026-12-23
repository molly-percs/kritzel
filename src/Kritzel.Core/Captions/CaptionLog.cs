using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kritzel.Core.Captions;

/// <summary>
/// One sighting of a Teams caption line: who Teams says is speaking and what
/// the line reads at that moment. A line that grows or is corrected is seen
/// again under the same <see cref="Line"/> id with its newer text.
/// </summary>
/// <param name="Ms">Milliseconds since the recording started, the clock the transcript uses too.</param>
/// <param name="Line">An id that stays the same while Teams keeps revising one caption line.</param>
public sealed record CaptionEvent(
    [property: JsonPropertyName("ms")] long Ms,
    [property: JsonPropertyName("line")] string Line,
    [property: JsonPropertyName("speaker")] string Speaker,
    [property: JsonPropertyName("text")] string Text);

/// <summary>
/// captions.jsonl in the session folder: one caption sighting per line, so a
/// recording that ends abruptly still leaves every line written up to then.
/// </summary>
public static class CaptionLog
{
    public const string FileName = "captions.jsonl";
    public const string DiagnosticFileName = "captions-diagnostic.json";

    private static readonly JsonSerializerOptions Options = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Format(CaptionEvent caption) => JsonSerializer.Serialize(caption, Options);

    /// <summary>Every readable sighting; a torn last line from a crash is skipped rather than failing the whole log.</summary>
    public static IReadOnlyList<CaptionEvent> Parse(string contents)
    {
        var events = new List<CaptionEvent>();
        foreach (var line in contents.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonSerializer.Deserialize<CaptionEvent>(line.Trim(), Options) is { Line: not null, Speaker: not null, Text: not null } caption)
                    events.Add(caption);
            }
            catch (JsonException) { }
        }
        return events;
    }

    public static IReadOnlyList<CaptionEvent> Read(string sessionDirectory)
    {
        var path = Path.Combine(sessionDirectory, FileName);
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllText(path, Encoding.UTF8)) : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Appends and closes at once: the folder is renamed when the meeting gets
    /// its title, and an open handle would stand in the way of that.
    /// </summary>
    public static void Append(string sessionDirectory, CaptionEvent caption) =>
        File.AppendAllText(Path.Combine(sessionDirectory, FileName), Format(caption) + "\n", new UTF8Encoding(false));
}
