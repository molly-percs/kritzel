using System.Diagnostics;
using System.Text.RegularExpressions;
using Kritzel.App;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>
/// Nothing kritzel starts in the background may show a window or a console.
/// These tests read the starts it builds, and run none of them.
/// </summary>
public sealed class BackgroundProcessTests
{
    [Theory]
    [InlineData("transcribe-cli")]
    [InlineData("claude summary")]
    [InlineData("claude probe")]
    [InlineData("OneNote PowerShell")]
    [InlineData("live decoder")]
    public void A_background_start_shows_no_window_and_no_console(string name)
    {
        var start = name switch
        {
            "transcribe-cli" => LocalTranscriptionEngine.CliStartInfo(@"C:\kritzel\transcribe-cli.exe", ["--model", "model.bin"]),
            "claude summary" => CommandLineTools.StartInfo(@"C:\npm\claude.cmd", ["-p"], Path.GetTempPath()),
            "claude probe" => CliProbe.ProbeStartInfo(@"C:\npm\claude.cmd", ["--version"]),
            "OneNote PowerShell" => OneNoteNotebook.StartInfo("Write-Output 1", new Dictionary<string, string>()),
            _ => LiveSpeechWorker.StartInfo(@"C:\kritzel\transcribe.dll", "model.bin", null, 4),
        };

        Assert.False(start.UseShellExecute, name);
        Assert.True(start.CreateNoWindow, name);
        Assert.Equal(ProcessWindowStyle.Hidden, start.WindowStyle);
    }

    [Fact]
    public void PowerShell_is_started_without_profile_prompts_or_window()
    {
        var arguments = OneNoteNotebook.StartInfo("Write-Output 1", new Dictionary<string, string>()).ArgumentList;

        Assert.Equal(BackgroundProcess.PowerShell, OneNoteNotebook.StartInfo("", new Dictionary<string, string>()).FileName);
        Assert.Contains("-NoProfile", arguments);
        Assert.Contains("-NonInteractive", arguments);
        Assert.Equal("Hidden", arguments[arguments.IndexOf("-WindowStyle") + 1]);
        Assert.Equal("Bypass", arguments[arguments.IndexOf("-ExecutionPolicy") + 1]);
        // -EncodedCommand takes the rest of the line, so the switches must come first.
        Assert.Equal("-EncodedCommand", arguments[^2]);
    }

    [Fact]
    public void Arguments_reach_transcribe_cli_unchanged()
    {
        string[] given = ["-m", "model.bin", "-t", "6", "-f", @"C:\a b\audio.wav"];

        Assert.Equal(given, LocalTranscriptionEngine.CliStartInfo("transcribe-cli.exe", given).ArgumentList);
    }

    /// <summary>
    /// Every other start in the app is one the person asked for — opening a
    /// folder, a link, the sign-in console, their own on_stop hook — and is
    /// listed here by file, so a new background start cannot slip past the
    /// hidden one unnoticed.
    /// </summary>
    [Fact]
    public void Every_other_process_start_is_a_known_one_the_person_asked_for()
    {
        var allowed = new Dictionary<string, int>
        {
            ["Access.cs"] = 1, // CliProbe.SignInAsync: the sign-in console, shown on purpose.
            ["KritzelRuntime.cs"] = 1, // Open: a file, folder or link the person clicked.
            ["SettingsWindow.cs"] = 1, // RevealConfig: Explorer at the config file, on a click.
            ["ProcessingCoordinator.cs"] = 1, // The person's own on_stop hook, console hidden.
            ["BackgroundProcess.cs"] = 1,
        };
        var source = Path.Combine(RepositoryWindowsFolder(), "src");
        var found = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(file => (Name: Path.GetFileName(file), Count: Regex.Matches(File.ReadAllText(file), @"new\s+ProcessStartInfo\s*\(").Count))
            .Where(item => item.Count > 0)
            .ToDictionary(item => item.Name, item => item.Count);

        Assert.Equal(allowed.OrderBy(item => item.Key), found.OrderBy(item => item.Key));
    }

    private static string RepositoryWindowsFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Kritzel.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("Kritzel.slnx was not found above the test output.");
    }
}
