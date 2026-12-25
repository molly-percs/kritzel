using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

/// <summary>
/// The model lists behind the summary's model dropdowns, read from answers a stub
/// gives in place of the providers: no test here reaches a network.
/// </summary>
public sealed class ModelCatalogTests
{
    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private sealed class Silent : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Anthropic_is_asked_page_by_page_with_its_own_headers()
    {
        var stub = new Stub(request => request.RequestUri!.Query.Contains("after_id=claude-opus-5-5")
            ? Json("""{"data":[{"id":"claude-haiku-5-5","display_name":"Claude Haiku 5.5"}],"has_more":false,"last_id":"claude-haiku-5-5"}""")
            : Json("""{"data":[{"id":"claude-sonnet-5-5","display_name":"Claude Sonnet 5.5"},{"id":"claude-opus-5-5","display_name":"Claude Opus 5.5"}],"has_more":true,"last_id":"claude-opus-5-5"}"""));
        var models = await new ModelCatalogClient(new HttpClient(stub)).AnthropicAsync("sk-test", CancellationToken.None);

        Assert.Equal(["claude-sonnet-5-5", "claude-opus-5-5", "claude-haiku-5-5"], models!.Select(model => model.Id));
        Assert.Equal("Claude Opus 5.5", models![1].Label);
        Assert.Equal(2, stub.Requests.Count);
        foreach (var request in stub.Requests)
        {
            Assert.StartsWith(ModelCatalogClient.AnthropicModelsUrl, request.RequestUri!.ToString());
            Assert.Equal("sk-test", request.Headers.GetValues("x-api-key").Single());
            Assert.Equal("2023-06-01", request.Headers.GetValues("anthropic-version").Single());
            // The key travels in a header only, never in the address.
            Assert.DoesNotContain("sk-test", request.RequestUri!.ToString());
        }
    }

    [Fact]
    public async Task A_failing_or_silent_provider_gives_no_list_rather_than_an_error()
    {
        var refused = new Stub(_ => Json("""{"error":{"type":"authentication_error"}}""", HttpStatusCode.Unauthorized));
        Assert.Null(await new ModelCatalogClient(new HttpClient(refused)).AnthropicAsync("bad", CancellationToken.None));

        var garbled = new Stub(_ => Json("<html>"));
        Assert.Null(await new ModelCatalogClient(new HttpClient(garbled)).OllamaAsync("http://127.0.0.1:11434", CancellationToken.None));

        var started = DateTime.UtcNow;
        var slow = new ModelCatalogClient(new HttpClient(new Silent()), TimeSpan.FromMilliseconds(200));
        Assert.Null(await slow.OpenAiAsync("https://api.openai.com/v1", "k", CancellationToken.None));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Dated_snapshots_are_kept_by_their_bare_name_once()
    {
        var page = ModelCatalogParser.AnthropicPage("""
            {"data":[
              {"id":"claude-sonnet-5-5-20261001","display_name":"Claude Sonnet 5.5"},
              {"id":"claude-sonnet-5-5","display_name":"Claude Sonnet 5.5"},
              {"id":"claude-haiku-4-5-20251001","display_name":"Claude Haiku 4.5"}
            ],"has_more":false}
            """)!.Value;

        Assert.Equal(["claude-sonnet-5-5", "claude-haiku-4-5"], ModelCatalogParser.Distinct(page.Models).Select(model => model.Id));
        Assert.False(page.HasMore);
    }

    [Fact]
    public void Thinking_depths_follow_what_anthropic_says_and_stay_whole_when_it_says_nothing()
    {
        var page = ModelCatalogParser.AnthropicPage("""
            {"data":[
              {"id":"a","display_name":"A","capabilities":{"effort":{"supported":true,"low":{"supported":true},"medium":{"supported":true},"high":{"supported":true},"xhigh":{"supported":false},"max":{"supported":false}}}},
              {"id":"b","display_name":"B","capabilities":{"effort":{"supported":false}}},
              {"id":"c","display_name":"C"}
            ]}
            """)!.Value;

        Assert.Equal(["low", "medium", "high"], page.Models[0].Efforts);
        Assert.Empty(page.Models[1].Efforts!);
        Assert.Null(page.Models[2].Efforts);
    }

    [Fact]
    public async Task OpenAi_lists_models_that_write_text_newest_first_and_an_own_server_everything()
    {
        const string body = """
            {"data":[
              {"id":"gpt-5","created":100},
              {"id":"text-embedding-3-large","created":300},
              {"id":"whisper-1","created":50},
              {"id":"gpt-6","created":200},
              {"id":"gpt-image-1","created":250}
            ]}
            """;
        Assert.Equal(["gpt-6", "gpt-5"], ModelCatalogParser.OpenAi(body, officialOpenAi: true)!.Select(model => model.Id));
        Assert.Equal(5, ModelCatalogParser.OpenAi(body, officialOpenAi: false)!.Count);

        var stub = new Stub(_ => Json(body));
        var models = await new ModelCatalogClient(new HttpClient(stub)).OpenAiAsync("https://llm.example.com/v1/", "key", CancellationToken.None);
        Assert.Equal("https://llm.example.com/v1/models", stub.Requests.Single().RequestUri!.ToString());
        Assert.Equal("Bearer key", stub.Requests.Single().Headers.Authorization!.ToString());
        Assert.Equal(5, models!.Count);
    }

    [Fact]
    public async Task Ollama_lists_the_models_it_has_downloaded()
    {
        var stub = new Stub(_ => Json("""{"models":[{"name":"qwen3:8b","model":"qwen3:8b"},{"name":"llama3.3:70b"}]}"""));
        var models = await new ModelCatalogClient(new HttpClient(stub)).OllamaAsync("http://127.0.0.1:11434", CancellationToken.None);

        Assert.Equal("http://127.0.0.1:11434/api/tags", stub.Requests.Single().RequestUri!.ToString());
        Assert.Equal(["qwen3:8b", "llama3.3:70b"], models!.Select(model => model.Id));
    }

    [Theory]
    [InlineData("claude-cli", SummaryOptions.ClaudeModel)]
    [InlineData("anthropic-api", SummaryOptions.ClaudeModel)]
    [InlineData("codex-cli", SummaryOptions.OpenAiModel)]
    [InlineData("openai-api", SummaryOptions.OpenAiModel)]
    [InlineData("ollama", SummaryOptions.OllamaModel)]
    public void The_model_menu_belongs_to_the_service_writing_the_notes(string service, string path) =>
        Assert.Equal(path, SummaryOptions.ModelPath(service));

    [Fact]
    public void Automatic_shows_the_service_the_chain_would_use_and_claude_when_none()
    {
        Assert.Equal("codex-cli", SummaryOptions.Shown("auto", SummaryOptions.ResolveAuto([("codex-cli", false), ("ollama", true)], ollamaAnswers: false)));
        // Only the Ollama nobody chose is left: it counts once it answers.
        Assert.Equal("claude-cli", SummaryOptions.Shown("auto", SummaryOptions.ResolveAuto([("ollama", true)], ollamaAnswers: false)));
        Assert.Equal("ollama", SummaryOptions.Shown("auto", SummaryOptions.ResolveAuto([("ollama", true)], ollamaAnswers: true)));
        Assert.Equal("claude-cli", SummaryOptions.Shown("auto", SummaryOptions.ResolveAuto([], ollamaAnswers: false)));
        Assert.Equal("ollama", SummaryOptions.Shown("ollama", null));
    }

    [Fact]
    public void A_model_menu_keeps_the_default_and_a_stored_id_the_provider_does_not_list()
    {
        using var english = Localized.Use(InterfaceLanguage.English);
        var listed = new[] { new CatalogModel("llama3.3:70b", "llama3.3:70b") };

        var (items, selected) = SummaryOptions.Menu(listed, "my-own:1b", "qwen3:8b");
        Assert.Equal(["qwen3:8b", "llama3.3:70b", "my-own:1b"], items.Select(item => item.Value));
        Assert.Null(items[0].Store);
        Assert.EndsWith("(default)", items[0].Label);
        Assert.Equal(2, selected);
        Assert.Equal("my-own:1b", items[2].Store!.ToString());

        var (_, onDefault) = SummaryOptions.Menu(listed, null, "qwen3:8b");
        Assert.Equal(0, onDefault);
    }

    [Fact]
    public void Codex_lists_only_visible_models_in_priority_order_without_ultra_or_persistent()
    {
        const string json = """
            {"models":[
              {"slug":"gpt-6-luna","display_name":"GPT-6-Luna","visibility":"list","priority":9,"default_reasoning_level":"medium","supported_reasoning_levels":[{"effort":"low"},{"effort":"medium"},{"effort":"high"}]},
              {"slug":"gpt-reserve","display_name":"GPT-Reserve","visibility":"hide","priority":4,"default_reasoning_level":"medium","supported_reasoning_levels":[{"effort":"low"}]},
              {"slug":"gpt-6.3-astra","display_name":"GPT-6.3-Astra","visibility":"list","priority":1,"default_reasoning_level":"low","supported_reasoning_levels":[{"effort":"low"},{"effort":"medium"},{"effort":"high"},{"effort":"xhigh"},{"effort":"max"},{"effort":"ultra"},{"effort":"persistent"}]}
            ]}
            """;
        var models = ModelCatalogParser.Codex(json)!;

        Assert.Equal(["gpt-6.3-astra", "gpt-6-luna"], models.Select(model => model.Id));
        Assert.Equal("GPT-6.3-Astra", models[0].Label);
        Assert.Equal(["low", "medium", "high", "xhigh", "max"], models[0].Efforts);
        Assert.Equal("low", models[0].DefaultEffort);
        Assert.Equal(["low", "medium", "high"], models[1].Efforts);
        Assert.Equal("medium", models[1].DefaultEffort);
    }

    [Fact]
    public void Anthropic_marks_older_models_of_each_family_and_includes_latest_aliases_for_cli()
    {
        var builtInApi = ModelCatalogParser.BuiltInClaude(withAliases: false);
        Assert.Contains(builtInApi, model => model.Id == "claude-sonnet-5-6" && !model.Older);
        Assert.Contains(builtInApi, model => model.Id == "claude-opus-5-6" && !model.Older);
        Assert.Contains(builtInApi, model => model.Id == "claude-sonnet-5-5" && model.Older);
        Assert.Contains(builtInApi, model => model.Id == "claude-opus-5-5" && model.Older);
        Assert.DoesNotContain(builtInApi, model => model.Id == "sonnet");

        var builtInCli = ModelCatalogParser.BuiltInClaude(withAliases: true);
        Assert.Contains(builtInCli, model => model.Id == "sonnet");
        Assert.Contains(builtInCli, model => model.Id == "opus");
        Assert.Contains(builtInCli, model => model.Id == "haiku");
        Assert.Contains(builtInCli, model => model.Id == "fable");
    }

    [Fact]
    public void OpenAi_attaches_efforts_only_to_reasoning_models()
    {
        const string body = """
            {"data":[
              {"id":"gpt-5","created":200},
              {"id":"gpt-4o","created":150},
              {"id":"gpt-5-chat-latest","created":210},
              {"id":"o3-mini","created":180}
            ]}
            """;
        var official = ModelCatalogParser.OpenAi(body, officialOpenAi: true)!;
        Assert.Equal(["low", "medium", "high"], official.Single(model => model.Id == "gpt-5").Efforts);
        Assert.Equal(["low", "medium", "high"], official.Single(model => model.Id == "o3-mini").Efforts);
        Assert.Empty(official.Single(model => model.Id == "gpt-4o").Efforts!);
        Assert.Empty(official.Single(model => model.Id == "gpt-5-chat-latest").Efforts!);

        var ownServer = ModelCatalogParser.OpenAi(body, officialOpenAi: false)!;
        Assert.All(ownServer, model => Assert.Null(model.Efforts));
    }

    [Fact]
    public async Task Gemini_lists_text_models_with_documented_efforts_and_marks_older_generations()
    {
        const string body = """
            {"data":[
              {"id":"models/gemini-3.8-flash"},
              {"id":"models/gemini-4-neon"},
              {"id":"models/gemini-helium"},
              {"id":"models/text-embedding-004"},
              {"id":"models/gemini-3-pro-image"}
            ]}
            """;
        var stub = new Stub(_ => Json(body));
        var models = await new ModelCatalogClient(new HttpClient(stub)).GeminiAsync("gem-key", CancellationToken.None);

        Assert.Equal(ModelCatalogClient.GeminiModelsUrl, stub.Requests.Single().RequestUri!.ToString());
        Assert.Equal("Bearer gem-key", stub.Requests.Single().Headers.Authorization!.ToString());
        Assert.Equal(["gemini-4-neon", "gemini-helium", "gemini-3.8-flash"], models!.Select(model => model.Id));
        Assert.Equal(["low", "medium", "high", "xhigh"], models![0].Efforts);
        Assert.False(models[0].Older);
        Assert.Equal(["minimal", "low", "medium", "high", "xhigh"], models[1].Efforts);
        Assert.False(models[1].Older);
        Assert.Equal(["low", "medium", "high"], models[2].Efforts);
        Assert.True(models[2].Older);
    }
}
