using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kritzel.Core.Calendar;

namespace Kritzel.Core.Processing;

public sealed record TranscriptSegment(
    [property: JsonPropertyName("start_ms")] long StartMs,
    [property: JsonPropertyName("end_ms")] long EndMs,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("speaker")] string? Speaker = null);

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
}

public static class TranscriptWriter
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
        await AtomicFiles.WriteTextAsync(
                Path.Combine(directory, "transcript.json"),
                JsonSerializer.Serialize(transcript, JsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public static string RenderMarkdown(
        string title,
        TranscriptDocument transcript,
        IReadOnlyDictionary<string, string>? speakerNames = null,
        IReadOnlyList<Attendee>? attendees = null,
        IReadOnlyList<MeetingMark>? marks = null)
    {
        attendees ??= [];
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
            var time = TimeSpan.FromMilliseconds(Math.Max(0, segment.StartMs));
            var timestamp = time.TotalHours >= 1
                ? time.ToString("h\\:mm\\:ss", CultureInfo.InvariantCulture)
                : time.ToString("m\\:ss", CultureInfo.InvariantCulture);
            var speaker = segment.Speaker is null
                ? "speaker"
                : speakerNames?.GetValueOrDefault(segment.Speaker) ?? segment.Speaker;
            result.Append("**[").Append(timestamp).Append("] ").Append(speaker).Append(":** ")
                .AppendLine(segment.Text.Trim()).AppendLine();
        }
        foreach (var mark in placed[transcript.Segments.Count]) result.AppendLine(MeetingMarks.Line(mark)).AppendLine();
        return result.ToString();
    }
}
