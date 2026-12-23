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
    [InlineData("claude-cli", "summary.model", true)]
    [InlineData("claude-cli", "summary.effort", true)]
    [InlineData("claude-cli", "summary.openai_model", false)]
    [InlineData("claude-cli", "summary.ollama_model", false)]
    [InlineData("anthropic-api", "summary.model", true)]
    [InlineData("codex-cli", "summary.openai_model", true)]
    [InlineData("codex-cli", "summary.openai_base_url", false)]
    [InlineData("codex-cli", "summary.effort", false)]
    [InlineData("openai-api", "summary.openai_model", true)]
    [InlineData("ollama", "summary.ollama_model", true)]
    [InlineData("ollama", "summary.ollama_base_url", true)]
    [InlineData("ollama", "summary.model", false)]
    [InlineData("none", "summary.model", false)]
    [InlineData("none", "summary.language", true)]
    public void Only_the_settings_of_the_service_writing_the_notes_show(string service, string path, bool shown) =>
        Assert.Equal(shown, SummaryOptions.Visible(path, service, ownServer: false));

    [Fact]
    public void The_server_address_shows_only_for_an_own_server()
    {
        Assert.False(SummaryOptions.Visible("summary.openai_base_url", "openai-api", ownServer: false));
        Assert.True(SummaryOptions.Visible("summary.openai_base_url", "openai-api", ownServer: true));
    }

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
    public void A_typed_model_id_stores_nothing_for_the_default_or_an_empty_field()
    {
        Assert.Null(SummaryOptions.Typed("  ", "gpt-5"));
        Assert.Null(SummaryOptions.Typed("gpt-5", "gpt-5"));
        Assert.True(JsonNode.DeepEquals(JsonValue.Create("gpt-6-mini"), SummaryOptions.Typed(" gpt-6-mini ", "gpt-5")));
    }
}
