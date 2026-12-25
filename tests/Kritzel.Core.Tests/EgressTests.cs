using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class EgressTests
{
    private static AppSettings Settings(bool summary = true, string backend = "auto", string names = "summary", bool namesOn = true)
    {
        var settings = AppSettings.CreateDefault("C:\\Docs");
        settings.Summary.Enabled = summary;
        settings.Summary.Backend = backend;
        settings.SpeakerNames.Backend = names;
        settings.SpeakerNames.Enabled = namesOn;
        return settings;
    }

    [Fact]
    public void Nothing_reaches_a_language_model_until_somebody_picks_a_service()
    {
        var fresh = AppSettings.CreateDefault("C:\\Docs");
        Assert.All(Enum.GetValues<EgressPurpose>(), purpose => Assert.Null(MeetingEgress.Route(purpose, fresh)));
    }

    [Fact]
    public void Naming_follows_the_summary_to_ollama()
    {
        Assert.Equal("ollama", MeetingEgress.Route(EgressPurpose.SpeakerNames, Settings(backend: "ollama"))!.Preference);
    }

    [Fact]
    public void With_summaries_off_naming_asks_no_model()
    {
        Assert.Null(MeetingEgress.Route(EgressPurpose.Summary, Settings(summary: false)));
        Assert.Null(MeetingEgress.Route(EgressPurpose.SpeakerNames, Settings(summary: false)));
        Assert.Null(MeetingEgress.Route(EgressPurpose.SpeakerNames, Settings(backend: "none")));
    }

    [Fact]
    public void An_explicit_naming_backend_is_a_choice_for_naming_alone()
    {
        Assert.Equal("anthropic-api", MeetingEgress.Route(EgressPurpose.SpeakerNames, Settings(summary: false, names: "anthropic-api"))!.Preference);
        Assert.Null(MeetingEgress.Route(EgressPurpose.SpeakerNames, Settings(names: "none")));
        Assert.Null(MeetingEgress.Route(EgressPurpose.SpeakerNames, Settings(namesOn: false)));
    }

    [Fact]
    public void Private_talk_is_shown_to_nobody_while_it_is_off_or_nobody_writes_summaries()
    {
        var settings = Settings(backend: "claude-cli");
        Assert.Null(MeetingEgress.Route(EgressPurpose.PrivateTalk, settings));

        settings.PrivateTalk.Enabled = true;
        settings.PrivateTalk.Backend = "none";
        Assert.Null(MeetingEgress.Route(EgressPurpose.PrivateTalk, settings));

        settings.PrivateTalk.Backend = "summary";
        settings.Summary.Backend = "none";
        Assert.Null(MeetingEgress.Route(EgressPurpose.PrivateTalk, settings));
        settings.Summary.Backend = "claude-cli";
        settings.Summary.Enabled = false;
        Assert.Null(MeetingEgress.Route(EgressPurpose.PrivateTalk, settings));
    }

    [Fact]
    public void Private_talk_follows_the_summary_or_a_backend_of_its_own()
    {
        var settings = Settings(backend: "claude-cli");
        settings.Summary.Model = "claude-opus-5-5";
        settings.PrivateTalk.Enabled = true;
        Assert.Equal(new EgressRoute("claude-cli", "claude-opus-5-5"), MeetingEgress.Route(EgressPurpose.PrivateTalk, settings));

        // Ollama reads the private parts, the cloud service gets what is left.
        settings.PrivateTalk.Backend = "ollama";
        Assert.Equal("ollama", MeetingEgress.Route(EgressPurpose.PrivateTalk, settings)!.Preference);
        Assert.Equal("claude-cli", MeetingEgress.Route(EgressPurpose.Summary, settings)!.Preference);
        settings.Summary.Enabled = false;
        Assert.Equal("ollama", MeetingEgress.Route(EgressPurpose.PrivateTalk, settings)!.Preference);
        // What names are allowed says nothing about private talk.
        settings.SpeakerNames.Enabled = false;
        Assert.Equal("ollama", MeetingEgress.Route(EgressPurpose.PrivateTalk, settings)!.Preference);
    }

    [Fact]
    public void A_misspelt_backend_allows_nothing_rather_than_everything()
    {
        Assert.Empty(LanguageModelChain.Allowed("olama", _ => true));
        Assert.Equal(["ollama"], LanguageModelChain.Allowed("ollama", _ => true));
        Assert.Equal(["gemini-api"], LanguageModelChain.Allowed("gemini-api", _ => true));
        Assert.Equal(["anthropic-api", "ollama"], LanguageModelChain.Allowed("auto", name => name is "anthropic-api" or "ollama"));
    }

    [Theory]
    [InlineData("https://api.openai.com/v1", "openai-key")]
    [InlineData("https://openrouter.ai/api/v1", "compatible-key")]
    [InlineData("http://127.0.0.1:8080/v1", "compatible-key")]
    public void Each_key_goes_only_to_its_own_service(string baseUrl, string expected)
    {
        Assert.Equal(expected, KeyRouting.SummaryOpenAiKey(baseUrl, "openai-key", "compatible-key"));
    }

    [Fact]
    public void The_openai_key_never_reaches_a_remote_compatible_server()
    {
        Assert.Null(KeyRouting.SummaryOpenAiKey("https://openrouter.ai/api/v1", "openai-key", null));
        Assert.Equal("openai-key", KeyRouting.SummaryOpenAiKey("http://localhost:1234/v1", "openai-key", null));
    }

    [Theory]
    [InlineData("https://ollama.example.com", true)]
    [InlineData("http://127.0.0.1:11434", true)]
    [InlineData("http://192.168.1.5:11434", false)]
    public void Plain_http_is_only_accepted_on_this_computer(string url, bool acceptable)
    {
        Assert.Equal(acceptable, KeyRouting.AcceptableServer(url));
    }
}

public sealed class CliArgumentsTests
{
    [Fact]
    public void Claude_is_asked_with_no_tools_settings_mcp_or_history()
    {
        var arguments = CliArguments.Claude("C:\\t\\system.txt", null);
        Assert.Equal(
            ["--print", "--system-prompt-file", "C:\\t\\system.txt", "--output-format", "text", "--tools", "",
             "--setting-sources", "", "--mcp-config", """{"mcpServers":{}}""", "--strict-mcp-config",
             "--disable-slash-commands", "--no-session-persistence"],
            arguments);
        Assert.Equal(["--model", "claude-opus-5-5"], CliArguments.Claude("f", "claude-opus-5-5").TakeLast(2));
    }

    [Fact]
    public void Claude_is_told_the_chosen_model_and_effort()
    {
        var arguments = CliArguments.Claude("f", "claude-sonnet-5-5", "high");
        Assert.Equal(["--model", "claude-sonnet-5-5", "--effort", "high"], arguments.TakeLast(4));
        Assert.Contains("--print", arguments);
    }

    [Fact]
    public void Only_an_unknown_effort_option_is_retried_without_it()
    {
        Assert.True(CliArguments.RefusedEffort("claude.exe exited 1: error: unknown option '--effort'"));
        Assert.False(CliArguments.RefusedEffort("claude.exe exited 1: rate limit"));
    }

    [Fact]
    public void The_api_body_carries_model_and_effort_and_no_disabled_thinking()
    {
        var settings = AppSettings.CreateDefault("C:\\Docs");
        settings.Summary.Model = "claude-haiku-5-5";
        settings.Summary.Effort = "xhigh";
        var body = AnthropicRequest.Body(settings.Summary.AnthropicModel, settings.Summary.EffectiveEffort, "sys", "prompt");
        var json = body.ToJsonString();

        Assert.Equal("claude-haiku-5-5", (string?)body["model"]);
        Assert.Equal("xhigh", (string?)body["output_config"]!["effort"]);
        Assert.Null(body["effort"]);
        Assert.Null(body["thinking"]);
        Assert.DoesNotContain("budget_tokens", json);
        Assert.DoesNotContain("disabled", json);
        Assert.DoesNotContain("temperature", json);
    }

    [Fact]
    public void The_api_body_omits_effort_when_empty()
    {
        var body = AnthropicRequest.Body("claude-haiku-5-5", "", "sys", "prompt");
        Assert.Null(body["output_config"]);
    }

    [Fact]
    public void OpenAi_request_sends_reasoning_effort_only_when_supported()
    {
        var withEffort = OpenAiRequest.Body("gpt-5", "sys", "prompt", "high", supportsEffort: true);
        Assert.Equal("high", (string?)withEffort["reasoning_effort"]);

        var unsupported = OpenAiRequest.Body("gpt-4o", "sys", "prompt", "high", supportsEffort: false);
        Assert.Null(unsupported["reasoning_effort"]);

        var none = OpenAiRequest.Body("gpt-5", "sys", "prompt", ModelChoices.NoEffort, supportsEffort: true);
        Assert.Null(none["reasoning_effort"]);
    }

    [Fact]
    public void An_unset_model_and_effort_mean_sonnet_5_6_at_medium()
    {
        var summary = new SummarySettings();
        Assert.Equal("claude-sonnet-5-6", summary.AnthropicModel);
        Assert.Equal("medium", summary.EffectiveEffort);
        summary.Effort = "bogus";
        Assert.Equal("medium", summary.EffectiveEffort);
    }

    [Fact]
    public void Codex_passes_effort_only_for_supported_levels()
    {
        var withEffort = CliArguments.Codex("gpt-6.3-astra", "out.txt", [], "high");
        Assert.Contains("model_reasoning_effort=high", withEffort);

        var withUltra = CliArguments.Codex("gpt-6.3-astra", "out.txt", [], "ultra");
        Assert.DoesNotContain(withUltra, arg => arg.Contains("model_reasoning_effort"));

        var withPersistent = CliArguments.Codex("gpt-6.3-astra", "out.txt", [], "persistent");
        Assert.DoesNotContain(withPersistent, arg => arg.Contains("model_reasoning_effort"));
    }

    [Fact]
    public void Codex_switches_off_every_named_mcp_server()
    {
        var arguments = CliArguments.Codex("gpt-5", "out.txt", ["github", "files"]);
        Assert.Equal(
            ["exec", "--skip-git-repo-check", "--sandbox", "read-only", "--ephemeral",
             "-c", "mcp_servers.github.enabled=false", "-c", "mcp_servers.files.enabled=false",
             "--model", "gpt-5", "--output-last-message", "out.txt", "-"],
            arguments);
    }

    [Fact]
    public void Codex_skips_the_config_when_servers_cannot_be_named()
    {
        Assert.Contains("--ignore-user-config", CliArguments.Codex("gpt-5", "o", null));
        Assert.Contains("--ignore-user-config", CliArguments.Codex("gpt-5", "o", ["has.dot"]));
    }

    [Fact]
    public void Codex_without_a_chosen_model_is_left_to_pick_its_own()
    {
        Assert.DoesNotContain("--model", CliArguments.Codex(null, "o", []));
    }

    [Fact]
    public void A_codex_failure_is_told_by_its_error_not_by_the_prompt_it_echoed()
    {
        var output = """
            OpenAI Codex v0.159.0
            --------
            user
            Below is a meeting transcript with speaker labels.
            me: the confidential part
            warning: Model metadata for `gpt-5` not found.
            ERROR: {"type":"error","status":400,"error":{"type":"invalid_request_error","message":"The 'gpt-5' model is not supported when using Codex with a ChatGPT account."}}
            ERROR: {"type":"error","status":400,"error":{"type":"invalid_request_error","message":"The 'gpt-5' model is not supported when using Codex with a ChatGPT account."}}
            """;
        Assert.Equal("The 'gpt-5' model is not supported when using Codex with a ChatGPT account.", CliArguments.FailureDetail(output));
        Assert.Equal("Not logged in · Please run /login", CliArguments.FailureDetail("Not logged in · Please run /login\n"));
    }

    [Fact]
    public void Mcp_servers_are_found_in_every_toml_shape()
    {
        const string toml = """
            model = "gpt-5"
            mcp_servers.top.command = "x"
            [mcp_servers.github]
            command = "gh"
            [mcp_servers.github.env]
            TOKEN = "t"
            [mcp_servers]
            inline = { command = "y" }
            """;
        Assert.Equal(["top", "github", "inline"], CliArguments.McpServerNames(toml));
        Assert.Empty(CliArguments.McpServerNames("model = \"gpt-5\"")!);
        Assert.Null(CliArguments.McpServerNames("# mcp_servers are defined elsewhere\nx = \"mcp_servers\""));
    }
}
