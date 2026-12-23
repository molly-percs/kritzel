using System.Globalization;
using System.Text;

namespace Kritzel.Core.Captions;

/// <summary>
/// One caption line as it finally stood: its last text and speaker, when it
/// first appeared and when its text last changed. Both moments are screen
/// time, which runs a second or three behind the audio the line was heard in.
/// </summary>
public sealed record CaptionLine(string Id, string Speaker, string Text, long FirstSeenMs, long LastChangedMs);

/// <summary>Who Teams said was speaking when, built from the sightings in captions.jsonl.</summary>
public sealed class SpeakerTimeline
{
    /// <summary>How far apart a line and its re-rendered copy may first appear and still be taken for one line.</summary>
    private const long DuplicateWindowMs = 8000;

    public IReadOnlyList<CaptionLine> Lines { get; }

    private SpeakerTimeline(IReadOnlyList<CaptionLine> lines) => Lines = lines;

    public static SpeakerTimeline Empty { get; } = new([]);

    public IReadOnlyList<string> Speakers => Lines.Select(line => line.Speaker).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>
    /// Keeps the latest text and speaker for every line id. Teams also renders a
    /// line anew under a fresh id now and then; a later line by the same speaker
    /// whose words start the same way as an earlier one is that same line again,
    /// and counting it twice would make one sentence look like two turns.
    /// </summary>
    public static SpeakerTimeline Build(IEnumerable<CaptionEvent> events)
    {
        var byId = new Dictionary<string, (string Speaker, string Text, long First, long Changed)>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var caption in events.OrderBy(caption => caption.Ms))
        {
            var text = caption.Text.Trim();
            var speaker = caption.Speaker.Trim();
            if (!byId.TryGetValue(caption.Line, out var line))
            {
                byId[caption.Line] = (speaker, text, caption.Ms, caption.Ms);
                order.Add(caption.Line);
                continue;
            }
            byId[caption.Line] = (
                speaker.Length > 0 ? speaker : line.Speaker,
                text,
                line.First,
                text == line.Text ? line.Changed : caption.Ms);
        }

        var lines = new List<CaptionLine>();
        foreach (var id in order)
        {
            var (speaker, text, first, changed) = byId[id];
            if (speaker.Length == 0 || Tokens.Sequence(text).Count == 0) continue;
            var candidate = new CaptionLine(id, speaker, text, first, changed);
            var copy = lines.FindLastIndex(earlier => earlier.Speaker == speaker
                && Math.Abs(candidate.FirstSeenMs - earlier.FirstSeenMs) <= DuplicateWindowMs
                && SameLine(earlier.Text, candidate.Text));
            if (copy < 0)
            {
                lines.Add(candidate);
                continue;
            }
            var earlierLine = lines[copy];
            lines[copy] = earlierLine with
            {
                Text = Tokens.Of(candidate.Text).Count >= Tokens.Of(earlierLine.Text).Count ? candidate.Text : earlierLine.Text,
                FirstSeenMs = Math.Min(earlierLine.FirstSeenMs, candidate.FirstSeenMs),
                LastChangedMs = Math.Max(earlierLine.LastChangedMs, candidate.LastChangedMs),
            };
        }
        return new SpeakerTimeline(lines.OrderBy(line => line.FirstSeenMs).ToArray());
    }

    private static bool SameLine(string a, string b)
    {
        var left = Tokens.Sequence(a);
        var right = Tokens.Sequence(b);
        var shorter = Math.Min(left.Count, right.Count);
        if (shorter == 0) return false;
        for (var index = 0; index < shorter; index++)
            if (left[index] != right[index]) return false;
        return true;
    }
}

/// <summary>Words reduced to what two speech recognisers agree on: lower case, no accents, no punctuation.</summary>
public static class Tokens
{
    // Filler and function words occur in everybody's lines, so a match on them
    // says nothing about who spoke.
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "der", "die", "das", "und", "ist", "ich", "du", "wir", "ihr", "sie", "es", "er", "ein", "eine", "einen", "dem", "den",
        "zu", "in", "im", "mit", "auf", "fur", "von", "so", "ja", "nein", "auch", "noch", "nur", "dann", "da", "was", "wie",
        "dass", "hab", "habe", "haben", "hat", "sind", "war", "mal", "schon", "jetzt", "also", "ok", "okay", "genau", "aber",
        "nicht", "oder", "mhm", "ah", "eh", "ahm", "hm", "the", "a", "an", "and", "is", "to", "of", "it", "that", "this",
        "you", "we", "i", "in", "on", "for", "so", "yes", "no", "yeah", "be", "are", "was", "uh", "um", "just", "but", "not",
    };

    /// <summary>The words in order, filler included, for comparing two renderings of one line.</summary>
    public static IReadOnlyList<string> Sequence(string text)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        foreach (var character in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(character)) current.Append(char.ToLowerInvariant(character));
            else if (character is '\'' or '’') continue;
            else Flush();
        }
        Flush();
        return words;

        void Flush()
        {
            if (current.Length > 0) words.Add(current.ToString());
            current.Clear();
        }
    }

    /// <summary>The distinct words that can tell one speaker's line from another's.</summary>
    public static IReadOnlySet<string> Of(string text) =>
        Sequence(text).Where(word => word.Length >= 2 && !Common.Contains(word)).ToHashSet(StringComparer.Ordinal);
}
