using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using Kritzel.Core.Captions;
using Kritzel.Core.Configuration;
using Kritzel.Core.Recording;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

/// <summary>
/// Starts and stops caption reading with Teams recordings. It follows the
/// recording state the coordinator publishes and nothing else, so the only
/// hook it needs in the runtime is that subscription.
/// </summary>
public sealed class TeamsCaptionWatch(Func<AppSettings> settings) : IDisposable
{
    private readonly object gate = new();
    private TeamsCaptionReader? reader;
    private bool hinted;

    /// <summary>
    /// The one-time notice for the dock when a Teams recording runs without
    /// captions: kritzel never switches them on itself, because that would mean
    /// sending input to Teams, so it can only suggest it.
    /// </summary>
    public static string HintText => T(
        "Turn on live captions in Teams to get names in the transcript",
        "Live-Untertitel in Teams einschalten, dann stehen die Namen im Transkript");

    /// <summary>Raised at most once per run of kritzel, with <see cref="HintText"/>.</summary>
    public event EventHandler<string>? HintRequested;

    public static bool IsTeams(string? processFamily)
    {
        if (string.IsNullOrWhiteSpace(processFamily)) return false;
        var family = Path.GetFileNameWithoutExtension(processFamily.Trim());
        return family.Equals("ms-teams", StringComparison.OrdinalIgnoreCase) || family.Equals("teams", StringComparison.OrdinalIgnoreCase);
    }

    public void Observe(RecordingState state)
    {
        lock (gate)
        {
            var wanted = state.IsRecording && state.SessionDirectory is not null && state.StartedAt is not null
                         && IsTeams(state.ProcessFamily) && TeamsCaptionNaming.Enabled(settings());
            if (reader is not null && (!wanted || reader.SessionDirectory != state.SessionDirectory))
            {
                reader.Stop();
                reader = null;
            }
            if (!wanted) return;
            if (reader is null)
            {
                reader = new TeamsCaptionReader(state.SessionDirectory!, state.StartedAt!.Value, new TeamsCaptionSource());
                reader.CaptionsMissing += (_, _) =>
                {
                    lock (gate)
                    {
                        if (hinted) return;
                        hinted = true;
                    }
                    HintRequested?.Invoke(this, HintText);
                };
                reader.Start();
            }
            reader.Paused = state.IsPaused;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            reader?.Stop();
            reader = null;
        }
    }
}

/// <summary>
/// Reads one Teams recording's captions into captions.jsonl on a thread of
/// its own: UI Automation calls into another process can take a while, and
/// neither the window nor the recording may wait on them. Twice a second
/// while the caption pane is there, every two seconds while it is not.
/// </summary>
public sealed class TeamsCaptionReader(string sessionDirectory, DateTimeOffset startedAt, ICaptionSource source)
{
    private readonly ManualResetEventSlim stopping = new();
    private CaptionRecorder? recorder;

    public string SessionDirectory { get; } = sessionDirectory;
    public volatile bool Paused;

    /// <summary>Raised once when captions stayed away; captions-diagnostic.json has been written by then.</summary>
    public event EventHandler? CaptionsMissing;

    public void Start()
    {
        recorder = new CaptionRecorder(source, Write);
        recorder.CaptionsMissing += (_, shape) =>
        {
            WriteDiagnostic(shape);
            // An open pane with nobody talking yet is captions switched on,
            // and the hint would only tell the person what they already did.
            if (!recorder.SawPane) CaptionsMissing?.Invoke(this, EventArgs.Empty);
        };
        var thread = new Thread(Run) { IsBackground = true, Name = "kritzel Teams captions", Priority = ThreadPriority.BelowNormal };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    /// <summary>Asks the thread to end without waiting: a read stuck in a hung Teams must not hold up the end of the recording.</summary>
    public void Stop() => stopping.Set();

    private void Run()
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!stopping.Wait(delay))
        {
            try
            {
                var paneThere = recorder!.Poll((long)(DateTimeOffset.Now - startedAt).TotalMilliseconds, Paused);
                delay = paneThere ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(2);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Whatever went wrong in one look, the recording goes on and so does the next look.
                delay = TimeSpan.FromSeconds(5);
            }
        }
    }

    private void Write(CaptionEvent caption)
    {
        if (stopping.IsSet) return;
        try
        {
            CaptionLog.Append(SessionDirectory, caption);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The folder may be on its way to its final name; a lost sighting costs one line of evidence.
        }
    }

    private void WriteDiagnostic(string shape)
    {
        if (stopping.IsSet) return;
        try
        {
            var path = Path.Combine(SessionDirectory, CaptionLog.DiagnosticFileName);
            File.WriteAllText(path, shape);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Teams' caption pane as UI Automation shows it. New Teams draws its window
/// in WebView2, whose content Chromium exposes to UI Automation with HTML
/// class names as ClassName and DOM ids as AutomationId; this was seen on a
/// real Teams window. Where exactly the caption pane sits in that tree was
/// not, as no call was running, so the pane is recognised loosely, by any of
/// the names, ids and classes Teams is known to use for it, and every line
/// is read as an author followed by the words.
/// </summary>
public sealed partial class TeamsCaptionSource : ICaptionSource
{
    private static readonly string[] PaneNames =
        ["Live captions", "Live Captions", "Captions", "Liveuntertitel", "Live-Untertitel", "Untertitel"];

    private static readonly ControlType[] PaneTypes =
        [ControlType.Group, ControlType.List, ControlType.Pane, ControlType.Custom, ControlType.Document, ControlType.DataGrid];

    private AutomationElement? pane;
    private DateTime nextSearch = DateTime.MinValue;
    private int searches;

    public IReadOnlyList<CaptionSnapshotLine>? Read()
    {
        if (pane is not null)
        {
            try
            {
                return ReadPane(pane);
            }
            catch (Exception exception) when (exception is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                // The pane closed, or Teams restarted: look for it afresh.
                pane = null;
            }
        }
        if (DateTime.UtcNow < nextSearch) return null;
        // A search fetches the whole Teams window, about a third of a second on
        // a calendar view, so it is spaced out, and more so once it has failed
        // for a while: captions are then probably just off.
        nextSearch = DateTime.UtcNow + (searches++ < 12 ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(30));
        pane = FindPane();
        return pane is null ? null : ReadPane(pane);
    }

    private static IEnumerable<AutomationElement> TeamsWindows()
    {
        var ids = Process.GetProcessesByName("ms-teams").Concat(Process.GetProcessesByName("Teams"))
            .Select(process => { using (process) return process.Id; }).ToArray();
        if (ids.Length == 0) yield break;
        Condition condition = ids.Length == 1
            ? new PropertyCondition(AutomationElement.ProcessIdProperty, ids[0])
            : new OrCondition(ids.Select(id => (Condition)new PropertyCondition(AutomationElement.ProcessIdProperty, id)).ToArray());
        foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, condition)) yield return window;
    }

    private static CacheRequest Properties(TreeScope scope, AutomationElementMode mode)
    {
        var request = new CacheRequest { TreeScope = scope, AutomationElementMode = mode, TreeFilter = Automation.RawViewCondition };
        request.Add(AutomationElement.NameProperty);
        request.Add(AutomationElement.AutomationIdProperty);
        request.Add(AutomationElement.ClassNameProperty);
        request.Add(AutomationElement.ControlTypeProperty);
        request.Add(AutomationElement.RuntimeIdProperty);
        return request;
    }

    private static AutomationElement? FindPane()
    {
        foreach (var window in TeamsWindows())
        {
            AutomationElementCollection all;
            using (Properties(TreeScope.Element, AutomationElementMode.Full).Activate())
                all = window.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            AutomationElement? fallback = null;
            foreach (AutomationElement element in all)
            {
                if (!LooksLikePane(element.Cached.Name, element.Cached.AutomationId, element.Cached.ClassName, element.Cached.ControlType)) continue;
                // An empty pane is taken only on strong evidence: one found by
                // the loose word "caption" alone could be anything, and holding
                // on to it would also keep back the hint to switch captions on.
                if (IsSurelyPane(element.Cached.Name, element.Cached.AutomationId, element.Cached.ClassName)) fallback ??= element;
                try
                {
                    if (ReadPane(element).Count > 0) return element;
                }
                catch (ElementNotAvailableException) { }
            }
            if (fallback is not null) return fallback;
        }
        return null;
    }

    internal static bool LooksLikePane(string? name, string? automationId, string? className, ControlType? type)
    {
        if (type is null || !PaneTypes.Contains(type)) return false;
        return IsSurelyPane(name, automationId, className)
               || Mentions(automationId, "caption") || Mentions(className, "captions");
    }

    private static bool IsSurelyPane(string? name, string? automationId, string? className) =>
        PaneNames.Any(label => string.Equals(name?.Trim(), label, StringComparison.OrdinalIgnoreCase))
        || Mentions(automationId, "closed-caption", "closedcaption") || Mentions(className, "closed-caption", "closedcaption");

    private static bool Mentions(string? value, params string[] words) =>
        value is not null && words.Any(word => value.Contains(word, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The lines inside the pane, read in one cross-process call: the pane's
    /// whole subtree with the few properties needed, rather than one call per
    /// property per element, which is what keeps polling cheap.
    /// </summary>
    private static IReadOnlyList<CaptionSnapshotLine> ReadPane(AutomationElement element)
    {
        AutomationElement tree;
        using (Properties(TreeScope.Subtree, AutomationElementMode.None).Activate())
            tree = element.GetUpdatedCache(CacheRequest.Current);
        var items = new List<AutomationElement>();
        CollectItems(tree, items);
        if (items.Count == 0) items.AddRange(Children(tree).Where(child => Texts(child).Count >= 2));
        var lines = new List<CaptionSnapshotLine>();
        foreach (var item in items)
        {
            var texts = Texts(item);
            if (texts.Count < 2) continue;
            // An element marked as the author or as the caption text is taken
            // at its word; without such marks the first words are the author.
            var authorIndex = Math.Max(0, texts.FindIndex(text => Mentions(text.Id, "author") || Mentions(text.Class, "author")));
            var marked = texts.Where((text, index) => index != authorIndex && (Mentions(text.Id, "caption-text") || Mentions(text.Class, "caption-text"))).ToArray();
            var words = (marked.Length > 0 ? marked : texts.Where((_, index) => index != authorIndex)).Select(text => text.Name);
            lines.Add(new CaptionSnapshotLine(LineId(item), texts[authorIndex].Name.Trim().TrimEnd(':').Trim(), string.Join(" ", words).Trim()));
        }
        return lines;
    }

    private static void CollectItems(AutomationElement node, List<AutomationElement> items)
    {
        foreach (var child in Children(node))
        {
            var className = child.Cached.ClassName;
            if (Mentions(className, "ChatMessageCompact", "caption-item") || child.Cached.ControlType == ControlType.ListItem)
            {
                items.Add(child);
                continue;
            }
            CollectItems(child, items);
        }
    }

    private static IEnumerable<AutomationElement> Children(AutomationElement node) =>
        node.CachedChildren?.Cast<AutomationElement>() ?? [];

    private readonly record struct TextLeaf(string Name, string Id, string Class);

    /// <summary>The visible words in an item, in reading order, each with the id and class that can mark it as the author.</summary>
    private static List<TextLeaf> Texts(AutomationElement node)
    {
        var texts = new List<TextLeaf>();
        void Walk(AutomationElement current)
        {
            var children = Children(current).ToArray();
            if (children.Length == 0 || current.Cached.ControlType == ControlType.Text)
            {
                if (current.Cached.Name is { Length: > 0 } name && !string.IsNullOrWhiteSpace(name))
                    texts.Add(new TextLeaf(name, current.Cached.AutomationId ?? "", current.Cached.ClassName ?? ""));
                if (current.Cached.ControlType == ControlType.Text) return;
            }
            foreach (var child in children) Walk(child);
        }
        Walk(node);
        return texts;
    }

    /// <summary>The element's runtime id, which UI Automation keeps for as long as the element lives.</summary>
    private static string LineId(AutomationElement item) =>
        item.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty) is int[] id ? string.Join('.', id) : "";

    /// <summary>
    /// The shape of every Teams window: control types, ids, classes and depth,
    /// and for each element only whether it has a name and whether that name is
    /// one the caption pane is known by. The names themselves would be chat
    /// messages, people and meeting titles, and none of that goes into a file.
    /// </summary>
    public string Describe()
    {
        var windows = new List<object>();
        foreach (var window in TeamsWindows())
        {
            AutomationElement tree;
            using (Properties(TreeScope.Subtree, AutomationElementMode.None).Activate())
                tree = window.GetUpdatedCache(CacheRequest.Current);
            var nodes = new List<object>();
            void Walk(AutomationElement node, int depth)
            {
                if (nodes.Count >= 6000 || depth > 80) return;
                var name = node.Cached.Name ?? "";
                nodes.Add(new
                {
                    depth,
                    type = node.Cached.ControlType?.ProgrammaticName.Replace("ControlType.", "", StringComparison.Ordinal),
                    id = SanitizeId(node.Cached.AutomationId),
                    @class = SanitizeClass(node.Cached.ClassName),
                    named = name.Length > 0,
                    caption_name = PaneNames.Any(label => string.Equals(name.Trim(), label, StringComparison.OrdinalIgnoreCase)),
                    pane = LooksLikePane(name, node.Cached.AutomationId, node.Cached.ClassName, node.Cached.ControlType),
                });
                foreach (var child in Children(node)) Walk(child, depth + 1);
            }
            Walk(tree, 0);
            windows.Add(new { @class = SanitizeClass(tree.Cached.ClassName), nodes });
        }
        return JsonSerializer.Serialize(new
        {
            written = DateTimeOffset.Now,
            teams_windows = windows.Count,
            pane_found = pane is not null,
            windows,
        }, new JsonSerializerOptions { WriteIndented = false });
    }

    /// <summary>
    /// Ids that are Teams' own words stay; anything carrying an address, a
    /// user id or a long number is cut, since those identify people or chats.
    /// </summary>
    internal static string SanitizeId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        // Ids with spaces are made from labels on screen, which can be a person's or a meeting's name.
        if (id.Contains('@') || id.Contains(':') || id.Any(char.IsWhiteSpace)) return "#";
        return LongNumber().Replace(id, "#");
    }

    /// <summary>Teams' named classes stay; the generated atomic classes say nothing and only make the file large.</summary>
    internal static string SanitizeClass(string? className)
    {
        if (string.IsNullOrEmpty(className)) return "";
        var kept = className.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => !Atomic().IsMatch(part))
            .Take(6)
            .Select(part => LongNumber().Replace(part, "#"));
        return string.Join(' ', kept);
    }

    [GeneratedRegex(@"[0-9a-fA-F]{4,}(?:-[0-9a-fA-F]{2,})+|[0-9a-fA-F]{8,}|\d{3,}")]
    private static partial Regex LongNumber();

    [GeneratedRegex(@"^(f[0-9a-z]{4,8}|___[0-9a-z]+|r[0-9a-z]{6})$")]
    private static partial Regex Atomic();
}
