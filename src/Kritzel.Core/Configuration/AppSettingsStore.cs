using System.Text.Json;
using System.Text.Json.Nodes;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.Core.Configuration;

/// <summary>Something wrong with config.json that the person needs to hear about.</summary>
/// <param name="Unreadable">
/// True when the file is not JSON at all. Then nothing in it is obeyed, nothing
/// is written over it, and transcription and summaries wait until it is fixed.
/// False for a single value kritzel cannot use, whose default applies instead.
/// </param>
public sealed record ConfigProblem(bool Unreadable, string Headline, string Explanation)
{
    public static ConfigProblem UnreadableFile(string reason) => new(
        true,
        T("config.json is unreadable and transcription and summaries are waiting",
          "config.json ist unlesbar und Transkription und Zusammenfassungen warten"),
        T($"kritzel keeps recording with the last readable settings and holds transcription, summaries and changed settings until config.json is repaired ({reason})",
          $"kritzel nimmt mit den zuletzt lesbaren Einstellungen weiter auf und hält Transkription, Zusammenfassungen und geänderte Einstellungen zurück, bis config.json repariert ist ({reason})"));

    public static ConfigProblem UnusableValue(string key, string found, string expected) => new(
        false,
        T("config.json has an unusable setting shown in Settings",
          "config.json enthält eine unbrauchbare Einstellung, zu sehen in den Einstellungen"),
        T($"{key} in config.json is {found} and kritzel uses the default because it expects {expected}",
          $"{key} in config.json ist {found} und kritzel nutzt den Standardwert, weil {expected} erwartet wird"));
}

public sealed class ConfigUnreadableException(ConfigProblem problem) : InvalidOperationException(problem.Explanation)
{
    public ConfigProblem Problem { get; } = problem;
}

public sealed record SettingsLoad(AppSettings Settings, IReadOnlyList<ConfigProblem> Problems)
{
    public bool IsUnreadable => Problems.Any(problem => problem.Unreadable);
}

/// <summary>
/// Reads and writes config.json. An unparseable file is never replaced and never
/// silently traded for defaults: the last settings read stay in force, and the
/// file waits for the person to fix it.
/// </summary>
public sealed class AppSettingsStore(string configPath, string homeDirectory)
{
    public string ConfigPath => configPath;
    public string HomeDirectory => homeDirectory;

    public AppSettings Defaults => AppSettings.CreateDefault(homeDirectory);

    /// <param name="lastGood">
    /// What was read before, which stays in force if the file cannot be read now.
    /// Null at startup: then an unreadable file means the conservative settings.
    /// </param>
    public SettingsLoad Load(AppSettings? lastGood = null)
    {
        if (!File.Exists(configPath)) return new(Defaults, []);

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(configPath),
                documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException exception)
        {
            return Unreadable(Reason(exception), lastGood);
        }
        catch (IOException exception)
        {
            return Unreadable(exception.Message, lastGood);
        }
        if (root is null) return new(Defaults, []);
        if (root is not JsonObject document)
            return Unreadable(T("the top level is not an object", "die oberste Ebene ist kein Objekt"), lastGood);

        var problems = RemoveUnusableValues(document);
        AppSettings settings;
        try
        {
            settings = SettingsDocument.FromNode(document);
        }
        catch (JsonException exception)
        {
            return Unreadable(Reason(exception), lastGood);
        }
        if (string.IsNullOrWhiteSpace(settings.RecordingsDirectory))
            settings.RecordingsDirectory = AppSettings.DefaultRecordingsDirectory(homeDirectory);
        return new(settings, problems);
    }

    /// <summary>Writes the settings, or refuses when the file on disk cannot be read.</summary>
    /// <exception cref="ConfigUnreadableException">The file is there and is not JSON.</exception>
    public void Save(AppSettings settings)
    {
        if (File.Exists(configPath))
        {
            try
            {
                JsonNode.Parse(File.ReadAllText(configPath),
                    documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            }
            catch (JsonException exception)
            {
                throw new ConfigUnreadableException(ConfigProblem.UnreadableFile(Reason(exception)));
            }
        }

        var directory = Path.GetDirectoryName(configPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var changes = SettingsDocument.Changes(settings, Defaults);
        var temporary = configPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, changes.ToJsonString(AppSettings.JsonOptions) + Environment.NewLine);
            File.Move(temporary, configPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private SettingsLoad Unreadable(string reason, AppSettings? lastGood) =>
        new(lastGood?.Clone() ?? AppSettings.CreateConservative(homeDirectory), [ConfigProblem.UnreadableFile(reason)]);

    private static string Reason(JsonException exception) =>
        exception.LineNumber is { } line
            ? T($"line {line + 1}", $"Zeile {line + 1}") + (exception.BytePositionInLine is { } column ? T($", column {column + 1}", $", Spalte {column + 1}") : "")
            : exception.Message;

    /// <summary>
    /// Takes out every value of the wrong kind — <c>"enabled": "false"</c>, a
    /// string where a switch belongs — so its default applies, and says so. A
    /// quoted "false" reads as off to anybody but a JSON parser, and it used to
    /// make the whole file unreadable.
    /// </summary>
    private static List<ConfigProblem> RemoveUnusableValues(JsonObject document)
    {
        var problems = new List<ConfigProblem>();
        foreach (var entry in SettingsSchema.Entries)
        {
            var keys = entry.Keys;
            JsonNode? parent = document;
            for (var index = 0; index < keys.Length - 1 && parent is not null; index++)
                parent = parent is JsonObject item && item.TryGetPropertyValue(keys[index], out var next) ? next : null;
            if (parent is not JsonObject container || !container.TryGetPropertyValue(keys[^1], out var value) || value is null)
                continue;
            var expected = Expected(entry, value);
            if (expected is null) continue;
            problems.Add(ConfigProblem.UnusableValue(entry.Path, Describe(value), expected));
            container.Remove(keys[^1]);
        }
        return problems;
    }

    private static string? Expected(SettingEntry entry, JsonNode value)
    {
        var kind = value.GetValueKind();
        return entry.Kind switch
        {
            SettingKind.Toggle => kind is JsonValueKind.True or JsonValueKind.False ? null : T("true or false", "true oder false"),
            SettingKind.Number => kind == JsonValueKind.Number && value.AsValue().TryGetValue<int>(out _) ? null : T("a whole number", "eine ganze Zahl"),
            SettingKind.Fraction => kind == JsonValueKind.Number && value.AsValue().TryGetValue<double>(out var share) && share is >= 0 and <= 1
                ? null : T("a number from 0 to 1", "eine Zahl von 0 bis 1"),
            SettingKind.Choice => kind == JsonValueKind.String && entry.Options!.Contains(value.GetValue<string>())
                ? null
                : T("one of ", "einen der Werte ") + string.Join(", ", entry.Options!),
            SettingKind.List => value is JsonArray array && array.All(item => item?.GetValueKind() == JsonValueKind.String)
                ? null : T("a list of strings", "eine Liste von Zeichenketten"),
            SettingKind.Command => value is JsonObject ? null : T("an object with executable and arguments", "ein Objekt mit executable und arguments"),
            _ => kind == JsonValueKind.String ? null : T("a string", "eine Zeichenkette"),
        };
    }

    private static string Describe(JsonNode value)
    {
        var text = value.ToJsonString();
        return text.Length <= 40 ? text : text[..40] + "…";
    }
}
