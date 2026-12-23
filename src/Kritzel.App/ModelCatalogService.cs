using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

/// <summary>
/// The models each summary service offers, for the model dropdowns. A list is
/// answered at once from memory, from the copy saved on disk or from the
/// built-in one, and asked of the provider in the background; <see cref="Changed"/>
/// says when a fresher one has arrived.
/// </summary>
/// <remarks>
/// Neither claude nor codex has a command that lists models, so no tool is run
/// for this: the subscription is shown the aliases Claude Code resolves to its
/// newest model, or Anthropic's list when a key can ask for it.
/// </remarks>
public sealed class ModelCatalogService(HttpClient http, SecretStore secrets, string dataDirectory, CancellationToken lifetime)
{
    /// <summary>A list is asked for again after this long, so a window open for a day still learns of a new model.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);

    private readonly ModelCatalogClient client = new(http);
    private readonly ConcurrentDictionary<string, ModelList> lists = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> asked = new(StringComparer.Ordinal);
    private readonly Lock diskLock = new();
    private Dictionary<string, SavedList>? saved;

    /// <summary>A list changed. Raised on a pool thread.</summary>
    public event EventHandler? Changed;

    /// <summary>True keeps every list to what is saved and built in; the window tests set it so they never reach a network.</summary>
    public bool Offline { get; set; }

    public string SavedPath => Path.Combine(dataDirectory, "model-lists.json");

    /// <summary>The models offered for a service's model setting, the list asked for anew when it is due.</summary>
    public ModelList For(string service, SummarySettings summary)
    {
        var (key, fetch) = Source(service, summary);
        if (key is null || fetch is null) return BuiltIn(service, summary);
        if (!Offline && (!asked.TryGetValue(key, out var when) || DateTimeOffset.UtcNow - when > Fresh))
        {
            asked[key] = DateTimeOffset.UtcNow;
            _ = Task.Run(() => RefreshAsync(key, fetch));
        }
        if (lists.TryGetValue(key, out var known)) return known;
        if (Saved(key) is { } stored) return stored;
        return BuiltIn(service, summary);
    }

    /// <summary>Whether Ollama answered with its models, which is when <c>auto</c> would reach it.</summary>
    public bool OllamaAnswers(SummarySettings summary) =>
        lists.TryGetValue(OllamaKey(summary.OllamaBaseUrl), out var list) && list.Source == ModelListSource.Live && list.Models.Count > 0;

    /// <summary>
    /// Where a service's models are asked for, under a key that names the
    /// provider and server but never a secret; null where only the built-in list
    /// can be shown.
    /// </summary>
    private (string? Key, Func<CancellationToken, Task<IReadOnlyList<CatalogModel>?>>? Fetch) Source(string service, SummarySettings summary)
    {
        switch (service)
        {
            case "claude-cli" or "anthropic-api":
            {
                // The subscription itself cannot be asked for its models; a key,
                // stored in kritzel or set for Claude Code, can ask Anthropic.
                var key = secrets.Get(SecretNames.Anthropic) is { Length: > 0 } stored ? stored
                    : service == "claude-cli" ? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") : null;
                return string.IsNullOrWhiteSpace(key) ? (null, null) : ("anthropic", token => client.AnthropicAsync(key, token));
            }
            case "codex-cli":
            {
                var key = secrets.Get(SecretNames.OpenAi);
                return string.IsNullOrWhiteSpace(key) ? (null, null)
                    : ("openai|https://api.openai.com/v1", token => client.OpenAiAsync("https://api.openai.com/v1", key, token));
            }
            case "openai-api":
            {
                var baseUrl = summary.EffectiveOpenAiBaseUrl;
                if (!KeyRouting.AcceptableServer(baseUrl)) return (null, null);
                var key = KeyRouting.SummaryOpenAiKey(baseUrl, secrets.Get(SecretNames.OpenAi), secrets.Get(SecretNames.OpenAiCompatible));
                // A server on this computer may need no key at all; one elsewhere does.
                if (string.IsNullOrWhiteSpace(key) && !(Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && KeyRouting.IsLocal(uri))) return (null, null);
                return ("openai|" + baseUrl.TrimEnd('/'), token => client.OpenAiAsync(baseUrl, key, token));
            }
            case "ollama":
            {
                var baseUrl = summary.OllamaBaseUrl;
                return KeyRouting.AcceptableServer(baseUrl) ? (OllamaKey(baseUrl), token => client.OllamaAsync(baseUrl, token)) : (null, null);
            }
            default:
                return (null, null);
        }
    }

    private static string OllamaKey(string baseUrl) => "ollama|" + baseUrl.TrimEnd('/');

    /// <summary>
    /// What kritzel knows without asking: for Claude Code the aliases it resolves
    /// to the newest model itself, then the Claude models of this version.
    /// </summary>
    public static ModelList BuiltIn(string service, SummarySettings summary)
    {
        IReadOnlyList<CatalogModel> claude = SettingsSchema.ClaudeModelOptions.Select(option => new CatalogModel(option.Value, option.Label)).ToArray();
        return service switch
        {
            "claude-cli" => new ModelList(
            [
                .. claude,
                new CatalogModel("sonnet", T("Sonnet, the newest one", "Sonnet, das neueste")),
                new CatalogModel("opus", T("Opus, the newest one", "Opus, das neueste")),
                new CatalogModel("haiku", T("Haiku, the newest one", "Haiku, das neueste")),
            ], ModelListSource.CommandLine),
            "anthropic-api" => new ModelList(claude, ModelListSource.BuiltIn),
            "ollama" => new ModelList([new CatalogModel(new SummarySettings().OllamaModel, new SummarySettings().OllamaModel)], ModelListSource.BuiltIn),
            _ => new ModelList([new CatalogModel(new SummarySettings().OpenAiModel, new SummarySettings().OpenAiModel)], ModelListSource.BuiltIn),
        };
    }

    private async Task RefreshAsync(string key, Func<CancellationToken, Task<IReadOnlyList<CatalogModel>?>> fetch)
    {
        IReadOnlyList<CatalogModel>? models;
        try { models = await fetch(lifetime).ConfigureAwait(false); }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Whatever the provider sent back, the dropdown keeps the list it has.
            models = null;
        }
        if (models is null || models.Count == 0 || lifetime.IsCancellationRequested) return;
        var list = new ModelList(models, ModelListSource.Live, DateTimeOffset.Now);
        lists[key] = list;
        Save(key, list);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed record SavedList(DateTimeOffset Fetched, List<CatalogModel> Models);

    private ModelList? Saved(string key)
    {
        lock (diskLock)
        {
            saved ??= Load();
            return saved.TryGetValue(key, out var list) && list.Models.Count > 0
                ? new ModelList(list.Models, ModelListSource.Saved, list.Fetched)
                : null;
        }
    }

    private Dictionary<string, SavedList> Load()
    {
        try
        {
            return File.Exists(SavedPath)
                ? JsonSerializer.Deserialize<Dictionary<string, SavedList>>(File.ReadAllText(SavedPath), AtomicFiles.JsonOptions) ?? []
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return [];
        }
    }

    /// <summary>Kept on disk so the dropdown still offers the models after a restart without network. Ids and names only.</summary>
    private void Save(string key, ModelList list)
    {
        lock (diskLock)
        {
            saved ??= Load();
            saved[key] = new SavedList(list.FetchedAt ?? DateTimeOffset.Now, [.. list.Models]);
            try
            {
                Directory.CreateDirectory(dataDirectory);
                var temporary = SavedPath + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(saved, AtomicFiles.JsonOptions));
                File.Move(temporary, SavedPath, overwrite: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Without the copy the list is only asked for again next time.
            }
        }
    }

    /// <summary>One plain sentence on where the list in a dropdown came from.</summary>
    public static string Describe(string service, ModelList list) => list.Source switch
    {
        ModelListSource.Live => service switch
        {
            "claude-cli" or "anthropic-api" => T("Current list from Anthropic", "Aktuelle Liste von Anthropic"),
            "ollama" => T("The models installed in your Ollama", "Die in deinem Ollama installierten Modelle"),
            "codex-cli" => T("Current list from OpenAI", "Aktuelle Liste von OpenAI"),
            _ => T("Current list from the server", "Aktuelle Liste vom Server"),
        },
        ModelListSource.Saved => T($"List saved on {list.FetchedAt:d} for times without a connection",
            $"Gespeicherte Liste vom {list.FetchedAt:d} für Zeiten ohne Verbindung"),
        ModelListSource.CommandLine => T("Claude Code resolves Sonnet, Opus and Haiku to the newest model itself and a key in kritzel brings Anthropic’s full list",
            "Claude Code löst Sonnet, Opus und Haiku selbst zum neuesten Modell auf und ein Schlüssel in kritzel bringt die volle Liste von Anthropic"),
        _ => service switch
        {
            "codex-cli" => T("Codex’s own model and the built-in list", "Das eigene Modell von Codex und die eingebaute Liste"),
            "ollama" => T("Ollama is offline right now and its models appear once it runs", "Ollama ist gerade offline und seine Modelle erscheinen, sobald es läuft"),
            _ => T("Built-in list", "Eingebaute Liste"),
        },
    };
}
