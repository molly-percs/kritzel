using Kritzel.Core.Processing;

namespace Kritzel.Core.Captions;

/// <summary>What caption names did to a transcript: its new labels, and the name for each label that is new.</summary>
public sealed record CaptionNaming(TranscriptDocument Transcript, IReadOnlyDictionary<string, string> Names)
{
    public bool Changed => Names.Count > 0;
}

/// <summary>
/// Turns an alignment into the transcript's own vocabulary. Every caption
/// speaker on the call side gets a label of the form "them C", which the
/// transcript and speakers.json already understand, with a letter no label
/// or name in the session uses yet, so a name somebody typed for "them A"
/// never ends up on someone else. Segments nobody could be sure of keep
/// their old label and stay "Gegenseite".
/// </summary>
public static class CaptionSpeakerNames
{
    public const string Source = "teams-captions";

    public static bool IsCallSide(string? label) =>
        label is not null && (label == SpeakerLabels.Them || label.StartsWith(SpeakerLabels.Them + " ", StringComparison.Ordinal));

    public static CaptionNaming Apply(
        TranscriptDocument transcript,
        SpeakerTimeline timeline,
        IReadOnlyList<Attendee> attendees,
        IReadOnlyDictionary<string, string> existingNames,
        string? ownName)
    {
        var none = new CaptionNaming(transcript, new Dictionary<string, string>());
        if (timeline.Lines.Count == 0) return none;
        var input = transcript.Segments.Select(segment => new AlignmentSegment(segment.StartMs, segment.EndMs, segment.Text, segment.Speaker)).ToArray();
        var result = SpeakerAlignment.Align(input, timeline, IsCallSide, ownName);
        if (result.Named == 0) return none;

        var taken = new HashSet<string>(transcript.Segments.Select(segment => segment.Speaker).OfType<string>(), StringComparer.Ordinal);
        taken.UnionWith(existingNames.Keys);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var next = 0;
        foreach (var speaker in result.Segments.Select(segment => segment.CaptionSpeaker).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            string label;
            do label = $"{SpeakerLabels.Them} {Letter(next++)}";
            while (taken.Contains(label));
            taken.Add(label);
            labels[speaker] = label;
            names[label] = AttendeeNames.Spell(speaker, attendees);
        }

        var segments = result.Segments.Select(segment => new TranscriptSegment(
            segment.StartMs, segment.EndMs, segment.Text,
            segment.CaptionSpeaker is { } speaker ? labels[speaker] : segment.Speaker)).ToArray();
        return new CaptionNaming(transcript with { Segments = segments }, names);
    }

    private static string Letter(int index) =>
        index < 26 ? ((char)('A' + index)).ToString() : "A" + (char)('A' + index - 26);
}
