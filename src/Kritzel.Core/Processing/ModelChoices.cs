using Kritzel.Core.Configuration;

namespace Kritzel.Core.Processing;

/// <summary>Whose models write the notes. A server of somebody's own includes Ollama.</summary>
public enum ModelProvider { ChatGpt, Claude, Gemini, OwnServer }

/// <summary>How a provider is paid: the subscription its command-line tool is signed in to, or an API key.</summary>
public enum ModelAccess { Subscription, ApiKey }

/// <summary>A model somebody picked. The effort is null where the model has none.</summary>
public sealed record ModelChoice(ModelProvider Provider, string ModelId, string? Effort);

public sealed record FavouriteModel(ModelProvider Provider, string ModelId);

/// <summary>
/// The one model choice on screen, written into the settings each service keeps
/// for itself. Every service has its own model and effort, so going to another
/// provider and back finds the last choice again.
/// </summary>
/// <remarks>
/// A model that is not in the file means what it always meant for the service
/// that is in use: the default. For a service somebody turns to now, an empty
/// text says that nothing has been picked, and no model is asked until it has.
/// </remarks>
public static class ModelChoices
{
    /// <summary>The model id for letting codex choose, which is what an older codex without a model list is left to do.</summary>
    public const string CodexDefault = "default";

    /// <summary>The effort stored for a model that takes none.</summary>
    public const string NoEffort = "none";

    private const string Subscription = "subscription", ApiKey = "api-key", Ollama = "ollama";

    /// <summary>The model in use; null while summaries are off, on <c>auto</c>, or wait for somebody to pick one.</summary>
    public static ModelChoice? Current(SummarySettings summary) =>
        summary.IsOn && ProviderOf(summary) is { } provider ? Chosen(summary, provider, summary.Backend) : null;

    /// <summary>The model a provider was last used with, for coming back to it; null when none was ever picked.</summary>
    public static ModelChoice? Remembered(SummarySettings summary, ModelProvider provider)
    {
        var service = Service(summary, provider);
        if (service == summary.Backend) return Chosen(summary, provider, service);
        var picked = provider switch
        {
            ModelProvider.Claude => !string.IsNullOrWhiteSpace(summary.Model),
            ModelProvider.ChatGpt when service == "codex-cli" => summary.CodexModel is not null,
            ModelProvider.ChatGpt => summary.OpenAiModel is not null && !LooksLikeServerModel(summary),
            ModelProvider.Gemini => !string.IsNullOrWhiteSpace(summary.GeminiApiModel),
            ModelProvider.OwnServer when service == Ollama => summary.Server == Ollama || summary.OllamaModel != SummarySettings.DefaultOllamaModel,
            ModelProvider.OwnServer => summary.ServerModel is not null || LooksLikeServerModel(summary),
            _ => true,
        };
        return picked ? Chosen(summary, provider, service) : null;
    }

    /// <summary>The provider of the chosen service, null for <c>auto</c> and <c>none</c>.</summary>
    public static ModelProvider? ProviderOf(SummarySettings summary) => summary.Backend switch
    {
        "claude-cli" or "anthropic-api" => ModelProvider.Claude,
        "codex-cli" => ModelProvider.ChatGpt,
        "openai-api" => summary.UsesCompatibleOpenAi ? ModelProvider.OwnServer : ModelProvider.ChatGpt,
        "gemini-cli" or "gemini-api" => ModelProvider.Gemini,
        Ollama => ModelProvider.OwnServer,
        _ => null,
    };

    /// <summary>The service a provider's models are asked through, by the way somebody pays for it.</summary>
    public static string Service(SummarySettings summary, ModelProvider provider) => provider switch
    {
        ModelProvider.OwnServer => UsesOllama(summary) ? Ollama : "openai-api",
        _ => ServiceFor(provider, Access(summary, provider) ?? ModelAccess.Subscription),
    };

    private static string ServiceFor(ModelProvider provider, ModelAccess access) => (provider, access) switch
    {
        (ModelProvider.Claude, ModelAccess.Subscription) => "claude-cli",
        (ModelProvider.Claude, _) => "anthropic-api",
        (ModelProvider.Gemini, ModelAccess.Subscription) => "gemini-cli",
        (ModelProvider.Gemini, _) => "gemini-api",
        (_, ModelAccess.Subscription) => "codex-cli",
        _ => "openai-api",
    };

    /// <summary>The settings as they would be with this provider's service in use.</summary>
    public static SummarySettings As(SummarySettings summary, ModelProvider provider)
    {
        var copy = summary.Clone();
        copy.Enabled = true;
        Use(copy, provider, Service(summary, provider));
        return copy;
    }

    /// <summary>Puts a model in use, or with null turns summaries off and remembers what was in use.</summary>
    public static void Choose(SummarySettings summary, ModelChoice? choice)
    {
        if (choice is null)
        {
            summary.Enabled = false;
            return;
        }
        Keep(summary);
        var service = Service(summary, choice.Provider);
        Use(summary, choice.Provider, service);
        summary.Enabled = true;
        Store(summary, service, choice.ModelId, choice.Effort);
    }

    /// <summary>How a provider is paid: as it is in use, else as last said; null when nobody has said.</summary>
    public static ModelAccess? Access(SummarySettings summary, ModelProvider provider) =>
        provider is ModelProvider.OwnServer or ModelProvider.Gemini ? ModelAccess.ApiKey
        : ProviderOf(summary) == provider ? (summary.Backend.EndsWith("-cli", StringComparison.Ordinal) ? ModelAccess.Subscription : ModelAccess.ApiKey)
        : summary.Access.GetValueOrDefault(Key(provider)) switch
        {
            Subscription => ModelAccess.Subscription,
            ApiKey => ModelAccess.ApiKey,
            _ => null,
        };

    /// <summary>
    /// Says how a provider is paid. When it is in use its service changes with it:
    /// to the model last used that way, or to the present one when that is on offer
    /// there, and otherwise to none until somebody picks one.
    /// </summary>
    /// <param name="offered">The models on offer the new way.</param>
    public static void SetAccess(SummarySettings summary, ModelProvider provider, ModelAccess access, IReadOnlyList<CatalogModel> offered)
    {
        if (provider is ModelProvider.OwnServer or ModelProvider.Gemini) return;
        var inUse = ProviderOf(summary) == provider;
        var before = Access(summary, provider);
        if (inUse) Keep(summary);
        summary.Access[Key(provider)] = access == ModelAccess.Subscription ? Subscription : ApiKey;
        if (!inUse || before == access) return;
        var present = Chosen(summary, provider, summary.Backend);
        var service = ServiceFor(provider, access);
        Use(summary, provider, service);
        // Both ways to Claude share one model.
        if (provider == ModelProvider.Claude || !string.IsNullOrWhiteSpace(StoredModel(summary, service))) return;
        var same = present is null ? null : offered.FirstOrDefault(model => model.Id == present.ModelId);
        Store(summary, service, same?.Id ?? "", same is null ? null : Effort(same, present!.Effort));
    }

    /// <summary>The effort for a model: the wanted one when it can be had, else the model's own default.</summary>
    public static string? Effort(CatalogModel model, string? wanted) =>
        model.Efforts is not { Count: > 0 } efforts ? null
        : wanted is not null && efforts.Contains(wanted) ? wanted
        : model.DefaultEffort is { } usual && efforts.Contains(usual) ? usual
        : efforts.Contains("medium") ? "medium" : efforts[0];

    // MARK: a server of one's own

    /// <summary>
    /// Whether the server is an Ollama, which is asked in its own language: only
    /// there can it be told how much it has to read, and it drops what does not
    /// fit without a word. Without any address it is the one on this computer.
    /// </summary>
    public static bool UsesOllama(SummarySettings summary) =>
        summary.Backend == Ollama
        || ProviderOf(summary) != ModelProvider.OwnServer && (summary.Server == Ollama || !HasServer(summary));

    /// <summary>The address of the server, up to and with <c>/v1</c>, whichever kind it is.</summary>
    public static string ServerAddress(SummarySettings summary) =>
        UsesOllama(summary) ? summary.OllamaBaseUrl.TrimEnd('/') + "/v1" : HasServer(summary) ? summary.OpenAiBaseUrl : "";

    /// <summary>Whether the chosen backend keeps every transcript on this computer.</summary>
    public static bool IsLocal(SummarySettings summary) => IsLocal(summary.Backend, summary);

    /// <summary>Whether a specific backend keeps every transcript on this computer.</summary>
    public static bool IsLocal(string backend, SummarySettings summary) => backend switch
    {
        Ollama => KeyRouting.IsLocal(summary.OllamaBaseUrl),
        "openai-api" => summary.UsesCompatibleOpenAi && KeyRouting.IsLocal(summary.EffectiveOpenAiBaseUrl),
        _ => false,
    };

    /// <summary>Changes the server's address. Ollama is known by its port; no address means the Ollama on this computer.</summary>
    public static void SetServerAddress(SummarySettings summary, string address)
    {
        address = address.Trim().TrimEnd('/');
        var inUse = ProviderOf(summary) == ModelProvider.OwnServer;
        // Settled first: a custom address alone used to say which of the two is meant.
        if (summary.Backend == "openai-api" || HasServer(summary)) summary.OpenAiCompatible = summary.UsesCompatibleOpenAi;
        Keep(summary);
        var ollamaBefore = UsesOllama(summary);
        var ollama = address.Length == 0 || (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Port == 11434 && uri.AbsolutePath is "/" or "/v1");
        if (ollama)
        {
            summary.Server = Ollama;
            summary.OllamaBaseUrl = address.Length == 0 ? new SummarySettings().OllamaBaseUrl
                : address.EndsWith("/v1", StringComparison.Ordinal) ? address[..^3] : address;
            // The default model is a name in the settings, not one anybody picked.
            if (!ollamaBefore && summary.OllamaModel == SummarySettings.DefaultOllamaModel) summary.OllamaModel = "";
        }
        else
        {
            summary.Server = null;
            summary.OpenAiBaseUrl = address;
            if (ollamaBefore) summary.ServerModel ??= "";
        }
        if (inUse) Use(summary, ModelProvider.OwnServer, ollama ? Ollama : "openai-api");
    }

    private static bool HasServer(SummarySettings summary) =>
        !string.IsNullOrWhiteSpace(summary.OpenAiBaseUrl)
        && !(Uri.TryCreate(summary.OpenAiBaseUrl, UriKind.Absolute, out var uri) && uri.Host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase));

    // MARK: favourites

    public static IReadOnlyList<FavouriteModel> Favourites(SummarySettings summary) =>
        summary.Favourites.Select(Favourite).OfType<FavouriteModel>().Distinct().ToArray();

    public static void SetFavourite(SummarySettings summary, FavouriteModel model, bool on)
    {
        var text = Key(model.Provider) + "/" + model.ModelId;
        if (!on) summary.Favourites.RemoveAll(item => item == text);
        else if (!summary.Favourites.Contains(text)) summary.Favourites.Add(text);
    }

    private static FavouriteModel? Favourite(string text)
    {
        // Only the first slash: a server's own model names have slashes too.
        var slash = text.IndexOf('/');
        if (slash <= 0 || slash == text.Length - 1) return null;
        foreach (var provider in Enum.GetValues<ModelProvider>())
            if (Key(provider) == text[..slash]) return new(provider, text[(slash + 1)..]);
        return null;
    }

    private static string Key(ModelProvider provider) => provider switch
    {
        ModelProvider.ChatGpt => "chatgpt",
        ModelProvider.Claude => "claude",
        ModelProvider.Gemini => "gemini",
        _ => "server",
    };

    // MARK: where each service keeps its choice

    private static ModelChoice? Chosen(SummarySettings summary, ModelProvider provider, string service)
    {
        var (model, effort) = service switch
        {
            "claude-cli" or "anthropic-api" => (summary.AnthropicModel, summary.EffectiveEffort),
            "codex-cli" => (summary.CodexChoice, summary.CodexEffort),
            "gemini-cli" => (summary.GeminiModel, summary.GeminiEffort),
            "gemini-api" => (summary.GeminiApiModel, summary.GeminiApiEffort),
            Ollama => (summary.OllamaModel, null),
            _ when provider == ModelProvider.OwnServer => (summary.OwnServerModel, null),
            _ => (summary.ApiModel, summary.OpenAiEffort),
        };
        return string.IsNullOrWhiteSpace(model) ? null : new(provider, model, effort is NoEffort or "" ? null : effort);
    }

    private static string? StoredModel(SummarySettings summary, string service) => service switch
    {
        "codex-cli" => summary.CodexModel,
        "openai-api" => summary.OpenAiModel,
        "gemini-cli" => summary.GeminiModel,
        "gemini-api" => summary.GeminiApiModel,
        _ => null,
    };

    private static void Store(SummarySettings summary, string service, string model, string? effort)
    {
        switch (service)
        {
            case "claude-cli" or "anthropic-api": (summary.Model, summary.Effort) = (model, effort ?? NoEffort); break;
            case "codex-cli": (summary.CodexModel, summary.CodexEffort) = (model, effort); break;
            case "gemini-cli": (summary.GeminiModel, summary.GeminiEffort) = (model, effort); break;
            case "gemini-api": (summary.GeminiApiModel, summary.GeminiApiEffort) = (model, effort); break;
            case Ollama: summary.OllamaModel = model; break;
            default:
                if (summary.UsesCompatibleOpenAi) summary.ServerModel = model;
                else (summary.OpenAiModel, summary.OpenAiEffort) = (model, effort);
                break;
        }
    }

    private static void Use(SummarySettings summary, ModelProvider provider, string service)
    {
        summary.Backend = service;
        if (service == "openai-api") summary.OpenAiCompatible = provider == ModelProvider.OwnServer;
    }

    /// <summary>
    /// Writes down what is in use before something else is: the defaults a file may
    /// leave out, the one model setting OpenAI and a server of one's own used to
    /// share, and which kind of server it was.
    /// </summary>
    private static void Keep(SummarySettings summary)
    {
        if (LooksLikeServerModel(summary))
        {
            summary.ServerModel = summary.OpenAiModel;
            summary.OpenAiModel = null;
        }
        if (ProviderOf(summary) is not { } provider) return;
        if (provider != ModelProvider.OwnServer) summary.Access[Key(provider)] = Access(summary, provider) == ModelAccess.Subscription ? Subscription : ApiKey;
        switch (summary.Backend)
        {
            case "claude-cli" or "anthropic-api": summary.Model = summary.AnthropicModel; break;
            case "codex-cli": summary.CodexModel ??= summary.CodexChoice; break;
            case "openai-api" when provider == ModelProvider.OwnServer: (summary.ServerModel, summary.Server) = (summary.OwnServerModel, null); break;
            case "openai-api": summary.OpenAiModel ??= summary.ApiModel; break;
            case Ollama: summary.Server = Ollama; break;
        }
    }

    /// <summary>A file from before 1.6.2 whose OpenAI model is that of a server of somebody's own.</summary>
    private static bool LooksLikeServerModel(SummarySettings summary) =>
        summary.ServerModel is null && summary.UsesCompatibleOpenAi && summary.Backend != "codex-cli" && !string.IsNullOrWhiteSpace(summary.OpenAiModel);
}
