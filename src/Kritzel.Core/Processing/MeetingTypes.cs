using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.Core.Processing;

/// <summary>A kind of meeting, and the template its summary is written after.</summary>
/// <param name="Id">What summary.type calls it. For somebody's own type the name of its file.</param>
public sealed record MeetingType(string Id, string Name, string Template);

/// <summary>
/// The kinds of meetings a summary can be written for: the standard one, three
/// that come with kritzel, and every further .md file in the templates folder.
/// </summary>
public static partial class MeetingTypes
{
    public const string Standard = "standard";
    public const string Client = "client";
    public const string Interview = "interview";
    public const string Weekly = "weekly";

    /// <summary>Longer than any template and far shorter than what lands in a folder by mistake.</summary>
    private const int MaximumBytes = 200_000;

    // The parts between the title lines and the rules, which all of them share with
    // SummaryTemplate.Default. In German like that one: the line about the language
    // decides what the note is written in.

    private const string ClientParts = """
        Schreibe aus dem Transkript ein knappes Protokoll eines Kundentermins in Markdown, wie es ein Projektteam intern ablegt und jederzeit vor dem Kunden vertreten könnte: sachlich, dicht, nur das Wesentliche.

        **Kernbotschaft:** ein bis drei Sätze: was der Kunde will und was vereinbart ist
        **Anliegen & Erwartungen des Kunden**
        - **Anliegen:** Hintergrund, Umfang, Termin oder Budget, soweit genannt
        **Themen & Entscheidungen**
        - **Thema:** Inhalt, Entscheidungen mit Status (beschlossen, nicht offiziell beschlossen, offen)
        **Zusagen von uns**
        - Zusage – Verantwortliche(r) – Frist
        **Zusagen des Kunden**
        - Zusage – Verantwortliche(r) – Frist
        **Offene Punkte & Risiken**
        - Punkt und was zur Klärung fehlt
        **Nächste Schritte**
        - Schritt, der noch keine Zusage oben ist – Verantwortliche(r) – Frist

        Preise, Mengen und Fristen immer mit ihrer Bedingung nennen. Jeder Punkt steht nur einmal, dort, wo er am besten passt. Was nicht zur Sprache kam, nicht erwähnen. Wer auf Kundenseite keinen Namen hat, heißt Kunde, nie „them“.
        """;

    private const string InterviewParts = """
        Schreibe aus dem Transkript ein knappes Protokoll eines Interviews oder Bewerbungsgesprächs in Markdown, mit dem jemand arbeiten kann, der nicht dabei war: sachlich, dicht, ohne Bewertung der Person.

        **Gesprächspartner:** Name, heutige Rolle, seit wann, in einer Zeile
        **Kernaussagen**
        - Aussage in einem kurzen Satz
        **Fragen & Antworten**
        - **Frage in Kurzform:** Antwort in ein bis zwei Sätzen
        **Zitate**
        - „Wortlaut“ (MM:SS)
        **Offene Fragen & Vereinbarungen**
        - Punkt – Verantwortliche(r) – Frist

        Kernaussagen sind höchstens drei: was jemand wissen muss, der sonst nichts liest. Sie fassen zusammen und wiederholen keine Antwort. Fragen und Antworten in der Reihenfolge des Gesprächs, Nachfragen zur selben Sache zusammengefasst, Begrüßung und Technik weglassen, Fragen des Gesprächspartners mit „(Rückfrage)“. Zitate sind höchstens fünf, nur Aussagen des Gesprächspartners, die mehr sagen als ihre Zusammenfassung, Wort für Wort aus dem Transkript und in dessen Sprache, mit der Zeit der Zeile. Urteile über andere als seine Sicht kennzeichnen, was er über sich selbst sagt, einfach berichten. Unter Vereinbarungen nur, was noch zu klären oder zu tun ist. Wer keinen Namen hat, heißt nach seiner Rolle, etwa Bewerberin oder Interviewer, nie „me“ oder „them“.
        """;

    private const string WeeklyParts = """
        Schreibe aus dem Transkript ein knappes Protokoll eines regelmäßigen Teamtermins in Markdown, das in einer Minute gelesen ist: sachlich, dicht, nur was sich seit dem letzten Mal geändert hat oder jetzt zu tun ist.

        **Kernbotschaft:** ein bis zwei Sätze
        **Stand**
        - **Thema oder Person:** erledigt, läuft oder blockiert, dazu das Wichtigste in einem Satz
        **Entscheidungen**
        - Was ab jetzt gilt
        **Hindernisse**
        - Hindernis – was oder wen es braucht
        **Aufgaben**
        - Aufgabe – Verantwortliche(r) – Frist

        Nach Themen gliedern, nach Personen nur, wenn reihum berichtet wurde. Jeder Punkt steht nur einmal: was ab jetzt gilt, unter Entscheidungen, was jemand tun wird, unter Aufgaben, alles Übrige im Stand. Was offen bleibt oder auf jemanden wartet, gehört zum Stand. Abwesenheiten, die den Plan betreffen, gehören zum Stand.
        """;

    private static readonly IReadOnlyList<(string Id, string Parts)> Own = [(Client, ClientParts), (Interview, InterviewParts), (Weekly, WeeklyParts)];

    /// <summary>What a built-in type is called on screen, or null for one of somebody's own.</summary>
    private static string? BuiltInName(string id) => id switch
    {
        Standard => T("Standard", "Standard"),
        Client => T("Client", "Kundentermin"),
        Interview => T("Interview", "Interview"),
        Weekly => T("Weekly", "Weekly"),
        _ => null,
    };

    /// <summary>Whether a type comes with kritzel, by its id.</summary>
    public static bool IsBuiltIn(string id) => BuiltInName(id.ToLowerInvariant()) is not null;

    /// <summary>Whether a built-in type is called so on screen, in either language.</summary>
    internal static bool IsBuiltInName(string name) =>
        Enum.GetValues<Localization.InterfaceLanguage>().Any(language =>
        {
            using var _ = Localization.Localized.Use(language);
            return new[] { Standard, Client, Interview, Weekly }.Any(id => name.Equals(BuiltInName(id), StringComparison.CurrentCultureIgnoreCase));
        });

    /// <summary>
    /// A template of kritzel's own for a type: its first paragraph, the title lines
    /// of the standard template, the parts and rules of the type, and the standard
    /// rules. So one that is changed there holds for all of them.
    /// </summary>
    public static string BuiltIn(string id)
    {
        var standard = Paragraphs(SummaryTemplate.Default);
        var own = Own.FirstOrDefault(type => type.Id == id);
        if (own.Parts is null) return SummaryTemplate.Default;
        var parts = Paragraphs(own.Parts);
        var title = string.Join('\n', standard[1].Split('\n').TakeWhile(line => !line.StartsWith("**Kernbotschaft", StringComparison.Ordinal)));
        return $"{parts[0]}\n\n{title}\n{parts[1]}\n\n{parts[2]}\n\n{standard[2]}";
    }

    private static string[] Paragraphs(string text) => text.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    // MARK: the folder

    /// <summary>
    /// The types to choose from, the standard one first and somebody's own last. A
    /// file named like a built-in type stands in for its template; one that is empty
    /// or cannot be read is as good as none.
    /// </summary>
    /// <param name="summaryTemplate">summary.template of the settings, which is the standard type where somebody wrote one.</param>
    public static IReadOnlyList<MeetingType> Load(string folder, string? summaryTemplate)
    {
        var files = Files(folder);
        var types = new List<MeetingType> { new(Standard, BuiltInName(Standard)!, string.IsNullOrWhiteSpace(summaryTemplate) ? SummaryTemplate.Default : summaryTemplate) };
        types.AddRange(Own.Select(type => new MeetingType(type.Id, BuiltInName(type.Id)!, files.GetValueOrDefault(type.Id) ?? BuiltIn(type.Id))));
        types.AddRange(files.Where(file => !IsBuiltIn(file.Key))
            .OrderBy(file => file.Key, StringComparer.CurrentCultureIgnoreCase).Select(file => new MeetingType(file.Key, file.Key, file.Value)));
        return types;
    }

    /// <summary>The type with this id, or the standard one when its file is gone.</summary>
    public static MeetingType Find(IReadOnlyList<MeetingType> types, string? id) =>
        types.FirstOrDefault(type => type.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? types[0];

    private static Dictionary<string, string> Files(string folder)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!Directory.Exists(folder)) return found;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.md"))
            {
                if (file.Name.StartsWith('.') || file.Name.StartsWith('~') || file.Length > MaximumBytes) continue;
                try
                {
                    if (File.ReadAllText(file.FullName).Trim() is { Length: > 0 } text) found[Path.GetFileNameWithoutExtension(file.Name)] = text;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        return found;
    }

    // MARK: the suggestion

    /// <summary>
    /// The type a meeting probably is: that of the last one with the same title,
    /// or what a word of the title says. A wrong guess costs one click, so the
    /// words are few and no model is asked.
    /// </summary>
    /// <param name="last">The type last used for a title, usually <see cref="MeetingTypeHistory.Last"/>.</param>
    public static MeetingType Suggest(string? title, IReadOnlyList<MeetingType> types, Func<string, string?> last)
    {
        if (string.IsNullOrWhiteSpace(title)) return types[0];
        if (last(title) is { } used && types.FirstOrDefault(type => type.Id.Equals(used, StringComparison.OrdinalIgnoreCase)) is { } known) return known;
        return Find(types, InterviewWords().IsMatch(title) ? Interview : WeeklyWords().IsMatch(title) ? Weekly : ClientWords().IsMatch(title) ? Client : Standard);
    }

    // Whole words, except where German joins them: "Bewerbungsgespräch", "Experteninterview", "Kundentermin".
    private const string Before = @"(?<![\p{L}\p{N}])";
    private const string After = @"(?![\p{L}\p{N}])";
    private const RegexOptions Words = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(Before + @"(\p{L}*interviews?|bewerbung\p{L}*|vorstellungsgespräche?|kandidat(in|en)?|candidates?)" + After, Words)]
    private static partial Regex InterviewWords();

    [GeneratedRegex(Before + "(weekly|jour fixe|jf|daily|standup|stand-up|sync|status|regeltermin)" + After, Words)]
    private static partial Regex WeeklyWords();

    [GeneratedRegex(Before + @"(clients?|customers?|kunde|kundin|kunden\p{L}*|lenkungskreis|steering|kick-off|kickoff|angebot\p{L}*|pitch)" + After, Words)]
    private static partial Regex ClientWords();
}

/// <summary>Which type the last meeting of the same name was.</summary>
public static partial class MeetingTypeHistory
{
    public const int MaximumFolders = 200;
    public static readonly TimeSpan MaximumTime = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// Walks the recordings from the newest and stops at the first with this title
    /// and a type. Neither a folder with years of meetings in it nor a slow share
    /// may hold up the question after the meeting, so it looks at so many and no longer.
    /// </summary>
    /// <param name="except">The meeting that is being asked about.</param>
    public static string? Last(string recordingsDirectory, string title, string? except = null, TimeSpan? maximumTime = null)
    {
        var wanted = Key(title);
        if (wanted.Length == 0) return null;
        var watch = Stopwatch.StartNew();
        except = except is null ? null : Path.GetFileName(Path.TrimEndingDirectorySeparator(except));
        try
        {
            if (!Directory.Exists(recordingsDirectory)) return null;
            // A folder's name begins with the day and time of its meeting.
            foreach (var directory in Directory.EnumerateDirectories(recordingsDirectory).OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Take(MaximumFolders))
            {
                if (watch.Elapsed >= (maximumTime ?? MaximumTime)) return null;
                if (Path.GetFileName(directory).Equals(except, StringComparison.OrdinalIgnoreCase)) continue;
                if (MeetingTypeChoice.Read(directory) is { } choice && TitleOf(directory) is { } other && Key(other) == wanted) return choice.Type;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>A title without what differs from one week to the next: its case, dates, numbers and punctuation.</summary>
    public static string Key(string title) =>
        string.Join(' ', NotLetters().Split(Months().Replace(title, " ").ToLowerInvariant()).Where(word => word.Length > 0));

    private static string? TitleOf(string directory)
    {
        try
        {
            using var meta = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "meta.json")));
            return meta.RootElement.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String ? title.GetString() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    [GeneratedRegex(@"[^\p{L}]+")]
    private static partial Regex NotLetters();

    private const string Month = @"(jan(uary|uar)?|feb(ruary|ruar)?|märz|mar(ch)?|apr(il)?|mai|may|june?|juni|july?|juli|aug(ust)?|sept?(ember)?|o[ck]t(ober)?|nov(ember)?|de[cz](ember)?)";

    /// <summary>Months are part of a date only beside a number: "12. November", "März 2027", and not "May I present".</summary>
    [GeneratedRegex(@"\d+\W*" + Month + @"\b|\b" + Month + @"\W*\d+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Months();
}

/// <summary>summary.type in the session folder: the type of this meeting, and whether a person chose it.</summary>
public sealed record MeetingTypeChoice(string Type, bool ByUser)
{
    public const string FileName = "summary.type";

    public static MeetingTypeChoice? Read(string sessionDirectory)
    {
        try
        {
            var path = Path.Combine(sessionDirectory, FileName);
            if (!File.Exists(path)) return null;
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() is not { Length: > 0 } id) return null;
            return new MeetingTypeChoice(id, root.TryGetProperty("by", out var by) && by.ValueKind == JsonValueKind.String && by.GetString() == "user");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public void Write(string sessionDirectory) => AtomicFiles.Write(Path.Combine(sessionDirectory, FileName),
        JsonSerializer.Serialize(new { type = Type, by = ByUser ? "user" : "rule" }));

    /// <summary>
    /// The type a summary is to be written for now. What a person chose is never
    /// changed. A guess is made again as long as there is no summary, because the
    /// title may have changed since; after that it stays, and a meeting from before
    /// there were types stays the standard one.
    /// </summary>
    public static MeetingType Settle(string sessionDirectory, string? title, IReadOnlyList<MeetingType> types)
    {
        var choice = Read(sessionDirectory);
        if (choice is { ByUser: true } || File.Exists(Path.Combine(sessionDirectory, "summary.md"))) return MeetingTypes.Find(types, choice?.Type);
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sessionDirectory));
        var type = MeetingTypes.Suggest(title, types, name => Path.GetDirectoryName(folder) is { } root ? MeetingTypeHistory.Last(root, name, folder) : null);
        if (choice?.Type != type.Id) new MeetingTypeChoice(type.Id, ByUser: false).Write(sessionDirectory);
        return type;
    }
}
