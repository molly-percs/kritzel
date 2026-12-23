using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kritzel.Core.Configuration;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.Core.Processing;

/// <summary>One model a provider offers: the id that is stored and the name a person reads.</summary>
/// <param name="Efforts">
/// The thinking depths the model accepts, when the provider says; null when it
/// does not, which keeps every depth on offer as before.
/// </param>
public sealed record CatalogModel(string Id, string Label, IReadOnlyList<string>? Efforts = null);

/// <summary>Where a list of models came from, so the settings can say how current it is.</summary>
public enum ModelListSource
{
    /// <summary>Asked of the provider just now.</summary>
    Live,
    /// <summary>Asked of the provider earlier and kept on disk for when it cannot be reached.</summary>
    Saved,
    /// <summary>The names the command-line tool resolves to its newest model by itself.</summary>
    CommandLine,
    /// <summary>The list that ships with kritzel.</summary>
    BuiltIn,
}

public sealed record ModelList(IReadOnlyList<CatalogModel> Models, ModelListSource Source, DateTimeOffset? FetchedAt = null);

/// <summary>
/// The models a provider has, asked of the provider itself, so a model released
/// after this version of kritzel can be picked without waiting for an update.
/// </summary>
/// <remarks>
/// Every request ends after a few seconds and every failure returns null: the
/// caller keeps the list it had, and a settings window never waits on a network.
/// Keys go only into the request headers of the provider they belong to and
/// never into an exception, a URL or a cache file.
/// </remarks>
public sealed class ModelCatalogClient(HttpClient http, TimeSpan? timeout = null)
{
    public const string AnthropicModelsUrl = "https://api.anthropic.com/v1/models";

    private readonly TimeSpan timeout = timeout ?? TimeSpan.FromSeconds(5);

    /// <summary>Every page of Anthropic's model list, newest first.</summary>
    public async Task<IReadOnlyList<CatalogModel>?> AnthropicAsync(string key, CancellationToken cancellationToken)
    {
        var models = new List<CatalogModel>();
        string? after = null;
        using var deadline = Deadline(cancellationToken);
        // Twenty pages of a hundred is far beyond what Anthropic lists; the cap only
        // stops a server that keeps saying there is more from looping forever.
        for (var page = 0; page < 20; page++)
        {
            var url = AnthropicModelsUrl + "?limit=100" + (after is null ? "" : "&after_id=" + Uri.EscapeDataString(after));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("x-api-key", key);
            request.Headers.Add("anthropic-version", "2023-06-01");
            var body = await SendAsync(request, deadline.Token).ConfigureAwait(false);
            if (body is null) return null;
            var parsed = ModelCatalogParser.AnthropicPage(body);
            if (parsed is null) return null;
            models.AddRange(parsed.Value.Models);
            if (!parsed.Value.HasMore || parsed.Value.LastId is null) break;
            after = parsed.Value.LastId;
        }
        return ModelCatalogParser.Distinct(models);
    }

    /// <summary>The models of OpenAI or of an OpenAI-compatible server, from <c>{base}/models</c>.</summary>
    public async Task<IReadOnlyList<CatalogModel>?> OpenAiAsync(string baseUrl, string? key, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/models", UriKind.Absolute, out var url)) return null;
        using var deadline = Deadline(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        var body = await SendAsync(request, deadline.Token).ConfigureAwait(false);
        return body is null ? null : ModelCatalogParser.OpenAi(body, KeyRouting.IsOpenAi(url));
    }

    /// <summary>The models Ollama has downloaded, from <c>{address}/api/tags</c>.</summary>
    public async Task<IReadOnlyList<CatalogModel>?> OllamaAsync(string baseUrl, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/api/tags", UriKind.Absolute, out var url)) return null;
        using var deadline = Deadline(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        var body = await SendAsync(request, deadline.Token).ConfigureAwait(false);
        return body is null ? null : ModelCatalogParser.Ollama(body);
    }

    private CancellationTokenSource Deadline(CancellationToken cancellationToken)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        return deadline;
    }

    private async Task<string?> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            // Offline, refused, too slow or no such server: the list stays as it was.
            return null;
        }
    }
}

/// <summary>What each provider's model list says, read into <see cref="CatalogModel"/>s.</summary>
public static partial class ModelCatalogParser
{
    public static (IReadOnlyList<CatalogModel> Models, bool HasMore, string? LastId)? AnthropicPage(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["data"] is not JsonArray data) return null;
            var models = new List<CatalogModel>();
            foreach (var item in data.OfType<JsonObject>())
            {
                if (item["id"]?.GetValueKind() != JsonValueKind.String) continue;
                var id = Bare(item["id"]!.GetValue<string>());
                var label = item["display_name"]?.GetValueKind() == JsonValueKind.String ? item["display_name"]!.GetValue<string>() : id;
                models.Add(new CatalogModel(id, label, Efforts(item["capabilities"])));
            }
            var hasMore = root["has_more"]?.GetValueKind() == JsonValueKind.True;
            var last = root["last_id"]?.GetValueKind() == JsonValueKind.String ? root["last_id"]!.GetValue<string>() : null;
            return (models, hasMore, last);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// The model ids of an OpenAI-style list, newest first. OpenAI's own list also
    /// holds models for speech, images and embeddings, which cannot write notes and
    /// are left out; a server of somebody's own lists only what it serves.
    /// </summary>
    public static IReadOnlyList<CatalogModel>? OpenAi(string json, bool officialOpenAi)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["data"] is not JsonArray data) return null;
            var models = data.OfType<JsonObject>()
                .Where(item => item["id"]?.GetValueKind() == JsonValueKind.String)
                .Select(item => (Id: item["id"]!.GetValue<string>(), Created: item["created"]?.GetValueKind() == JsonValueKind.Number ? item["created"]!.GetValue<long>() : 0))
                .Where(item => !officialOpenAi || WritesText(item.Id))
                .OrderByDescending(item => item.Created)
                .ThenBy(item => item.Id, StringComparer.Ordinal)
                .Select(item => new CatalogModel(item.Id, item.Id));
            return Distinct(models);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    public static IReadOnlyList<CatalogModel>? Ollama(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["models"] is not JsonArray list) return null;
            var models = list.OfType<JsonObject>()
                .Select(item => (item["name"] ?? item["model"])?.GetValueKind() == JsonValueKind.String ? (item["name"] ?? item["model"])!.GetValue<string>() : null)
                .OfType<string>()
                .Select(name => new CatalogModel(name, name));
            return Distinct(models);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// A dated snapshot as its bare name: kritzel stores bare model ids so that a
    /// setting keeps working when Anthropic refreshes the model behind the name.
    /// </summary>
    public static string Bare(string id) => DatedSnapshot().Replace(id, "");

    public static IReadOnlyList<CatalogModel> Distinct(IEnumerable<CatalogModel> models) =>
        models.Where(model => model.Id.Length > 0).DistinctBy(model => model.Id, StringComparer.Ordinal).ToArray();

    private static readonly string[] NotForNotes =
        ["embedding", "whisper", "tts", "dall-e", "image", "audio", "realtime", "transcribe", "moderation", "search", "davinci", "babbage", "sora", "computer-use"];

    private static bool WritesText(string id) =>
        !NotForNotes.Any(part => id.Contains(part, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The depths the Models API says a model takes: none when it says effort is
    /// unsupported, and null when it says nothing, so nothing is taken away on a guess.
    /// </summary>
    private static IReadOnlyList<string>? Efforts(JsonNode? capabilities)
    {
        if (capabilities?["effort"] is not JsonObject effort) return null;
        if (effort["supported"]?.GetValueKind() == JsonValueKind.False) return [];
        var levels = SummarySettings.Efforts.Where(level => effort[level] is not JsonObject leaf || leaf["supported"]?.GetValueKind() != JsonValueKind.False).ToArray();
        return levels;
    }

    [GeneratedRegex(@"-\d{8}$")]
    private static partial Regex DatedSnapshot();
}

/// <summary>Which of the summary's model settings matter for the service that writes the notes.</summary>
public static class SummaryOptions
{
    public const string ClaudeModel = "summary.model";
    public const string Effort = "summary.effort";
    public const string OpenAiModel = "summary.openai_model";
    public const string OpenAiServer = "summary.openai_base_url";
    public const string OllamaModel = "summary.ollama_model";
    public const string OllamaServer = "summary.ollama_base_url";

    public static readonly IReadOnlyList<string> ModelPaths = [ClaudeModel, OpenAiModel, OllamaModel];

    /// <summary>
    /// The service <c>auto</c> would hand the notes to: the first backend of the
    /// chain the runtime would ask, passing over an Ollama nobody chose unless it
    /// answered. Null when nothing is set up, which shows the Claude settings.
    /// </summary>
    /// <param name="chain">The runtime's backends in order, each with whether it is only the unchosen Ollama at the end.</param>
    public static string? ResolveAuto(IEnumerable<(string Name, bool UnchosenFallback)> chain, bool ollamaAnswers) =>
        chain.FirstOrDefault(backend => !backend.UnchosenFallback || (backend.Name == "ollama" && ollamaAnswers)).Name;

    /// <summary>The service whose settings to show: the chosen one, or what <c>auto</c> resolves to, Claude when unknown.</summary>
    public static string Shown(string backend, string? resolvedAuto) =>
        backend == "auto" ? resolvedAuto ?? "claude-cli" : backend;

    /// <summary>
    /// Whether a summary setting belongs on screen for this service. Settings of
    /// other services are hidden so the section reads as what this service needs;
    /// the server address shows only for somebody's own OpenAI-compatible server.
    /// </summary>
    public static bool Visible(string path, string service, bool ownServer) => path switch
    {
        ClaudeModel or Effort => service is "claude-cli" or "anthropic-api",
        OpenAiModel => service is "codex-cli" or "openai-api",
        OpenAiServer => service == "openai-api" && ownServer,
        OllamaModel or OllamaServer => service == "ollama",
        _ => true,
    };

    /// <summary>
    /// A model dropdown: the provider's models, the default marked and stored as
    /// nothing, and a stored id the provider does not list kept as its own line,
    /// so opening the menu never silently changes the model.
    /// </summary>
    /// <param name="defaultLabel">The default's words when the list has no better name for it.</param>
    public static (IReadOnlyList<SettingMenuItem> Items, int Selected) Menu(
        IEnumerable<CatalogModel> models, string? current, string defaultId, string? defaultLabel = null)
    {
        var list = ModelCatalogParser.Distinct(models).ToList();
        if (!list.Any(model => model.Id == defaultId)) list.Insert(0, new CatalogModel(defaultId, defaultLabel ?? defaultId));
        var items = list.Select(model => new SettingMenuItem(
            model.Id == defaultId ? null : JsonValue.Create(model.Id),
            model.Id,
            model.Id == defaultId ? (defaultLabel ?? model.Label) + T(" (default)", " (Standard)") : model.Label)).ToList();
        var value = string.IsNullOrWhiteSpace(current) ? defaultId : current.Trim();
        var selected = items.FindIndex(item => item.Value == value);
        if (selected < 0)
        {
            items.Add(new SettingMenuItem(JsonValue.Create(value), value, T($"Own value: {value}", $"Eigener Wert: {value}")));
            selected = items.Count - 1;
        }
        return (items, selected);
    }

    /// <summary>What a typed model id stores: nothing for the default or an empty field, the id otherwise.</summary>
    public static JsonNode? Typed(string text, string defaultId)
    {
        var id = text.Trim();
        return id.Length == 0 || id == defaultId ? null : JsonValue.Create(id);
    }
}
