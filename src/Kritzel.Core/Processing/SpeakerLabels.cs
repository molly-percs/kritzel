namespace Kritzel.Core.Processing;

/// <summary>
/// The speaker labels a transcript carries: <c>me</c>
/// for the microphone, <c>them</c> for the call, and a letter after either when
/// diarization heard more than one voice on that side — "them A", "them B". A
/// side with one voice keeps the bare word: "them" beats "them A" when there is
/// nobody else it could be.
/// </summary>
public static class SpeakerLabels
{
    public const string Me = "me";
    public const string Them = "them";

    /// <summary>A label an engine hands over before the sides are counted.</summary>
    public static string Raw(string? side, string? voice) => $"{side}\u001F{voice}";

    /// <summary>Whether a label is of the microphone side: bare, with a letter, or still <see cref="Raw"/>.</summary>
    public static bool IsMe(string? label) => IsOf(Me, label);

    /// <summary>Whether a label is of the call side, in the same three forms.</summary>
    public static bool IsThem(string? label) => IsOf(Them, label);

    private static bool IsOf(string side, string? label) =>
        label?.StartsWith(side, StringComparison.OrdinalIgnoreCase) == true && (label.Length == side.Length || label[side.Length] is ' ' or '\u001F');

    /// <summary>Turns every <see cref="Raw"/> label into its final form.</summary>
    public static IReadOnlyList<TranscriptSegment> Assign(IReadOnlyList<TranscriptSegment> segments)
    {
        var voices = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var segment in segments)
        {
            if (!TrySplit(segment.Speaker, out var side, out var voice)) continue;
            if (!voices.TryGetValue(side, out var list)) voices[side] = list = [];
            if (!list.Contains(voice)) list.Add(voice);
        }
        return segments.Select(segment =>
        {
            if (!TrySplit(segment.Speaker, out var side, out var voice)) return segment;
            var list = voices[side];
            var letter = Letter(list.IndexOf(voice));
            var label = side.Length == 0 ? letter
                : list.Count == 1 ? side
                : $"{side} {letter}";
            return segment with { Speaker = label };
        }).ToArray();
    }

    /// <summary>
    /// The typed names that may follow their labels into a new transcript. Voices
    /// told apart on this computer get their letters anew each time, so once a side
    /// has another number of voices, "them B" may be somebody else: no name is
    /// better than a wrong one. Transcripts without such voices keep every name, as ever.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Carry(
        IReadOnlyDictionary<string, string> names, TranscriptDocument? before, TranscriptDocument after)
    {
        if (before is null || before.VoicesTold != true && after.VoicesTold != true) return names;
        var changed = new[] { Me, Them }.Where(side => Voices(before, side) != Voices(after, side)).ToArray();
        return names.Where(pair => !changed.Any(side => IsOf(side, pair.Key) && pair.Key.Length > side.Length)).ToDictionary();

        static int Voices(TranscriptDocument transcript, string side) =>
            transcript.Segments.Select(segment => segment.Speaker).Where(label => IsOf(side, label)).Distinct().Count();
    }

    /// <summary>How a label reads in the window: "me" and "them" in the interface language.</summary>
    public static string Display(string label) => label switch
    {
        Me => Localization.Localized.T("me", "ich"),
        Them => Localization.Localized.T("them", "Gegenseite"),
        _ when label.StartsWith("them ", StringComparison.Ordinal) => Localization.Localized.T("them", "Gegenseite") + label[4..],
        _ when label.StartsWith("me ", StringComparison.Ordinal) => Localization.Localized.T("me", "ich") + label[2..],
        _ => label,
    };

    private static bool TrySplit(string? label, out string side, out string voice)
    {
        side = voice = "";
        var separator = label?.IndexOf('\u001F') ?? -1;
        if (separator < 0) return false;
        side = label![..separator];
        voice = label[(separator + 1)..];
        return true;
    }

    private static string Letter(int index) =>
        index < 26 ? ((char)('A' + index)).ToString() : "A" + (char)('A' + index - 26);
}
