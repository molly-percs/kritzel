using Kritzel.Core.Recording;

namespace Kritzel.Core.Tests;

public sealed class CallAudioTargetTests
{
    private static RenderSession Playing(int id, string name, bool active = true, float peak = 0.2f, params string[] ancestors) =>
        new(id, name, ancestors, active, peak);

    [Fact]
    public void A_teams_media_process_started_outside_teams_is_where_the_call_is_heard()
    {
        var sessions = new[]
        {
            Playing(10, "ms-teams.exe", peak: 0.01f, ancestors: "explorer.exe"),
            Playing(20, "ms-teams_modulehost.exe", peak: 0.3f, ancestors: ["svchost.exe", "services.exe"]),
            Playing(30, "Spotify.exe", peak: 0.6f, ancestors: "explorer.exe"),
        };

        Assert.Equal(20, CallAudioTarget.OutsideTheTree(sessions, "ms-teams.exe")?.ProcessId);
    }

    [Fact]
    public void Sound_from_inside_the_apps_own_tree_leaves_the_capture_on_the_tree()
    {
        var sessions = new[]
        {
            Playing(11, "msedgewebview2.exe", ancestors: ["msedgewebview2.exe", "ms-teams.exe", "explorer.exe"]),
            Playing(12, "ms-teams.exe", ancestors: ["ms-teams.exe", "explorer.exe"]),
            Playing(40, "chrome.exe", ancestors: "chrome.exe"),
        };

        Assert.Null(CallAudioTarget.OutsideTheTree(sessions, "ms-teams.exe"));
        Assert.Null(CallAudioTarget.OutsideTheTree(sessions, "chrome.exe"));
    }

    [Fact]
    public void Other_apps_and_sessions_that_have_gone_quiet_are_never_taken()
    {
        var sessions = new[]
        {
            Playing(20, "ms-teams_modulehost.exe", active: false, ancestors: "svchost.exe"),
            Playing(30, "Spotify.exe", ancestors: "explorer.exe"),
            Playing(31, "Zoom.exe", ancestors: "explorer.exe"),
        };

        Assert.Null(CallAudioTarget.OutsideTheTree(sessions, "ms-teams.exe"));
        Assert.Null(CallAudioTarget.OutsideTheTree([], "ms-teams.exe"));
    }

    [Fact]
    public void The_loudest_of_several_outside_processes_wins()
    {
        var sessions = new[]
        {
            Playing(20, "ms-teams_modulehost.exe", peak: 0.05f, ancestors: "svchost.exe"),
            Playing(21, "ms-teams_audio.exe", peak: 0.4f, ancestors: "svchost.exe"),
        };

        Assert.Equal(21, CallAudioTarget.OutsideTheTree(sessions, "MS-TEAMS.EXE")?.ProcessId);
    }
}
