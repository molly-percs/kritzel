using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Kritzel.Core;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

/// <summary>
/// The models each summary service offers, for the model picker. A list is
/// answered at once from memory, from the copy saved on disk or from the
/// built-in one, and asked of the provider in the background; <see cref="Changed"/>
/// says when a fresher one has arrived.
/// </summary>
/// <remarks>
/// Codex lists its subscription models through <c>codex debug models</c>, falling
/// back to its own default on older versions. Claude Code has no list command, so
/// its subscription combines the built-in or API list with the aliases it resolves
/// to its newest model itself.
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
        var found = lists.TryGetValue(key, out var known) ? known : Saved(key);
        if (found is not null)
        {
            // Claude Code always offers its "always latest" aliases beside the pinned versions.
            return service == "claude-cli"
                ? found with { Models = ModelCatalogParser.Distinct([.. found.Models, .. ModelCatalogParser.ClaudeAliases()]) }
                : found;
        }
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
                var codex = CommandLineTools.Find("codex");
                return codex is null ? (null, null) : ("codex", token => CodexModelsAsync(codex, token));
            }
            case "gemini-api":
            {
                var key = secrets.Get(SecretNames.Gemini);
                return string.IsNullOrWhiteSpace(key) ? (null, null) : ("gemini", token => client.GeminiAsync(key, token));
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
    /// What kritzel knows without asking: for Claude Code the pinned models plus
    /// the aliases it resolves to the newest model itself, for Codex its default
    /// model, and for Gemini the documented API lineup.
    /// </summary>
    public static ModelList BuiltIn(string service, SummarySettings summary) => service switch
    {
        "claude-cli" => new ModelList(ModelCatalogParser.BuiltInClaude(withAliases: true), ModelListSource.CommandLine),
        "anthropic-api" => new ModelList(ModelCatalogParser.BuiltInClaude(withAliases: false), ModelListSource.BuiltIn),
        "codex-cli" => new ModelList([new CatalogModel(ModelChoices.CodexDefault, T("Codex default model", "Codex-Standardmodell"))], ModelListSource.CommandLine),
        "gemini-api" => new ModelList(ModelCatalogParser.BuiltInGemini(), ModelListSource.BuiltIn),
        "ollama" => new ModelList([new CatalogModel(new SummarySettings().OllamaModel, new SummarySettings().OllamaModel)], ModelListSource.BuiltIn),
        "openai-api" when summary.UsesCompatibleOpenAi => new ModelList([], ModelListSource.BuiltIn),
        _ => new ModelList([new CatalogModel(SummarySettings.DefaultOpenAiModel, SummarySettings.DefaultOpenAiModel, ["low", "medium", "high"], "medium")], ModelListSource.BuiltIn),
    };

    private static async Task<IReadOnlyList<CatalogModel>?> CodexModelsAsync(string executable, CancellationToken cancellationToken)
    {
        try
        {
            var start = BackgroundProcess.StartInfo(executable, ["debug", "models"]);
            start.RedirectStandardInput = true;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.StandardOutputEncoding = Encoding.UTF8;
            start.StandardErrorEncoding = Encoding.UTF8;
            using var process = Process.Start(start);
            if (process is null) return null;
            process.StandardInput.Close();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var registration = timeout.Token.Register(() => { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
            var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            var stdout = await output.ConfigureAwait(false);
            _ = await error.ConfigureAwait(false);
            if (timeout.IsCancellationRequested || process.ExitCode != 0) return null;
            return ModelCatalogParser.Codex(stdout);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>A line for a model no list has: codex's own choice by its words, anything else by its id.</summary>
    public static CatalogModel Unlisted(ModelChoice choice) => new(choice.ModelId,
        choice is { Provider: ModelProvider.ChatGpt, ModelId: ModelChoices.CodexDefault } ? T("Codex default model", "Codex-Standardmodell") : choice.ModelId);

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
                AtomicFiles.Write(SavedPath, JsonSerializer.Serialize(saved, AtomicFiles.JsonOptions));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Without the copy the list is only asked for again next time.
            }
        }
    }

}
