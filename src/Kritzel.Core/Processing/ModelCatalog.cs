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
/// <param name="DefaultEffort">The depth the provider recommends for the model.</param>
/// <param name="Older">Has a newer model of its family beside it and belongs under "more".</param>
public sealed record CatalogModel(string Id, string Label, IReadOnlyList<string>? Efforts = null, string? DefaultEffort = null, bool Older = false);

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
    public const string GeminiBaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai";
    public const string GeminiModelsUrl = GeminiBaseUrl + "/models";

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
        return ModelCatalogParser.MarkOlderClaude(ModelCatalogParser.Distinct(models));
    }

    /// <summary>The Gemini models available through Google's OpenAI-compatible endpoint.</summary>
    public async Task<IReadOnlyList<CatalogModel>?> GeminiAsync(string key, CancellationToken cancellationToken)
    {
        using var deadline = Deadline(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, GeminiModelsUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        var body = await SendAsync(request, deadline.Token).ConfigureAwait(false);
        return body is null ? null : ModelCatalogParser.Gemini(body);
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
                var efforts = Efforts(item["capabilities"]);
                var defaultEffort = efforts is { Count: > 0 } && efforts.Contains("medium") ? "medium" : null;
                models.Add(new CatalogModel(id, label, efforts, defaultEffort));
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
    /// Marks every older model of a Claude family (opus, sonnet, haiku, fable) as
    /// <see cref="CatalogModel.Older"/> while keeping the newest of each family on top.
    /// </summary>
    public static IReadOnlyList<CatalogModel> MarkOlderClaude(IReadOnlyList<CatalogModel> models)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return models.Select(model =>
        {
            var family = ClaudeFamily(model.Id);
            var older = family is not null && !seen.Add(family);
            return older ? model with { Older = true } : model;
        }).ToArray();
    }

    private static string? ClaudeFamily(string id)
    {
        foreach (var family in new[] { "opus", "sonnet", "haiku", "fable" })
            if (id.StartsWith("claude-" + family + "-", StringComparison.OrdinalIgnoreCase)) return family;
        return null;
    }

    /// <summary>
    /// The aliases Claude Code resolves to the latest model of each family, offered
    /// as explicit "always latest" choices alongside the pinned model versions.
    /// </summary>
    public static IReadOnlyList<CatalogModel> ClaudeAliases() =>
    [
        new("sonnet", T("Claude Sonnet (Latest)", "Claude Sonnet (Aktuell)"), SummarySettings.Efforts, "medium"),
        new("opus", T("Claude Opus (Latest)", "Claude Opus (Aktuell)"), SummarySettings.Efforts, "medium"),
        new("haiku", T("Claude Haiku (Latest)", "Claude Haiku (Aktuell)"), ["low", "medium", "high"], "medium"),
        new("fable", T("Claude Fable (Latest)", "Claude Fable (Aktuell)"), SummarySettings.Efforts, "medium"),
    ];

    /// <summary>The built-in Claude lineup when no live Models API list is available.</summary>
    public static IReadOnlyList<CatalogModel> BuiltInClaude(bool withAliases)
    {
        var models = SettingsSchema.ClaudeModelOptions.Select(option =>
        {
            IReadOnlyList<string> efforts = option.Value.Contains("haiku", StringComparison.OrdinalIgnoreCase)
                ? ["low", "medium", "high"]
                : SummarySettings.Efforts;
            return new CatalogModel(option.Value, option.Label, efforts, "medium");
        }).ToArray();
        var marked = MarkOlderClaude(models);
        return withAliases ? [.. marked, .. ClaudeAliases()] : marked;
    }

    /// <summary>
    /// The ChatGPT subscription models from <c>codex debug models</c>: only models
    /// with <c>visibility == "list"</c>, ordered by <c>priority</c>, with effort
    /// levels restricted to <c>low</c>.. <c>max</c> (<c>ultra</c> and <c>persistent</c>
    /// do not fit a meeting summary).
    /// </summary>
    public static IReadOnlyList<CatalogModel>? Codex(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["models"] is not JsonArray list) return null;
            var allowed = SummarySettings.Efforts;
            var parsed = new List<(int Priority, CatalogModel Model)>();
            foreach (var item in list.OfType<JsonObject>())
            {
                if (item["visibility"]?.GetValueKind() != JsonValueKind.String
                    || !string.Equals(item["visibility"]!.GetValue<string>(), "list", StringComparison.Ordinal))
                    continue;
                if (item["slug"]?.GetValueKind() != JsonValueKind.String) continue;
                var slug = item["slug"]!.GetValue<string>().Trim();
                if (slug.Length == 0) continue;
                var label = item["display_name"]?.GetValueKind() == JsonValueKind.String && !string.IsNullOrWhiteSpace(item["display_name"]!.GetValue<string>())
                    ? item["display_name"]!.GetValue<string>()
                    : slug;
                var priority = item["priority"]?.GetValueKind() == JsonValueKind.Number ? item["priority"]!.GetValue<int>() : int.MaxValue;
                IReadOnlyList<string>? efforts = null;
                if (item["supported_reasoning_levels"] is JsonArray levels)
                {
                    efforts = levels.OfType<JsonObject>()
                        .Select(level => level["effort"]?.GetValueKind() == JsonValueKind.String ? level["effort"]!.GetValue<string>() : null)
                        .OfType<string>()
                        .Where(level => allowed.Contains(level))
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();
                }
                var defaultEffort = item["default_reasoning_level"]?.GetValueKind() == JsonValueKind.String
                    ? item["default_reasoning_level"]!.GetValue<string>()
                    : null;
                if (defaultEffort is not null && (efforts is null || !efforts.Contains(defaultEffort)))
                    defaultEffort = null;
                parsed.Add((priority, new CatalogModel(slug, label, efforts, defaultEffort)));
            }
            return Distinct(parsed.OrderBy(entry => entry.Priority).ThenBy(entry => entry.Model.Id, StringComparer.Ordinal).Select(entry => entry.Model));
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
                .Select(item => officialOpenAi
                    ? OpenAiSupportsEffort(item.Id)
                        ? new CatalogModel(item.Id, item.Id, ["low", "medium", "high"], "medium")
                        : new CatalogModel(item.Id, item.Id, [])
                    : new CatalogModel(item.Id, item.Id));
            return Distinct(models);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Whether an official OpenAI API model accepts the <c>reasoning_effort</c> parameter.</summary>
    public static bool OpenAiSupportsEffort(string id)
    {
        var lower = id.ToLowerInvariant();
        if (lower.Contains("-chat-latest") || lower.StartsWith("o1-mini") || lower.StartsWith("o1-preview")) return false;
        return lower.StartsWith("o1") || lower.StartsWith("o3") || lower.StartsWith("o4")
            || lower.StartsWith("gpt-5") || lower.StartsWith("gpt-6");
    }

    /// <summary>The Gemini models known from Google's official documentation.</summary>
    public static IReadOnlyList<CatalogModel> BuiltInGemini() =>
    [
        new("gemini-4-neon", "Gemini 4 Neon", ["low", "medium", "high", "xhigh"], "medium"),
        new("gemini-4-carbon", "Gemini 4 Carbon", ["low", "medium", "high"], "medium"),
        new("gemini-4-hydrogen", "Gemini 4 Hydrogen", ["low", "medium", "high", "xhigh"], "medium"),
        new("gemini-helium", "Gemini Helium", ["minimal", "low", "medium", "high", "xhigh"], "medium"),
        new("gemini-3.8-flash", "Gemini 3.8 Flash", ["low", "medium", "high"], "medium", Older: true),
        new("gemini-3.5-flash-lite", "Gemini 3.5 Flash-Lite", ["low", "medium", "high"], "medium", Older: true),
    ];

    /// <summary>The Gemini text models from Google's OpenAI-compatible <c>/models</c> endpoint.</summary>
    public static IReadOnlyList<CatalogModel>? Gemini(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["data"] is not JsonArray data) return null;
            var known = BuiltInGemini().ToDictionary(model => model.Id, StringComparer.Ordinal);
            var order = BuiltInGemini().Select((model, index) => (model.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index, StringComparer.Ordinal);
            var models = new List<CatalogModel>();
            foreach (var item in data.OfType<JsonObject>())
            {
                if (item["id"]?.GetValueKind() != JsonValueKind.String) continue;
                var raw = item["id"]!.GetValue<string>().Trim();
                var id = raw.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? raw["models/".Length..] : raw;
                if (!id.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase) || !WritesGeminiText(id)) continue;
                if (known.TryGetValue(id, out var builtIn))
                {
                    models.Add(builtIn);
                    continue;
                }
                var efforts = GeminiEfforts(id);
                var defaultEffort = efforts.Count > 0 && efforts.Contains("medium") ? "medium" : null;
                var older = IsOlderGemini(id);
                models.Add(new CatalogModel(id, id, efforts, defaultEffort, older));
            }
            return Distinct(models
                .OrderBy(model => model.Older ? 1 : 0)
                .ThenBy(model => order.TryGetValue(model.Id, out var index) ? index : int.MaxValue)
                .ThenBy(model => model.Id, StringComparer.Ordinal));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Whether a Gemini API model accepts <c>reasoning_effort</c> on the OpenAI-compatible endpoint.</summary>
    public static bool GeminiSupportsEffort(string id) => GeminiEfforts(id).Count > 0;

    /// <summary>The <c>reasoning_effort</c> values documented for a Gemini model on Google's OpenAI-compatible endpoint.</summary>
    public static IReadOnlyList<string> GeminiEfforts(string id)
    {
        var lower = id.ToLowerInvariant();
        if (lower.StartsWith("gemini-helium")) return ["minimal", "low", "medium", "high", "xhigh"];
        if (lower.StartsWith("gemini-4-neon") || lower.StartsWith("gemini-4-hydrogen")) return ["low", "medium", "high", "xhigh"];
        if (lower.StartsWith("gemini-4-")) return ["low", "medium", "high"];
        if (lower.StartsWith("gemini-3") || lower.StartsWith("gemini-2.5")) return ["low", "medium", "high"];
        return [];
    }

    private static bool IsOlderGemini(string id) =>
        id.StartsWith("gemini-3", StringComparison.OrdinalIgnoreCase)
        || id.StartsWith("gemini-2", StringComparison.OrdinalIgnoreCase)
        || id.StartsWith("gemini-1", StringComparison.OrdinalIgnoreCase);

    private static readonly string[] NotForGeminiNotes =
        ["embedding", "imagen", "veo", "aqa", "tts", "audio", "live", "image", "lyria", "robotics", "computer-use"];

    private static bool WritesGeminiText(string id) =>
        !NotForGeminiNotes.Any(part => id.Contains(part, StringComparison.OrdinalIgnoreCase));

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
    public const string OpenAiModel = "summary.openai_model";
    public const string OllamaModel = "summary.ollama_model";

    /// <summary>The model setting of a service, Claude's for one without a setting of its own.</summary>
    public static string ModelPath(string service) => service switch
    {
        "codex-cli" or "openai-api" => OpenAiModel,
        "ollama" => OllamaModel,
        _ => ClaudeModel,
    };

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
            items.Add(new SettingMenuItem(JsonValue.Create(value), value, T($"Custom: {value}", $"Benutzerdefiniert: {value}")));
            selected = items.Count - 1;
        }
        return (items, selected);
    }

}
