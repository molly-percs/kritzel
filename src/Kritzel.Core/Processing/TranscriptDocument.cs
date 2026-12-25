using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Kritzel.Core.Calendar;

namespace Kritzel.Core.Processing;

public sealed record TranscriptSegment(
    [property: JsonPropertyName("start_ms")] long StartMs,
    [property: JsonPropertyName("end_ms")] long EndMs,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("speaker")] string? Speaker = null)
{
    /// <summary>What somebody changed in these words by hand; null when nothing.</summary>
    [JsonPropertyName("edits"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WordEdit>? Edits { get; init; }

    /// <summary>The words as they are read: corrected, and as somebody changed them.</summary>
    public string Words(Corrections corrections) => corrections.Apply(Text.Trim(), Edits);
}

public sealed record TranscriptDocument(
    [property: JsonPropertyName("engine")] string Engine,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("segments")] IReadOnlyList<TranscriptSegment> Segments)
{
    /// <summary>
    /// Whether kritzel told the voices apart itself: null when it did not try,
    /// false when it tried and could not. Where it did, a side without letters
    /// is one voice and not a room nobody listened to.
    /// </summary>
    [JsonPropertyName("voices_told"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? VoicesTold { get; init; }

    /// <summary>
    /// The misheard words this transcript puts right, taken from the dictionary
    /// when it was made and from corrections in it since; null when none.
    /// </summary>
    [JsonPropertyName("corrections"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? Rules { get; init; }

    public Corrections Corrections() => Rules is null ? Processing.Corrections.None : new Corrections(Rules);
}

public static partial class TranscriptWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static async Task WriteAsync(
        string directory,
        string title,
        TranscriptDocument transcript,
        IReadOnlyDictionary<string, string>? speakerNames = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<Attendee>? attendees = null)
    {
        Directory.CreateDirectory(directory);
        var markdown = RenderMarkdown(title, transcript, speakerNames, attendees, MeetingMarks.Read(directory));
        await AtomicFiles.WriteTextAsync(Path.Combine(directory, "transcript.md"), markdown, cancellationToken)
            .ConfigureAwait(false);
        await WriteWordsAsync(directory, transcript, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>transcript.json alone.</summary>
    public static Task WriteWordsAsync(string directory, TranscriptDocument transcript, CancellationToken cancellationToken = default) =>
        AtomicFiles.WriteTextAsync(Path.Combine(directory, "transcript.json"), JsonSerializer.Serialize(transcript, JsonOptions), cancellationToken);

    /// <summary>When a line begins, as its head says it.</summary>
    public static string Time(TranscriptSegment segment)
    {
        var time = TimeSpan.FromMilliseconds(Math.Max(0, segment.StartMs));
        return time.ToString(time.TotalHours >= 1 ? "h\\:mm\\:ss" : "m\\:ss", CultureInfo.InvariantCulture);
    }

    public static string RenderMarkdown(
        string title,
        TranscriptDocument transcript,
        IReadOnlyDictionary<string, string>? speakerNames = null,
        IReadOnlyList<Attendee>? attendees = null,
        IReadOnlyList<MeetingMark>? marks = null)
    {
        attendees ??= [];
        var corrections = transcript.Corrections();
        var placed = MeetingMarks.Placed(transcript.Segments, marks ?? []);
        var result = new StringBuilder()
            .Append("# ").AppendLine(title)
            .AppendLine();
        // The people of the meeting's appointment, when the calendar gave any:
        // a paragraph of its own in italics, so it reads as a quiet note under
        // the heading and not as the first thing somebody said.
        if (AttendeeContext.HeaderLine(attendees) is { } participants) result.Append('*').Append(participants).AppendLine("*").AppendLine();
        result.Append("engine: ").Append(transcript.Engine).Append(" (").Append(transcript.Model).AppendLine(")");
        if (speakerNames is { Count: > 0 })
        {
            result.Append("speakers: ").AppendLine(string.Join(", ", speakerNames.Select(pair => $"{pair.Key} → {pair.Value}")));
        }
        result.AppendLine();
        for (var index = 0; index < transcript.Segments.Count; index++)
        {
            var segment = transcript.Segments[index];
            foreach (var mark in placed[index]) result.AppendLine(MeetingMarks.Line(mark)).AppendLine();
            var speaker = segment.Speaker is null
                ? "speaker"
                : speakerNames?.GetValueOrDefault(segment.Speaker) ?? segment.Speaker;
            result.Append("**[").Append(Time(segment)).Append("] ").Append(speaker).Append(":** ")
                .AppendLine(segment.Words(corrections)).AppendLine();
        }
        foreach (var mark in placed[transcript.Segments.Count]) result.AppendLine(MeetingMarks.Line(mark)).AppendLine();
        return result.ToString();
    }

    /// <summary>
    /// A transcript.md after its corrections changed; null when it stays as it is.
    /// One that reads exactly as kritzel wrote it is written again. In one that
    /// somebody edited, or an earlier version wrote, only the words change.
    /// </summary>
    /// <param name="written">What kritzel wrote before.</param>
    /// <param name="wanted">What it would write now, with these corrections.</param>
    public static string? Recorrect(string markdown, string written, string wanted, Corrections after)
    {
        if (markdown == wanted) return null;
        if (markdown == written) return wanted;
        return PutRight(markdown, after) is var changed && changed != markdown ? changed : null;
    }

    private static string PutRight(string markdown, Corrections corrections)
    {
        var lines = markdown.Split('\n');
        for (var index = 0; index < lines.Length; index++)
            if (Spoken().Match(lines[index]) is { Success: true, Length: var start })
                lines[index] = lines[index][..start] + corrections.Apply(lines[index][start..]);
        return string.Join('\n', lines);
    }

    /// <summary>
    /// The transcript.md with other words in one line. When it reads as kritzel
    /// wrote it, it is written again; in any other only this line changes, and
    /// the words the corrections put right.
    /// </summary>
    /// <returns>Null when the line is not there any more, or says something else by now.</returns>
    public static string? Reword(string markdown, SpokenLine line, string words, string? written, string rewritten, Corrections after)
    {
        if (markdown == written) return rewritten;
        var lines = SpokenLines(markdown);
        if (line.Number >= lines.Count || lines[line.Number] is var there && (there.Time != line.Time || there.Words != line.Words)) return null;
        return PutRight(markdown[..there.At], after) + markdown[there.At..there.WordsAt] + words + PutRight(markdown[there.End..], after);
    }

    /// <summary>The lines somebody said, in order.</summary>
    public static IReadOnlyList<SpokenLine> SpokenLines(string markdown)
    {
        var result = new List<SpokenLine>();
        for (var start = 0; start < markdown.Length;)
        {
            var end = markdown.IndexOf('\n', start) is var found and >= 0 ? found : markdown.Length;
            var line = markdown[start..end].TrimEnd('\r');
            if (Spoken().Match(line) is { Success: true } match)
                result.Add(new SpokenLine(result.Count, start, start + match.Length, start + line.Length, match.Groups["time"].Value, line[2..(match.Length - 3)], line[match.Length..]));
            start = end + 1;
        }
        return result;
    }

    /// <summary>Everything before the words in a line somebody said.</summary>
    [GeneratedRegex(@"^\*\*\[(?<time>[\d:]+)\] .*?:\*\* ")]
    private static partial Regex Spoken();
}

/// <summary>A line of transcript.md that somebody said.</summary>
/// <param name="Number">Which of the spoken lines it is, from 0.</param>
/// <param name="At">Where in the file the line, its words and its end are.</param>
/// <param name="Head">The time and who said it, as read.</param>
public sealed record SpokenLine(int Number, int At, int WordsAt, int End, string Time, string Head, string Words);
