using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Kritzel.App.Guest;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>
/// Finds a call in a real browser, given with KRITZEL_BROWSER as the path of its
/// program. The page is a copy of what Teams showed on 25 December 2026, reduced
/// to what is looked for. The browser gets a profile of its own and stays out of sight.
/// </summary>
public sealed class OpenCallFinderTests
{
    private const string Meeting = "https://teams.live.com/meet/1234567890123?p=made-up";

    // A chat with the link to another meeting beside the call, and the link asked for only behind two buttons.
    private const string Call = """
        <!doctype html><title>Call</title><body><button id="hangup-button">Verlassen</button>
        <button id="callingButtons-showMoreBtn" aria-haspopup="menu" aria-expanded="false" onclick="menu()">Weitere</button>
        <div id="chat"><a href="https://teams.live.com/meet/9999999999999?p=another">another meeting</a></div><div id="menu"></div><div id="side"></div>
        <script>
        const at = id => document.getElementById(id);
        function menu() { at('menu').innerHTML = '<div role="menu"><div role="menuitem" tabindex="0" id="meeting-info-button" onclick="info()">Infos</div></div>'; }
        function info() {
          at('menu').innerHTML = '';
          at('side').innerHTML = at('side').innerHTML ? '' : `<button id="rail-header-close-button" onclick="at('side').innerHTML = ''; document.title = 'closed again'">x</button>
            <a href="https://teams.live.com/meetingOptions/meetings/1/view">options</a><a href="https://teams.live.com/meet/1234567890123?p=made-up">join</a>`;
        }
        OPEN
        </script>
        """;

    [Theory]
    [InlineData("", "closed again")]
    // Open already: closing it is what tells its link from the one in the chat.
    [InlineData("info()", "Call")]
    public async Task A_Teams_call_in_a_browser_tells_its_link(string first, string title) =>
        await InBrowser(Call.Replace("OPEN", first, StringComparison.Ordinal), async (finder, browser) =>
        {
            Assert.Equal(Meeting, await Search(finder));
            for (var wait = 0; wait < 20 && !browser.MainWindowTitle.StartsWith(title, StringComparison.Ordinal); wait++)
            {
                await Task.Delay(150);
                browser.Refresh();
            }
            Assert.StartsWith(title, browser.MainWindowTitle, StringComparison.Ordinal);
        });

    [Fact]
    public async Task A_page_without_a_call_gives_nothing_and_is_not_touched() =>
        await InBrowser("""<!doctype html><title>Mail</title><a href="https://teams.live.com/meet/9999999999999?p=another">invitation</a>""",
            async (finder, _) => Assert.Null(await Search(finder, 4)));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Meet_call_is_known_by_its_address_even_out_of_sight(bool inSight) =>
        await InBrowser("https://meet.google.com/abc-defg-hij", async (finder, _) => Assert.Equal("https://meet.google.com/abc-defg-hij", await Search(finder)), inSight);

    private static async Task<string?> Search(OpenCallFinder finder, int times = 8)
    {
        for (var search = 0; search < times; search++)
        {
            if (await finder.FindAsync() is { } found) return found;
            await Task.Delay(1000);
        }
        return null;
    }

    private static async Task InBrowser(string page, Func<OpenCallFinder, Process, Task> test, bool inSight = true)
    {
        if (Environment.GetEnvironmentVariable("KRITZEL_BROWSER") is not { Length: > 0 } program) return;
        var folder = Directory.CreateTempSubdirectory("kritzel-browser-").FullName;
        var before = GetForegroundWindow();
        Process? browser = null;
        try
        {
            var address = page;
            if (!page.StartsWith("https://", StringComparison.Ordinal))
            {
                address = Path.Combine(folder, "page.html");
                await File.WriteAllTextAsync(address, page);
            }
            // No name resolves, so nothing leaves this computer.
            browser = Process.Start(new ProcessStartInfo(program,
                [$"--user-data-dir={Path.Combine(folder, "profile")}", "--no-first-run", "--no-default-browser-check", "--disable-sync", "--host-resolver-rules=MAP * ~NOTFOUND",
                 "--window-position=-12000,-12000", .. inSight ? new[] { "--disable-features=CalculateNativeWinOcclusion" } : [], "--window-size=1000,700", "--new-window", address]) { UseShellExecute = false })!;
            for (var wait = 0; wait < 60 && browser.MainWindowHandle == 0; wait++)
            {
                await Task.Delay(250);
                browser.Refresh();
            }
            Assert.NotEqual(0, browser.MainWindowHandle);
            var own = browser.MainWindowHandle;
            var ahead = GetForegroundWindow() == own;
            await test(new OpenCallFinder { Only = browser.Id }, browser);
            Assert.True(ahead || GetForegroundWindow() != own, "The search brought the window to the front.");
        }
        finally
        {
            browser?.Kill(entireProcessTree: true);
            browser?.WaitForExit(5000);
            if (before != 0) SetForegroundWindow(before);
            try { Directory.Delete(folder, true); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
}
