using System.Globalization;

namespace Kritzel.Core.Localization;

/// <summary>
/// The language kritzel's own windows are in. Not the language meetings are held
/// in, and not the one summaries are written in: those are settings of their own.
/// </summary>
/// <remarks>
/// English unless <c>interface_language</c> in the config says otherwise. It is
/// settled before anything is shown and again when the setting changes; a window
/// reads its words when it is built, and those that are open build theirs anew.
/// </remarks>
public enum InterfaceLanguage
{
    English,
    German,
}

public static class Localized
{
    public const string Automatic = "auto";
    public static readonly IReadOnlyList<string> ConfiguredValues = [Automatic, "en", "de"];

    private static InterfaceLanguage process = InterfaceLanguage.English;
    private static readonly AsyncLocal<InterfaceLanguage?> scoped = new();

    /// <summary>English until the application settles it at startup.</summary>
    public static InterfaceLanguage Current
    {
        get => scoped.Value ?? process;
        set => process = value;
    }

    /// <summary>
    /// The language for one flow of work and everything it awaits, without
    /// touching the process's — how a test asks for German while tests beside it
    /// run in parallel and expect English.
    /// </summary>
    public static IDisposable Use(InterfaceLanguage language)
    {
        var previous = scoped.Value;
        scoped.Value = language;
        return new Restore(() => scoped.Value = previous);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    public static string Code => Current == InterfaceLanguage.German ? "de" : "en";

    public static CultureInfo Culture => CultureInfo.GetCultureInfo(Code == "de" ? "de-DE" : "en-US");

    /// <summary>One thing kritzel says, in both languages it can say it in.</summary>
    /// <remarks>
    /// The pair sits where the words are used rather than in a resource table:
    /// the sentence a person sees stays visible in the code that puts it
    /// on screen. Names of things (AssemblyAI, Ollama, parakeet) are not translated.
    /// </remarks>
    public static string T(string english, string german) =>
        Current == InterfaceLanguage.German ? german : english;

    /// <summary>The whole decision, as a function of its two inputs.</summary>
    /// <remarks>
    /// <c>auto</c>, which only the file can say, follows Windows' first display
    /// language. Anything kritzel does not speak, an old config's "ru", is English.
    /// </remarks>
    public static InterfaceLanguage Choose(string? configured, string systemLanguage)
    {
        var code = configured == Automatic ? systemLanguage.Split('-', '_')[0] : configured ?? "";
        return code.Equals("de", StringComparison.OrdinalIgnoreCase) ? InterfaceLanguage.German : InterfaceLanguage.English;
    }
}
