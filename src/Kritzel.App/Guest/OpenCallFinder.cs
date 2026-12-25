using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Kritzel.Core.Recording;

namespace Kritzel.App.Guest;

/// <summary>
/// Finds the link of the call that is open on this computer, in the Teams app or
/// in a browser, through what the windows show to screen readers.
/// </summary>
/// <remarks>
/// <para>
/// Teams, app and web page alike, keeps the link in its meeting information. If
/// that is closed, it is opened for a moment and closed again. Its buttons are
/// known by their ids, seen on 25 December 2026, so the language does not matter.
/// Nothing else is pressed, no window comes to the front, and the clipboard is
/// left alone. This works while the window is minimised.
/// </para>
/// <para>
/// In a browser a Zoom or Meet call is known by the address of its page. Only the
/// tab in front can be read. Browsers put a page away while its window is
/// minimised or covered; then the address bar is all there is, and a Teams call
/// is found once its page is in sight.
/// </para>
/// </remarks>
internal sealed class OpenCallFinder
{
    private const string HangUp = "hangup-button";
    private const string More = "callingButtons-showMoreBtn";
    private const string JoinInfo = "JoinInfoMenuControl-id";
    private const string MeetingInfo = "meeting-info-button";
    private const string CloseInfo = "rail-header-close-button";
    /// <summary>Somebody who cannot be helped by the menu should not see it open again and again.</summary>
    private const int MostPresses = 2;

    private static readonly string[] Teams = ["ms-teams", "Teams"];
    private static readonly string[] Browsers = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc"];
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    /// <summary>For the tests: the one process whose windows are looked at.</summary>
    internal int? Only;

    private int presses;
    private Task<string?>? running;

    /// <summary>One search, away from the window's thread. Null when no open call shows its link, or when a window does not answer in time.</summary>
    public async Task<string?> FindAsync()
    {
        // A window that hangs keeps its search; a second one would hang on it as well.
        if (running is { IsCompleted: false }) return null;
        var search = running = Task.Run(Find);
        return await Task.WhenAny(search, Task.Delay(Patience)) == search ? await search : null;
    }

    private string? Find()
    {
        string? address = null;
        foreach (var (window, isTeams) in Windows())
        {
            try
            {
                if (ById(window, HangUp) is not null && ById(window, More) is not null)
                {
                    if (TeamsLink(window) is { } link) return link;
                }
                else if (!isTeams)
                {
                    address ??= PageAddress(window);
                }
            }
            catch (Exception exception) when (IsGone(exception)) { }
        }
        // A call that is surely running comes before a page that only looks like one.
        return address;
    }

    private static bool IsGone(Exception exception) =>
        exception is ElementNotAvailableException or ElementNotEnabledException or COMException or InvalidOperationException or TimeoutException;

    private IEnumerable<(AutomationElement Window, bool IsTeams)> Windows()
    {
        foreach (var (names, isTeams) in new[] { (Teams, true), (Browsers, false) })
        {
            var ids = names.SelectMany(Process.GetProcessesByName).Select(process => { using (process) return process.Id; }).ToHashSet();
            if (Only is { } only) ids.IntersectWith([only]);
            if (ids.Count == 0) continue;
            foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition))
            {
                bool belongs;
                try { belongs = ids.Contains(window.Current.ProcessId); }
                catch (Exception exception) when (IsGone(exception)) { continue; }
                if (belongs) yield return (window, isTeams);
            }
        }
    }

    private static AutomationElement? ById(AutomationElement window, string id) =>
        window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));

    /// <summary>The address of the page in front, if it is a meeting's.</summary>
    private static string? PageAddress(AutomationElement window)
    {
        foreach (AutomationElement page in window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)))
            if (GuestLink.Find(ValueOf(page)) is { } link) return link.Address.AbsoluteUri;
        // The browser's own field, and none on the page: somebody may be writing a link there.
        foreach (AutomationElement field in window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)))
            if (IsAddressBar(field.Current.AutomationId) && GuestLink.Find(ValueOf(field)) is { } link) return link.Address.AbsoluteUri;
        return null;
    }

    /// <summary>Chrome and its relatives number their own controls; Firefox names them.</summary>
    private static bool IsAddressBar(string id) => id.StartsWith("view_", StringComparison.Ordinal) || id == "urlbar-input";

    /// <summary>
    /// The link in the meeting information. A chat beside the call may hold links
    /// to other meetings, so only one that comes with the information counts, or,
    /// if that was open already, the one that goes when it is closed.
    /// </summary>
    private string? TeamsLink(AutomationElement window)
    {
        if (presses >= MostPresses) return null;
        presses++;
        var before = Links(window);
        if (!OpenInformation(window)) return null;
        HashSet<string> now = before;
        for (var look = 0; look < 12; look++)
        {
            Thread.Sleep(400);
            now = Links(window);
            if (now.Except(before).FirstOrDefault() is not { } link) continue;
            if (ById(window, CloseInfo) is { } close) Press(close);
            return link;
        }
        return before.Except(now).FirstOrDefault();
    }

    /// <summary>In the app the information is a menu further down, on the web page it stands in the first one.</summary>
    private static bool OpenInformation(AutomationElement window)
    {
        if (ById(window, More) is not { } more || !Press(more)) return false;
        var inside = false;
        for (var look = 0; look < 15; look++)
        {
            Thread.Sleep(200);
            if (ById(window, MeetingInfo) is { } information) return Press(information);
            if (!inside && ById(window, JoinInfo) is { } submenu) inside = Press(submenu);
        }
        if (more.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var menu)) ((ExpandCollapsePattern)menu).Collapse();
        return false;
    }

    private static bool Press(AutomationElement element)
    {
        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var press)) ((InvokePattern)press).Invoke();
        else if (element.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle)) ((TogglePattern)toggle).Toggle();
        else if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expand)) ((ExpandCollapsePattern)expand).Expand();
        else return false;
        return true;
    }

    private static HashSet<string> Links(AutomationElement window)
    {
        var links = new HashSet<string>(StringComparer.Ordinal);
        foreach (AutomationElement element in window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink)))
        {
            try
            {
                if (GuestLink.Find(ValueOf(element)) is { Platform: MeetingPlatform.Teams } link) links.Add(link.Address.AbsoluteUri);
            }
            catch (Exception exception) when (IsGone(exception)) { }
        }
        return links;
    }

    private static string? ValueOf(AutomationElement element) =>
        element.TryGetCurrentPattern(ValuePattern.Pattern, out var value) ? ((ValuePattern)value).Current.Value : null;
}
