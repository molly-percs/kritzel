using Kritzel.Core.Calendar;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.Core.Processing;

/// <summary>
/// What the people of a meeting's appointment add to its notes: the spelling
/// of their names for the summary, a line in the transcript, and the names
/// the speaker naming may choose from. Only names leave this class; e-mail
/// addresses stay in attendees.json on this computer.
/// </summary>
public static class AttendeeContext
{
    /// <summary>
    /// The note for the summary's instructions. It sits beside the template
    /// rather than in it, so a person's own template keeps working unchanged.
    /// </summary>
    public static string SummaryInstruction(IReadOnlyList<Attendee> attendees)
    {
        if (attendees.Count == 0) return "";
        return "Participants according to the calendar invitation: " + Names(attendees) + ". " +
            "Write these names exactly as spelled here whenever the transcript refers to one of these people, even where the transcript spells them differently. " +
            "Do not invent people: name only those the transcript mentions or who appear in this list. " +
            "Being invited does not prove that someone attended; when the notes list who took part, go by the transcript where it shows who was there.";
    }

    /// <summary>The instructions with the note about the participants added, when there are any.</summary>
    public static string WithSummaryInstruction(string system, IReadOnlyList<Attendee> attendees) =>
        attendees.Count == 0 ? system : system + "\n\n" + SummaryInstruction(attendees);

    /// <summary>The line under the transcript's heading: "Participants: A, B, C", or null without anybody.</summary>
    public static string? HeaderLine(IReadOnlyList<Attendee> attendees) =>
        attendees.Count == 0 ? null : T("Participants", "Teilnehmer") + ": " + Names(attendees);

    /// <summary>
    /// The invited people a voice may still be given: everybody but those
    /// already named, so the person recording, whose name comes from the
    /// settings, is not offered again for somebody else's voice.
    /// </summary>
    public static IReadOnlyList<string> SpeakerCandidates(IReadOnlyList<Attendee> attendees, IEnumerable<string> knownNames)
    {
        var known = knownNames.Select(AttendeeNames.Fold).ToArray();
        return attendees
            .Where(attendee =>
            {
                var words = Words(attendee.Name).Select(AttendeeNames.Fold).ToArray();
                return !known.Any(name => name == AttendeeNames.Fold(attendee.Name)
                    || words.All(word => Words(name).Contains(word)));
            })
            .Select(attendee => attendee.Name)
            .ToArray();
    }

    /// <summary>What the speaker naming is told about the candidates, or nothing without any.</summary>
    public static string SpeakerInstruction(IReadOnlyList<string> candidates) =>
        candidates.Count == 0
            ? ""
            : "The calendar invitation lists these people: " + string.Join(", ", candidates) + ". " +
              "When the transcript's evidence points to one of them, return their name exactly as written in this list. " +
              "Someone not on the list may still have joined; name them only on the same strong evidence.";

    /// <summary>
    /// The invited person a proposed name means, spelled as the invitation
    /// spells them: "Deniz" or "Herr yildiz" becomes "Deniz Yildiz" when
    /// exactly one invited person has every word of it in their name, up to
    /// case and umlauts. Null when none or several do.
    /// </summary>
    public static string? PreferredSpelling(string proposed, IReadOnlyList<Attendee> attendees)
    {
        var words = Words(proposed).Where(word => !Salutations.Contains(word)).ToArray();
        if (words.Length == 0) return null;
        var matches = attendees
            .Where(attendee =>
            {
                var parts = Words(attendee.Name);
                return words.All(word => parts.Any(part => AttendeeNames.Fold(part) == AttendeeNames.Fold(word)));
            })
            .Select(attendee => attendee.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static readonly HashSet<string> Salutations = new(StringComparer.OrdinalIgnoreCase)
    {
        "Herr", "Herrn", "Frau", "Mr", "Mr.", "Mrs", "Mrs.", "Ms", "Ms.", "Dr", "Dr.", "Prof", "Prof.",
    };

    private static string Names(IReadOnlyList<Attendee> attendees) => string.Join(", ", attendees.Select(attendee => attendee.Name));

    private static string[] Words(string name) => name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}

