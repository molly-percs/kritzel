using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Kritzel.Core.Calendar;

[JsonConverter(typeof(JsonStringEnumConverter<AttendeeRole>))]
public enum AttendeeRole
{
    Organizer,
    Required,
    Optional,
}

/// <summary>One person invited to a meeting, with the name as people write it.</summary>
public sealed record Attendee(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("email")] string? Email,
    [property: JsonPropertyName("role")] AttendeeRole Role);

/// <summary>
/// One recipient as Outlook hands it over, before any cleaning: the fields
/// Exchange keeps for a person, the display name and address of the invitation,
/// and whether Outlook itself calls it a room or a piece of equipment.
/// </summary>
public sealed record CalendarRecipient(
    AttendeeRole Role,
    string? DisplayName,
    string? Address,
    string? FirstName = null,
    string? LastName = null,
    bool IsResource = false);

/// <summary>
/// Where the people of a recording's appointment come from. Outlook in the app,
/// a fake in the tests, so everything after the read can be tested without one.
/// </summary>
public interface IAttendeeSource
{
    /// <summary>
    /// The recipients of the appointment that best matches the span, or none
    /// when there is no such appointment or the calendar does not answer.
    /// </summary>
    Task<IReadOnlyList<CalendarRecipient>> ReadAsync(DateTimeOffset start, DateTimeOffset end);
}

/// <summary>
/// Turns what Outlook knows about the people of a meeting into names as a person
/// would write them. Address books spell people "Yildiz, Deniz (Extern)" or
/// only as an address, and a summary or a transcript should say "Deniz Yildiz".
/// </summary>
public static partial class AttendeeNames
{
    /// <summary>
    /// More people than this are a town hall rather than a meeting, and a longer
    /// list would only crowd the prompt with names nobody says.
    /// </summary>
    public const int MaximumAttendees = 50;

    /// <summary>A distribution list larger than this is skipped rather than expanded.</summary>
    public const int MaximumListMembers = 30;

    /// <summary>
    /// Mailboxes that belong to a function rather than a person. Such a local
    /// part says nothing about anybody's name.
    /// </summary>
    private static readonly HashSet<string> FunctionalMailboxes = new(StringComparer.OrdinalIgnoreCase)
    {
        "info", "office", "kontakt", "contact", "support", "service", "admin", "team", "sales", "vertrieb", "mail",
        "hello", "hallo", "noreply", "no", "reply", "empfang", "reception", "buchhaltung", "accounting", "hr",
        "personal", "einkauf", "it", "helpdesk", "invoice", "rechnung", "post", "postfach", "meeting", "teams",
        "calendar", "kalender", "booking", "events",
    };

    /// <summary>
    /// Words that make an entry a room or a device: a meeting room is invited
    /// like a person in many calendars and is nobody who speaks.
    /// </summary>
    private static readonly string[] RoomWords =
        ["raum", "room", "saal", "beamer", "projektor", "projector", "konferenz", "besprechung", "meetingpoint", "lounge"];

    /// <summary>Particles that stay lower case inside a name, as in "Ursula von der Leyen".</summary>
    private static readonly HashSet<string> Particles = new(StringComparer.OrdinalIgnoreCase)
    {
        "von", "van", "der", "den", "de", "del", "della", "di", "da", "du", "la", "le", "zu", "zur", "vom", "ten", "ter", "y",
    };

    /// <summary>
    /// The people worth a name, cleaned, without rooms, and each person once —
    /// the organizer's entry winning over the same person as an attendee, since
    /// Outlook lists the organizer among the attendees too.
    /// </summary>
    /// <remarks>
    /// One person often comes several times: as the organizer and an attendee,
    /// with an external variant of the address ("…ext@…"), or under an alias of
    /// another domain. Each name is therefore listed once, and the spelling
    /// Exchange keeps for the person wins over one guessed from an address.
    /// </remarks>
    public static IReadOnlyList<Attendee> Clean(IEnumerable<CalendarRecipient> recipients, int maximum = MaximumAttendees)
    {
        var result = new List<(Attendee Person, bool Resolved)>();
        foreach (var recipient in recipients.OrderBy(recipient => recipient.Role))
        {
            if (Person(recipient) is not { } attendee) continue;
            var resolved = !string.IsNullOrWhiteSpace(recipient.FirstName) && !string.IsNullOrWhiteSpace(recipient.LastName);
            var index = result.FindIndex(known => SamePerson(known.Person, attendee));
            if (index >= 0)
            {
                // The earlier entry keeps its role, which sorting made the stronger one.
                if (resolved && !result[index].Resolved)
                    result[index] = (result[index].Person with { Name = attendee.Name, Email = result[index].Person.Email ?? attendee.Email }, true);
                continue;
            }
            if (result.Count >= maximum) continue;
            result.Add((attendee, resolved));
        }
        return result.Select(entry => entry.Person).ToArray();
    }

    /// <summary>One recipient as a person with a name, or null for a room, a list or an entry without a usable name.</summary>
    public static Attendee? Person(CalendarRecipient recipient)
    {
        if (recipient.IsResource || IsRoom(recipient.DisplayName)) return null;
        var email = Email(recipient.Address);
        var name = FromParts(recipient.FirstName, recipient.LastName);
        var display = Normalize(recipient.DisplayName);
        // A display name of two words or more is what the person or their
        // administrator chose, and beats any guess from the address.
        if (name is null && display is { } shown && Words(shown) >= 2) name = shown;
        name ??= FromEmail(email);
        // A single word is taken last, and not when it is a team's name like "Support".
        if (name is null && display is { } single && !FunctionalMailboxes.Contains(single)) name = single;
        return name is null ? null : new Attendee(name, email, recipient.Role);
    }

    /// <summary>
    /// "Yildiz, Deniz (Extern)" as "Deniz Yildiz": brackets and an employer
    /// after a dash or bar dropped, a comma read as last name first, and a name
    /// written all in capitals or all in small letters given its usual case.
    /// Null when what is left does not look like a person's name.
    /// </summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim().Trim('"', '\'');
        if (text.Contains('@')) return null;
        text = Brackets().Replace(text, " ");
        // "Yildiz, Deniz EXT" or "Deniz Yildiz.ext": a marker for a guest
        // account, which is nobody's name.
        text = ExternalMarker().Replace(text, " ").Trim().TrimEnd('.', ',', '-').Trim();
        foreach (var separator in new[] { " | ", " - ", " – ", " — ", " / " })
        {
            var cut = text.IndexOf(separator, StringComparison.Ordinal);
            if (cut > 0) text = text[..cut];
        }
        var parts = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2) text = parts[1] + " " + parts[0];
        else if (parts.Length > 2) return null;
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is 0 or > 5 || !words.All(NameWord().IsMatch)) return null;
        return string.Join(" ", words.Select((word, index) => Case(word, index)));
    }

    /// <summary>
    /// A name from the part of an address before the @: "deniz.yildiz" and
    /// "deniz_yildiz" as "Deniz Yildiz", "hans-peter.mueller" as
    /// "Hans-Peter Mueller". Umlauts written as "ue" stay so: whether a
    /// "Mueller" is a Müller is a guess, and a wrong letter in a name is worse
    /// than a plain one. An address of one word ("info", "dyildiz") or with an
    /// initial for the first name gives no name, since it cannot be told
    /// apart from a team mailbox or split correctly.
    /// </summary>
    public static string? FromEmail(string? email)
    {
        if (email is null) return null;
        var local = email[..email.IndexOf('@')];
        var plus = local.IndexOf('+');
        if (plus >= 0) local = local[..plus];
        local = Digits().Replace(local, "");
        var separators = local.Contains('.') || local.Contains('_') ? new[] { '.', '_' } : new[] { '-' };
        // "deniz.yildiz.ext" and "deniz.yildiz-extern" are the guest addresses
        // of the same person, and the marker goes with the digits.
        var words = local.Split(separators, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => ExternalSuffix().Replace(word, "").Trim('-'))
            .Where(word => word.Length > 0 && !ExternalWords.Contains(word))
            .ToArray();
        if (words.Length < 2 || words.Length > 4) return null;
        if (words[0].Length < 2 || words.Any(FunctionalMailboxes.Contains)) return null;
        if (!words.All(word => AddressWord().IsMatch(word))) return null;
        // A middle initial adds nothing a listener would hear.
        words = words.Where((word, index) => index == 0 || word.Length > 1).ToArray();
        if (words.Length < 2) return null;
        return string.Join(" ", words.Select((word, index) => Case(word.ToLowerInvariant(), index)));
    }

    /// <summary>
    /// Whether two entries are the same person: the same address, or the same
    /// name written alike up to case, accents and "ue" for "ü".
    /// </summary>
    public static bool SamePerson(Attendee left, Attendee right) =>
        left.Email is { } a && right.Email is { } b && a.Equals(b, StringComparison.OrdinalIgnoreCase)
        || Fold(left.Name) == Fold(right.Name);

    /// <summary>
    /// A name with its umlauts and ß spelled out and in small letters, so
    /// "Müller" and "Mueller" are found to be the same written name.
    /// </summary>
    public static string Fold(string text)
    {
        var builder = new StringBuilder(text.Length + 4);
        foreach (var character in text.ToLowerInvariant())
        {
            switch (character)
            {
                case 'ä': builder.Append("ae"); break;
                case 'ö': builder.Append("oe"); break;
                case 'ü': builder.Append("ue"); break;
                case 'ß': builder.Append("ss"); break;
                default:
                    // Accents other than the German umlauts are dropped: "José" is said "Jose".
                    var decomposed = character.ToString().Normalize(NormalizationForm.FormD);
                    foreach (var part in decomposed)
                        if (CharUnicodeInfo.GetUnicodeCategory(part) != UnicodeCategory.NonSpacingMark) builder.Append(part);
                    break;
            }
        }
        return builder.ToString();
    }

    private static string? FromParts(string? first, string? last)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(last)) return null;
        return Normalize(first.Trim() + " " + last.Trim());
    }

    private static string? Email(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        var text = address.Trim();
        if (text.StartsWith("smtp:", StringComparison.OrdinalIgnoreCase)) text = text[5..];
        var at = text.IndexOf('@');
        // An Exchange address ("/o=ExchangeLabs/...") is no address anybody can write to.
        return at > 0 && at < text.Length - 1 && !text.Contains(' ') && !text.StartsWith('/') ? text : null;
    }

    private static bool IsRoom(string? display)
    {
        if (string.IsNullOrWhiteSpace(display)) return false;
        // Whole words, and compounds that end in one ("Besprechungsraum",
        // "Boardroom") or begin with one of the long ones ("Konferenz1"); a
        // prefix or a short ending alone would take a "Saalfeld" or a "Broom"
        // for a room.
        return display.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Trim('(', ')', '[', ']', ',', '-', '.'))
            .Any(word => RoomWords.Any(room => word == room
                || word.Length >= room.Length + 3 && word.EndsWith(room, StringComparison.Ordinal)
                || room.Length >= 8 && word.StartsWith(room, StringComparison.Ordinal)));
    }

    private static int Words(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>
    /// "MUSTERMANN" and "mustermann" as "Mustermann", hyphenated parts each;
    /// a name already in mixed case, like "McLean", is left as it was written.
    /// </summary>
    private static string Case(string word, int index)
    {
        if (index > 0 && Particles.Contains(word)) return word.ToLowerInvariant();
        var hasUpper = word.Any(char.IsUpper);
        var hasLower = word.Any(char.IsLower);
        if (hasUpper && hasLower) return word;
        return string.Join("-", word.Split('-').Select(part => part.Length == 0
            ? part
            : char.ToUpperInvariant(part[0]) + part[1..].ToLowerInvariant()));
    }

    /// <summary>The words a guest account carries in its name or address, in any case.</summary>
    private static readonly HashSet<string> ExternalWords = new(StringComparer.OrdinalIgnoreCase) { "ext", "extern", "externe", "externer", "external" };

    [GeneratedRegex(@"(?<![\p{L}])(ext|extern|externe|externer|external)(?![\p{L}])\.?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ExternalMarker();

    [GeneratedRegex(@"-(ext|extern|externe|external)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ExternalSuffix();

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]", RegexOptions.CultureInvariant)]
    private static partial Regex Brackets();

    [GeneratedRegex(@"^\p{L}[\p{L}'’.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex NameWord();

    [GeneratedRegex(@"^[a-zA-Z]+(-[a-zA-Z]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex AddressWord();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Digits();
}

/// <summary>
/// attendees.json in a session's folder: who the calendar says was invited,
/// written once when the recording is kept and read by every later step.
/// It stays on this computer; only the names ever go to a language model.
/// </summary>
public static class AttendeeFile
{
    public const string FileName = "attendees.json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed record Contents(
        [property: JsonPropertyName("source")] string Source,
        [property: JsonPropertyName("attendees")] IReadOnlyList<Attendee> Attendees);

    /// <summary>The people of the session, or none when there is no file or it cannot be read.</summary>
    public static IReadOnlyList<Attendee> Read(string directory)
    {
        var path = Path.Combine(directory, FileName);
        try
        {
            if (!File.Exists(path)) return [];
            var contents = JsonSerializer.Deserialize<Contents>(File.ReadAllText(path), Options);
            return contents?.Attendees?.Where(attendee => !string.IsNullOrWhiteSpace(attendee?.Name)).ToArray() ?? [];
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A damaged list only costs the help with names; the meeting goes on without it.
            return [];
        }
    }

    /// <summary>
    /// The people of the session while participant names are switched on, and
    /// none while they are off: a list kept from earlier then changes nothing
    /// in the transcript, the summary or the speaker names.
    /// </summary>
    public static IReadOnlyList<Attendee> ReadIfEnabled(string directory, Configuration.AppSettings settings) =>
        settings.MeetingPrompts.OutlookAttendees ? Read(directory) : [];

    public static void Write(string directory, IReadOnlyList<Attendee> attendees)
    {
        var path = Path.Combine(directory, FileName);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Contents("outlook", attendees), Options), new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    /// <summary>
    /// Asks the calendar for the people of the appointment a recording over
    /// this span belongs to and writes them to the session. An existing list is
    /// kept, so a recording looked at again keeps the people it was held with.
    /// </summary>
    /// <returns>How many people were written; zero when there was nobody or the list was already there.</returns>
    public static async Task<int> RecordAsync(IAttendeeSource source, string directory, DateTimeOffset start, DateTimeOffset end)
    {
        if (File.Exists(Path.Combine(directory, FileName))) return 0;
        var attendees = AttendeeNames.Clean(await source.ReadAsync(start, end).ConfigureAwait(false));
        if (attendees.Count == 0) return 0;
        Write(directory, attendees);
        return attendees.Count;
    }
}
