using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;
using Kritzel.Core.Recording;

namespace Kritzel.Core.Tests;

public sealed class GuestNoticeTests
{
    private const string Stays = "I'm taking notes locally with kritzel on my PC. Is that okay for everyone?";
    private const string Service = "I'm taking notes with kritzel using an AI service. Is that okay for everyone?";
    private const string Neither = "I'm taking notes with kritzel. Is that okay for everyone?";

    private static string Sentence(Action<AppSettings> change)
    {
        var settings = AppSettings.CreateDefault(@"C:\Somewhere");
        settings.Summary.Enabled = true;
        settings.Summary.Backend = "none";
        change(settings);
        return GuestNotice.ChatSentence(settings);
    }

    [Fact]
    public void The_text_stays_here_only_when_no_setting_takes_it_anywhere()
    {
        Assert.Equal(Stays, Sentence(_ => { }));
        Assert.Equal(Stays, Sentence(settings => settings.Summary.Backend = "ollama"));
        Assert.Equal(Stays, Sentence(settings => { settings.Summary.Backend = "ollama"; settings.PrivateTalk.Enabled = true; }));
        // Switched off, a cloud service hears nothing.
        Assert.Equal(Stays, Sentence(settings => { settings.Summary.Enabled = false; settings.Summary.Backend = "claude-cli"; }));
        Assert.Equal(Stays, Sentence(settings => { settings.Transcription.Enabled = false; settings.Transcription.Engine = "openai"; }));
    }

    [Fact]
    public void Every_way_to_a_service_is_said()
    {
        foreach (var engine in new[] { "auto", "assemblyai", "openai", "elevenlabs", "own-server", "something new" })
            Assert.Equal(Service, Sentence(settings => settings.Transcription.Engine = engine));
        foreach (var backend in new[] { "auto", "claude-cli", "anthropic-api", "codex-cli", "openai-api" })
        {
            Assert.Equal(Service, Sentence(settings => settings.Summary.Backend = backend));
            Assert.Equal(Service, Sentence(settings => settings.SpeakerNames.Backend = backend));
            Assert.Equal(Service, Sentence(settings => { settings.PrivateTalk.Enabled = true; settings.PrivateTalk.Backend = backend; }));
        }
        Assert.Equal(Service, Sentence(settings => { settings.Summary.Backend = "ollama"; settings.Summary.OllamaBaseUrl = "https://ollama.example.com"; }));
        Assert.Equal(Service, Sentence(settings => { settings.Summary.Backend = "ollama"; settings.Summary.OllamaModel = "gpt-oss:120b-cloud"; }));
        // A service and a copy: the service is the bigger news.
        Assert.Equal(Service, Sentence(settings => { settings.Summary.Backend = "auto"; settings.Export.OneNote = true; }));
    }

    [Fact]
    public void A_copy_is_neither_an_AI_service_nor_staying_here()
    {
        Assert.Equal(Neither, Sentence(settings => settings.Export.Folder = @"D:\Copies"));
        Assert.Equal(Neither, Sentence(settings => settings.Export.SummaryFolder = @"D:\Copies"));
        Assert.Equal(Neither, Sentence(settings => settings.Export.OneNote = true));
        Assert.Equal(Neither, Sentence(settings => settings.OnStop = new CommandHook()));
        Assert.Equal(Neither, Sentence(settings => settings.RecordingsDirectory = @"\\server\share\kritzel"));
    }

    [Theory]
    [InlineData("kritzel-Bot - Jörg O'Neil", "kritzel-Bot - Jörg O'Neil")]
    [InlineData("Notes (for Deniz & Co)", "Notes for Deniz Co")]
    [InlineData("(!)", "kritzel")]
    public void Teams_gets_a_name_it_accepts(string name, string expected) => Assert.Equal(expected, GuestNotice.ForTeams(name));

    [Fact]
    public void The_names_say_whose_and_do_without_a_name_nobody_gave()
    {
        Assert.Equal("kritzel-Bot - Deniz", GuestNotice.GuestName(null, " Deniz "));
        Assert.Equal("kritzel-Bot", GuestNotice.GuestName(" ", null));
        Assert.Equal("Notes", GuestNotice.GuestName(" Notes ", "Deniz"));
        Assert.Equal("Deniz (kritzel is taking notes)", GuestNotice.OwnName("Deniz"));
        Assert.Equal("(kritzel is taking notes)", GuestNotice.OwnName(null));
        using var german = Localized.Use(InterfaceLanguage.German);
        Assert.Equal("kritzel-Bot - Deniz", GuestNotice.GuestName(null, "Deniz"));
        Assert.Equal("kritzel-Bot", GuestNotice.GuestName(null, " "));
        Assert.Equal("Deniz (kritzel schreibt mit)", GuestNotice.OwnName("Deniz"));
        Assert.StartsWith("Ich lasse kritzel lokal auf meinem PC mitschreiben.", Sentence(_ => { }), StringComparison.Ordinal);
    }
}
