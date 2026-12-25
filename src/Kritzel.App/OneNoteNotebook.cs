using System.Diagnostics;
using System.IO;
using System.Text;
using System.Xml.Linq;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

/// <summary>
/// The OneNote desktop app on this computer, asked through the automation
/// interface it has always offered: no administrator rights, no sign-in of
/// kritzel's own, and the notebooks are whatever the person has open in it —
/// their own and the team's. Pages written here sync the way OneNote syncs.
/// </summary>
/// <remarks>
/// The calls are made by Windows PowerShell, which every Windows has. With
/// Office installed as Click-to-Run, OneNote's type library is not registered
/// where .NET looks for it: every call from this process failed with "library
/// not registered", from C#'s dynamic and from IDispatch alike, while the same
/// calls from Windows PowerShell answered. Mending the registration needs the
/// registry and is no thing for a meeting recorder to do on somebody's laptop.
/// </remarks>
internal static class OneNoteNotebook
{
    private static readonly XNamespace One = "http://schemas.microsoft.com/office/onenote/2013/onenote";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);
    public const string Separator = " › ";

    public static bool Installed => Type.GetTypeFromProgID("OneNote.Application") is not null;

    public static string Missing => T("kritzel needs the OneNote app on this computer", "kritzel braucht die OneNote-App auf diesem Rechner");

    /// <summary>Every section in every open notebook, by its names, outside the recycle bins.</summary>
    public static async Task<IReadOnlyList<string>> SectionsAsync() =>
        Sections(await HierarchyAsync().ConfigureAwait(false)).Select(item => item.Path).ToArray();

    /// <summary>Adds a page for one meeting to the section of that name.</summary>
    /// <exception cref="InvalidOperationException">OneNote is not there, or has no section of that name.</exception>
    public static async Task CreatePageAsync(string sectionPath, string title, string when, string transcriptMarkdown)
    {
        var section = Sections(await HierarchyAsync().ConfigureAwait(false)).FirstOrDefault(item => item.Path == sectionPath).Id
            ?? throw new InvalidOperationException(T(
                $"OneNote has no section \"{sectionPath}\" open.",
                $"In OneNote ist kein Abschnitt „{sectionPath}“ geöffnet."));
        var page = Path.Combine(Path.GetTempPath(), $"kritzel-onenote-{Guid.NewGuid():N}.xml");
        try
        {
            await File.WriteAllTextAsync(page, MeetingExport.OneNotePage(PageIdPlaceholder, title, when, transcriptMarkdown), new UTF8Encoding(false)).ConfigureAwait(false);
            await RunAsync("""
                $on = New-Object -ComObject OneNote.Application
                $id = ''
                $on.CreateNewPage($env:KRITZEL_ONENOTE_SECTION, [ref]$id, 0)
                $xml = [IO.File]::ReadAllText($env:KRITZEL_ONENOTE_PAGE, [Text.Encoding]::UTF8).Replace('__KRITZEL_PAGE_ID__', $id)
                $on.UpdatePageContent($xml)
                """, new() { ["KRITZEL_ONENOTE_SECTION"] = section, ["KRITZEL_ONENOTE_PAGE"] = page }).ConfigureAwait(false);
        }
        finally
        {
            try { File.Delete(page); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Stands for the page's id until OneNote has made the page and said what it is.</summary>
    private const string PageIdPlaceholder = "__KRITZEL_PAGE_ID__";

    private static Task<string> HierarchyAsync() => RunAsync("""
        $on = New-Object -ComObject OneNote.Application
        $xml = ''
        $on.GetHierarchy('', 3, [ref]$xml, 2)
        [Console]::Out.Write($xml)
        """, []);

    private static IEnumerable<(string Path, string? Id)> Sections(string xml)
    {
        var document = XDocument.Parse(xml);
        foreach (var section in document.Descendants(One + "Section"))
        {
            if ((string?)section.Attribute("isInRecycleBin") == "true") continue;
            var names = section.AncestorsAndSelf()
                .Where(node => node.Name == One + "Notebook" || node.Name == One + "SectionGroup" || node.Name == One + "Section")
                .ToArray();
            if (names.Any(node => (string?)node.Attribute("isRecycleBin") == "true")) continue;
            yield return (string.Join(Separator, names.Reverse().Select(node => (string?)node.Attribute("nickname") ?? (string?)node.Attribute("name") ?? "")),
                (string?)section.Attribute("ID"));
        }
    }

    /// <summary>
    /// Runs a few lines of Windows PowerShell and returns what they wrote. Values
    /// go in through the environment rather than the command line, so a section
    /// or file name never has to survive PowerShell's quoting.
    /// </summary>
    /// <summary>
    /// The start for one of those scripts. An export to OneNote runs after the
    /// meeting without anyone asking for it at that moment, so PowerShell is
    /// started hidden, and OneNote itself is only asked through its automation
    /// interface, which never brings its window forward.
    /// </summary>
    internal static ProcessStartInfo StartInfo(string script, IReadOnlyDictionary<string, string> values)
    {
        var prologue = "$ErrorActionPreference = 'Stop'\n[Console]::OutputEncoding = [Text.Encoding]::UTF8\n";
        var start = BackgroundProcess.StartInfo(BackgroundProcess.PowerShell,
            [.. BackgroundProcess.PowerShellSwitches, "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(prologue + script))]);
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        foreach (var (name, value) in values) start.Environment[name] = value;
        return start;
    }

    private static async Task<string> RunAsync(string script, Dictionary<string, string> values)
    {
        if (!Installed)
            throw new InvalidOperationException(Missing);
        using var process = Process.Start(StartInfo(script, values)) ?? throw new InvalidOperationException("Windows PowerShell did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(Patience);
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw new InvalidOperationException(T("OneNote took too long to answer", "OneNote hat zu lange für die Antwort gebraucht"));
        }
        if (process.ExitCode != 0)
        {
            var message = (await error.ConfigureAwait(false)).Trim();
            throw new InvalidOperationException(message.Length > 0 ? message.Split('\n')[0].Trim() : $"PowerShell exit code {process.ExitCode}");
        }
        return await output.ConfigureAwait(false);
    }
}
