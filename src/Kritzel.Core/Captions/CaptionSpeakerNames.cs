using Kritzel.Core.Processing;

namespace Kritzel.Core.Captions;

/// <summary>What caption names did to a transcript: its new labels, and the name for each label that is new.</summary>
public sealed record CaptionNaming(TranscriptDocument Transcript, IReadOnlyDictionary<string, string> Names)
{
    public bool Changed => Names.Count > 0;

    /// <summary>Where the names come from, for speakers.json.</summary>
    public string Source { get; init; } = CaptionSpeakerNames.Source;
}

/// <summary>
/// Turns an alignment into the transcript's own vocabulary. Every caption
/// speaker on the call side gets a label of the form "them C", which the
/// transcript and speakers.json already understand, with a letter no label
/// or name in the session uses yet, so a name somebody typed for "them A"
/// never ends up on someone else. Segments nobody could be sure of keep
/// their old label and stay "Gegenseite", unless their voice as a whole is
/// known to be one caption speaker's: then it takes that name with everything
/// it said, or one person would stand there under two labels.
/// </summary>
public static class CaptionSpeakerNames
{
    public const string Source = "teams-captions";
    /// <summary>The bot heard it in the call.</summary>
    public const string BotSource = "teams-bot";

    public static bool IsCallSide(string? label) => SpeakerLabels.IsThem(label);

    /// <summary>
    /// Whether a label is one voice. The bare "them" is one only where somebody
    /// listened for voices and heard no second one; otherwise it may be a whole room.
    /// </summary>
    private static bool IsVoice(string? label, bool told) => IsCallSide(label) && (told || label!.Length > SpeakerLabels.Them.Length);

    public static CaptionNaming Apply(
        TranscriptDocument transcript,
        SpeakerTimeline timeline,
        IReadOnlyList<Attendee> attendees,
        IReadOnlyDictionary<string, string> existingNames,
        string? ownName)
    {
        if (timeline.Lines.Count == 0) return new CaptionNaming(transcript, new Dictionary<string, string>());
        return Label(transcript, SpeakerAlignment.Align(Input(transcript), timeline, IsCallSide, ownName), attendees, existingNames);
    }

    /// <summary>The same with the turns the bot heard in the call, which say who and when but not what.</summary>
    public static CaptionNaming Apply(
        TranscriptDocument transcript,
        IReadOnlyList<SpeakingTurn> turns,
        IReadOnlyList<Attendee> attendees,
        IReadOnlyDictionary<string, string> existingNames,
        string? ownName)
    {
        if (turns.Count == 0) return new CaptionNaming(transcript, new Dictionary<string, string>());
        return Label(transcript, SpeakingAlignment.Align(Input(transcript), turns, IsCallSide, ownName), attendees, existingNames) with { Source = BotSource };
    }

    private static AlignmentSegment[] Input(TranscriptDocument transcript) =>
        [.. transcript.Segments.Select(segment => new AlignmentSegment(segment.StartMs, segment.EndMs, segment.Text, segment.Speaker))];

    private static CaptionNaming Label(
        TranscriptDocument transcript,
        AlignmentResult result,
        IReadOnlyList<Attendee> attendees,
        IReadOnlyDictionary<string, string> existingNames)
    {
        if (result.Named == 0) return new CaptionNaming(transcript, new Dictionary<string, string>());

        var taken = new HashSet<string>(transcript.Segments.Select(segment => segment.Speaker).OfType<string>(), StringComparer.Ordinal);
        taken.UnionWith(existingNames.Keys);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var next = 0;
        var voices = WholeVoices(result.Segments, transcript.VoicesTold == true, VoiceRules.Default);
        string? CaptionSpeaker(AlignedSegment segment)
        {
            var whole = segment.Speaker is null ? null : voices.FirstOrDefault(voice => voice.Label == segment.Speaker)?.Speaker;
            var speaker = segment.CaptionSpeaker ?? whole;
            // A name typed for a voice counts for more than what the captions call it.
            return speaker == whole && existingNames.ContainsKey(segment.Speaker ?? "") ? null : speaker;
        }
        var speakers = result.Segments.Select(CaptionSpeaker).ToArray();
        foreach (var speaker in speakers.OfType<string>().Distinct(StringComparer.Ordinal))
        {
            // A voice that is one person's as a whole keeps its letter, and that person's second voice joins it.
            var label = voices.FirstOrDefault(voice => voice.Speaker == speaker && !existingNames.ContainsKey(voice.Label))?.Label;
            while (label is null)
            {
                var free = $"{SpeakerLabels.Them} {Letter(next++)}";
                if (!taken.Contains(free)) label = free;
            }
            taken.Add(label);
            labels[speaker] = label;
            names[label] = AttendeeNames.Spell(speaker, attendees);
        }

        var segments = result.Segments.Select((segment, index) => new TranscriptSegment(
            segment.StartMs, segment.EndMs, segment.Text,
            speakers[index] is { } speaker ? labels[speaker] : segment.Speaker)).ToArray();
        return new CaptionNaming(transcript with { Segments = segments }, names);
    }

    private sealed record WholeVoice(string Label, string Speaker);

    /// <summary>The voices that are one caption speaker's throughout, as far as the captions can tell, in order of appearance.</summary>
    private static IReadOnlyList<WholeVoice> WholeVoices(IReadOnlyList<AlignedSegment> segments, bool told, VoiceRules rules)
    {
        var result = new List<WholeVoice>();
        foreach (var voice in segments.Where(segment => IsVoice(segment.Speaker, told) && segment.CaptionSpeaker is not null).GroupBy(segment => segment.Speaker!))
        {
            var total = voice.Sum(segment => segment.EndMs - segment.StartMs);
            if (voice.Count() < rules.CaptionLines || total < rules.CaptionMs) continue;
            var most = voice.GroupBy(segment => segment.CaptionSpeaker!, segment => segment.EndMs - segment.StartMs)
                .Select(speaker => (Speaker: speaker.Key, Time: speaker.Sum())).MaxBy(speaker => speaker.Time);
            if (most.Time >= total * rules.CaptionShare) result.Add(new WholeVoice(voice.Key, most.Speaker));
        }
        return result;
    }

    private static string Letter(int index) =>
        index < 26 ? ((char)('A' + index)).ToString() : "A" + (char)('A' + index - 26);
}
