using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Kritzel.Core.Processing;

/// <summary>
/// Where a finished transcript goes besides its session folder: a file in a
/// folder of the person's choosing — a Teams or SharePoint library synced by
/// OneDrive is one — and a page in a OneNote section. Named and shaped here; the
/// copying and the OneNote calls are the app's.
/// </summary>
public static partial class MeetingExport
{
    public const string UntitledMeeting = "Meeting";

    /// <summary>"2026-11-09 0901 Team- und Projekt-Wochenplanung.md": sorted by when, read by what.</summary>
    public static string FileName(DateTimeOffset started, string? title)
    {
        var name = InvalidFileNameCharacters().Replace(string.IsNullOrWhiteSpace(title) ? UntitledMeeting : title, " ");
        name = Whitespace().Replace(name, " ").Trim().TrimEnd('.', ' ');
        if (name.Length > 100) name = name[..100].TrimEnd();
        if (name.Length == 0) name = UntitledMeeting;
        return $"{started.LocalDateTime.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture)} {name}.md";
    }

    /// <summary>
    /// "2026-11-09 0901 Team- und Projekt-Wochenplanung Zusammenfassung.md": the
    /// transcript's name and a word more, so a summary filed into the transcript
    /// folder sorts beside its transcript and is told from it at a glance.
    /// </summary>
    public static string SummaryFileName(DateTimeOffset started, string? title) =>
        Path.GetFileNameWithoutExtension(FileName(started, title)) + " " + Localization.Localized.T("Summary", "Zusammenfassung") + ".md";

    /// <summary>A path in the folder that names no file yet: an export never writes over another.</summary>
    public static string UniquePath(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var number = 2; File.Exists(path); number++) path = Path.Combine(folder, $"{stem} ({number}){extension}");
        return path;
    }

    private static readonly XNamespace One = "http://schemas.microsoft.com/office/onenote/2013/onenote";

    /// <summary>
    /// The page OneNote is given: the meeting's name as its title, when it was
    /// held under it, then the transcript a paragraph a line. kritzel's own
    /// heading and engine line are left out — the page has a title, and which
    /// engine wrote it is nothing a reader of the notes needs.
    /// </summary>
    public static string OneNotePage(string pageId, string title, string when, string transcriptMarkdown)
    {
        var paragraphs = new List<XElement> { Paragraph(Html(when, gray: true)) };
        foreach (var raw in transcriptMarkdown.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("# ", StringComparison.Ordinal) || line.StartsWith("engine:", StringComparison.Ordinal)) continue;
            paragraphs.Add(Paragraph(Html(line, gray: false)));
        }
        var page = new XElement(One + "Page",
            new XAttribute(XNamespace.Xmlns + "one", One),
            new XAttribute("ID", pageId),
            new XElement(One + "Title", Paragraph(WebUtility.HtmlEncode(title))),
            new XElement(One + "Outline", new XElement(One + "OEChildren", paragraphs)));
        return page.ToString(SaveOptions.DisableFormatting);
    }

    private static XElement Paragraph(string html) =>
        new(One + "OE", new XElement(One + "T", new XCData(html)));

    /// <summary>A line of the transcript as OneNote's HTML: escaped, with Markdown's **bold** kept bold.</summary>
    private static string Html(string line, bool gray)
    {
        var escaped = WebUtility.HtmlEncode(line);
        var html = Bold().Replace(escaped, match => $"<span style='font-weight:bold'>{match.Groups[1].Value}</span>");
        return gray ? $"<span style='color:#767676'>{html}</span>" : html;
    }

    [GeneratedRegex("[<>:\"/\\\\|?*\\x00-\\x1F]", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidFileNameCharacters();

    [GeneratedRegex("\\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    [GeneratedRegex("\\*\\*(.+?)\\*\\*", RegexOptions.CultureInvariant)]
    private static partial Regex Bold();
}
