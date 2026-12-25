using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class ModelChoicesTests
{
    [Fact]
    public void Each_provider_remembers_its_own_model_and_effort_across_switches()
    {
        var summary = new SummarySettings();

        ModelChoices.Choose(summary, new ModelChoice(ModelProvider.Claude, "claude-opus-5-6", "high"));
        ModelChoices.Choose(summary, new ModelChoice(ModelProvider.ChatGpt, "gpt-6.3-astra", "xhigh"));
        ModelChoices.Choose(summary, new ModelChoice(ModelProvider.Gemini, "gemini-4-neon", "high"));
        ModelChoices.Choose(summary, new ModelChoice(ModelProvider.OwnServer, "qwen3:8b", null));

        Assert.Equal(new ModelChoice(ModelProvider.OwnServer, "qwen3:8b", null), ModelChoices.Current(summary));
        Assert.Equal(new ModelChoice(ModelProvider.Claude, "claude-opus-5-6", "high"), ModelChoices.Remembered(summary, ModelProvider.Claude));
        Assert.Equal(new ModelChoice(ModelProvider.ChatGpt, "gpt-6.3-astra", "xhigh"), ModelChoices.Remembered(summary, ModelProvider.ChatGpt));
        Assert.Equal(new ModelChoice(ModelProvider.Gemini, "gemini-4-neon", "high"), ModelChoices.Remembered(summary, ModelProvider.Gemini));
    }

    [Fact]
    public void Switching_to_a_new_provider_or_access_does_not_silently_preselect_a_model()
    {
        var fresh = new SummarySettings();
        Assert.Null(ModelChoices.Current(fresh));
        Assert.Null(ModelChoices.Remembered(fresh, ModelProvider.Claude));
        Assert.Null(ModelChoices.Remembered(fresh, ModelProvider.ChatGpt));
        Assert.Null(ModelChoices.Remembered(fresh, ModelProvider.Gemini));
        Assert.Null(ModelChoices.Remembered(fresh, ModelProvider.OwnServer));

        // Switching ChatGPT from Subscription to API key clears selection when the model is not offered there.
        ModelChoices.Choose(fresh, new ModelChoice(ModelProvider.ChatGpt, "gpt-6.3-astra", "high"));
        ModelChoices.SetAccess(fresh, ModelProvider.ChatGpt, ModelAccess.ApiKey, [new CatalogModel("gpt-5", "gpt-5")]);
        Assert.Null(ModelChoices.Current(fresh));
        Assert.Equal("openai-api", fresh.Backend);
    }

    [Fact]
    public void Existing_configs_with_empty_claude_model_auto_or_ollama_keep_working()
    {
        var claudeLegacy = new SummarySettings { Backend = "claude-cli", Model = null };
        Assert.Equal(new ModelChoice(ModelProvider.Claude, SummarySettings.DefaultAnthropicModel, "medium"), ModelChoices.Current(claudeLegacy));

        var autoLegacy = new SummarySettings { Backend = "auto" };
        Assert.Null(ModelChoices.Current(autoLegacy));
        Assert.Null(ModelChoices.ProviderOf(autoLegacy));

        var ollamaLegacy = new SummarySettings { Backend = "ollama" };
        Assert.Equal(new ModelChoice(ModelProvider.OwnServer, SummarySettings.DefaultOllamaModel, null), ModelChoices.Current(ollamaLegacy));
        Assert.True(ModelChoices.UsesOllama(ollamaLegacy));
        Assert.True(ModelChoices.IsLocal(ollamaLegacy));
    }

    [Fact]
    public void Legacy_compatible_server_model_is_preserved_when_switching_away()
    {
        var summary = new SummarySettings
        {
            Backend = "openai-api",
            OpenAiBaseUrl = "https://router.example/v1",
            OpenAiModel = "vendor/model-x",
        };
        Assert.Equal(new ModelChoice(ModelProvider.OwnServer, "vendor/model-x", null), ModelChoices.Current(summary));

        ModelChoices.Choose(summary, new ModelChoice(ModelProvider.Claude, "claude-sonnet-5-6", "medium"));
        Assert.Equal(new ModelChoice(ModelProvider.OwnServer, "vendor/model-x", null), ModelChoices.Remembered(summary, ModelProvider.OwnServer));
    }

    [Fact]
    public void Turning_summaries_off_remembers_the_last_model()
    {
        var summary = new SummarySettings();
        ModelChoices.Choose(summary, new ModelChoice(ModelProvider.Claude, "claude-sonnet-5-6", "low"));
        ModelChoices.Choose(summary, null);

        Assert.False(summary.Enabled);
        Assert.Null(ModelChoices.Current(summary));
        Assert.Equal(new ModelChoice(ModelProvider.Claude, "claude-sonnet-5-6", "low"), ModelChoices.Remembered(summary, ModelProvider.Claude));
    }

    [Fact]
    public void Favourites_round_trip_including_model_ids_with_slashes()
    {
        var summary = new SummarySettings();
        var serverModel = new FavouriteModel(ModelProvider.OwnServer, "meta-llama/llama-3.3-70b");
        var claudeModel = new FavouriteModel(ModelProvider.Claude, "claude-opus-5-6");

        ModelChoices.SetFavourite(summary, serverModel, true);
        ModelChoices.SetFavourite(summary, claudeModel, true);
        ModelChoices.SetFavourite(summary, serverModel, true);

        Assert.Equal([serverModel, claudeModel], ModelChoices.Favourites(summary));

        ModelChoices.SetFavourite(summary, serverModel, false);
        Assert.Equal([claudeModel], ModelChoices.Favourites(summary));
    }

    [Fact]
    public void Gemini_always_uses_api_key_access()
    {
        var summary = new SummarySettings();
        Assert.Equal(ModelAccess.ApiKey, ModelChoices.Access(summary, ModelProvider.Gemini));
        Assert.Equal("gemini-api", ModelChoices.Service(summary, ModelProvider.Gemini));

        ModelChoices.SetAccess(summary, ModelProvider.Gemini, ModelAccess.Subscription, []);
        Assert.Equal(ModelAccess.ApiKey, ModelChoices.Access(summary, ModelProvider.Gemini));
    }

    [Fact]
    public void Own_server_covers_ollama_and_local_servers_report_local()
    {
        var summary = new SummarySettings { Backend = "ollama" };
        Assert.Equal("http://127.0.0.1:11434/v1", ModelChoices.ServerAddress(summary));
        Assert.True(ModelChoices.IsLocal(summary));

        ModelChoices.SetServerAddress(summary, "http://127.0.0.1:1234/v1");
        Assert.False(ModelChoices.UsesOllama(summary));
        Assert.Equal("openai-api", summary.Backend);
        Assert.True(ModelChoices.IsLocal(summary));

        ModelChoices.SetServerAddress(summary, "https://openrouter.ai/api/v1");
        Assert.False(ModelChoices.IsLocal(summary));

        ModelChoices.SetServerAddress(summary, "");
        Assert.True(ModelChoices.UsesOllama(summary));
        Assert.Equal("ollama", summary.Backend);
        Assert.True(ModelChoices.IsLocal(summary));
    }
}
