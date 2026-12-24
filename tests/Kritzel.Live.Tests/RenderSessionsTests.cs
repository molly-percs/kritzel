using System.Diagnostics;
using Kritzel.App;
using Xunit;

namespace Kritzel.Live.Tests;

public sealed class RenderSessionsTests
{
    private const int Kritzel = 100;
    private static readonly DateTime Noon = new(2026, 9, 20, 12, 0, 0);

    /// <summary>Kritzel with the guest's browser, and the new Teams with one of its own.</summary>
    private static readonly Dictionary<int, (string Name, int Parent)> Processes = new()
    {
        [4] = ("explorer.exe", 1),
        [Kritzel] = ("kritzel.exe", 4),
        [110] = ("msedgewebview2.exe", Kritzel),
        [111] = ("msedgewebview2.exe", 110),
        [120] = ("ollama.exe", Kritzel),
        [200] = ("ms-teams.exe", 4),
        [210] = ("msedgewebview2.exe", 200),
        [211] = ("msedgewebview2.exe", 210),
        [300] = ("msedge.exe", 4),
        // Its parent is gone, and two that name each other.
        [400] = ("msedgewebview2.exe", 999),
        [500] = ("msedgewebview2.exe", 501),
        [501] = ("msedgewebview2.exe", 500),
    };

    [Theory]
    [InlineData(110, true)]
    [InlineData(111, true)]
    [InlineData(Kritzel, false)]
    [InlineData(120, false)]
    [InlineData(200, false)]
    [InlineData(210, false)]
    [InlineData(211, false)]
    [InlineData(300, false)]
    [InlineData(400, false)]
    [InlineData(500, false)]
    [InlineData(12345, false)]
    public void Only_a_webview_that_descends_from_kritzel_is_the_guest(int id, bool own) =>
        Assert.Equal(own, RenderSessions.IsOwnWebView(id, Processes, Kritzel, process => Noon.AddMinutes(process == Kritzel ? 0 : 5)));

    [Fact]
    public void A_webview_older_than_kritzel_belongs_to_an_app_that_had_the_same_number()
    {
        Assert.False(RenderSessions.IsOwnWebView(111, Processes, Kritzel, process => Noon.AddMinutes(process == Kritzel ? 0 : -5)));
        // Not knowing the time leaves the word to the process list.
        Assert.True(RenderSessions.IsOwnWebView(111, Processes, Kritzel, _ => null));
    }

    [Fact]
    public void The_process_list_of_this_computer_knows_who_started_this_test()
    {
        var processes = RenderSessions.ProcessTable();
        Assert.True(processes.TryGetValue(Environment.ProcessId, out var self));
        Assert.StartsWith(Process.GetCurrentProcess().ProcessName, self.Name, StringComparison.OrdinalIgnoreCase);
    }
}
