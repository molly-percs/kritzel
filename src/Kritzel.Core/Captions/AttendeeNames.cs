using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kritzel.Core.Captions;

public sealed record Attendee(string Name, string? Email);

/// <summary>
/// Teams shows a person's display name, which is often written another way
/// than the invitation has it: "Müller, Anna (Gast)" for "Anna Müller". The
/// invitation's spelling is the one the person chose for the meeting, so a
/// caption name takes it, but only when exactly one attendee fits.
/// </summary>
public static partial class AttendeeNames
{
    public const string FileName = "attendees.json";

    /// <summary>
    /// attendees.json as another part of kritzel writes it: a list of
    /// {name, email, role}, bare or under "attendees". Anything unreadable is
    /// simply no attendees, since the names are a refinement and never required.
    /// </summary>
    public static IReadOnlyList<Attendee> Read(string sessionDirectory)
    {
        var path = Path.Combine(sessionDirectory, FileName);
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static IReadOnlyList<Attendee> Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("attendees", out var inner)) root = inner;
            if (root.ValueKind != JsonValueKind.Array) return [];
            var attendees = new List<Attendee>();
            foreach (var item in root.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var name = item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                var email = item.TryGetProperty("email", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                if (name.Trim().Length > 0 || !string.IsNullOrWhiteSpace(email)) attendees.Add(new Attendee(name.Trim(), email?.Trim()));
            }
            return attendees;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The attendee's spelling for a caption name, or the caption name itself when no single attendee clearly fits.</summary>
    public static string Spell(string captionName, IReadOnlyList<Attendee> attendees)
    {
        var caption = Parts(captionName);
        if (caption.Count == 0) return captionName.Trim();
        var matches = attendees.Where(attendee => Fits(caption, Parts(attendee.Name.Length > 0 ? attendee.Name : FromEmail(attendee.Email))))
            .Select(attendee => attendee.Name.Length > 0 ? attendee.Name : null)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return matches is [{ } only] ? only : Clean(captionName);
    }

    /// <summary>Whether two ways of writing a name are one person's, by the same rule.</summary>
    public static bool SamePerson(string a, string b) => Fits(Parts(a), Parts(b));

    /// <summary>
    /// The same words, or every word of the shorter name in the longer one when
    /// the shorter has at least two: "Anna Müller" fits "Anna Maria Müller".
    /// A first name alone fits too many people to count.
    /// </summary>
    private static bool Fits(IReadOnlySet<string> a, IReadOnlySet<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return false;
        if (a.SetEquals(b)) return true;
        var (shorter, longer) = a.Count <= b.Count ? (a, b) : (b, a);
        return shorter.Count >= 2 && shorter.IsSubsetOf(longer);
    }

    /// <summary>A caption name without the tags Teams adds: "(Gast)", "(External)", "[Org]".</summary>
    private static string Clean(string name)
    {
        var bare = Tags().Replace(name, " ").Trim();
        var comma = bare.IndexOf(',');
        if (comma > 0 && bare.IndexOf(',', comma + 1) < 0)
            bare = $"{bare[(comma + 1)..].Trim()} {bare[..comma].Trim()}";
        return Spaces().Replace(bare, " ").Trim();
    }

    private static IReadOnlySet<string> Parts(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? new HashSet<string>()
            : Tokens.Sequence(Clean(name)).Select(Fold).ToHashSet(StringComparer.Ordinal);

    /// <summary>"mueller" in an address and "Müller" on screen are the same word.</summary>
    private static string Fold(string word) =>
        word.Replace("ß", "ss").Replace("ae", "a").Replace("oe", "o").Replace("ue", "u");

    private static string? FromEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        var local = email.Split('@')[0];
        return string.Join(' ', local.Split(['.', '_', '-'], StringSplitOptions.RemoveEmptyEntries));
    }

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
