namespace Kritzel.Core.Captions;

/// <summary>Whose number a source is, as the list of participants has it.</summary>
public sealed record SourceName(long Source, string Name);

/// <summary>What the bot's page answers to one look.</summary>
/// <param name="Active">The sources in the sound since the last look.</param>
/// <param name="Dominant">The source Teams calls the main speaker, or 0.</param>
/// <param name="Sound">Sound tracks that are there.</param>
/// <param name="Video">Pictures that are coming in.</param>
/// <param name="Names">Names that are new since the last look.</param>
/// <param name="Tiles">For every lit frame the words written on it. Null when the frames were not looked at.</param>
public sealed record SpeakingLook(
    IReadOnlyList<long>? Active,
    long Dominant,
    int Sound,
    int Video,
    IReadOnlyList<SourceName>? Names = null,
    IReadOnlyList<IReadOnlyList<string>>? Tiles = null);

/// <summary>
/// Turns looks into turns. It has three witnesses and leans on no single one:
/// the numbers in the sound say when, the list of participants says who, and
/// the lit frames say both where one of the others is missing.
/// </summary>
/// <remarks>
/// A number without a name gets the one on the lit frame once the two were seen
/// together, alone, often enough. If the sound carries no numbers at all, the
/// frames alone are followed.
/// </remarks>
public sealed class SpeakingRecorder(Action<SpeakingEntry> write, string botName)
{
    /// <summary>A pause for breath ends no turn.</summary>
    public const long BreathMs = 700;
    /// <summary>What one look may reach back over. A look that came late says nothing about the time before.</summary>
    private const long ReachMs = 500;
    private const int Votes = 4;
    private const double Share = 0.8;

    private readonly Dictionary<string, Open> open = [];
    private readonly Dictionary<long, string> names = [];
    private readonly Dictionary<long, Dictionary<string, int>> votes = [];
    private readonly HashSet<long> sources = [];
    private long before = long.MinValue;
    private int looks, tileTurns, learned;
    private bool sound, dominant;

    private sealed class Open(long from, long to, long? source, string? name)
    {
        public long From { get; } = from;
        public long To { get; set; } = to;
        public long? Source { get; } = source;
        public string? Name { get; } = name;
    }

    /// <summary>Whether the next look should read the lit frames, which costs a search through the page.</summary>
    public bool WantsTiles => sources.Count == 0 || sources.Any(source => !names.ContainsKey(source));

    public void Look(SpeakingLook look, long elapsedMs, bool paused)
    {
        looks++;
        sound |= look.Sound > 0;
        dominant |= look.Dominant > 0;
        foreach (var (source, name) in look.Names ?? []) Name(source, name);
        // Paused means the person wanted that stretch out of the meeting.
        if (paused)
        {
            End();
            before = elapsedMs;
            return;
        }
        var from = Math.Max(0, Math.Max(before, elapsedMs - ReachMs));
        before = elapsedMs;
        var active = look.Active ?? [];
        sources.UnionWith(active);
        var lit = (look.Tiles ?? []).Select(NameOn).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        foreach (var source in active) Hear($"#{source}", from, elapsedMs, source, null);
        if (active.Count == 1 && lit.Length == 1 && !names.ContainsKey(active[0])) Vote(active[0], lit[0]);
        if (sources.Count == 0)
            foreach (var name in lit) Hear(name, from, elapsedMs, null, name);
        foreach (var (key, turn) in open.Where(entry => elapsedMs - entry.Value.To > BreathMs).ToArray())
        {
            open.Remove(key);
            Write(turn);
        }
    }

    /// <summary>Writes down what is still being said. The bot left, or the recording ended or pauses.</summary>
    public void End()
    {
        foreach (var turn in open.Values.OrderBy(turn => turn.From)) Write(turn);
        open.Clear();
    }

    /// <summary>What worked, in numbers: enough to see after a real call which way broke, and nothing about anybody.</summary>
    public object Summary() => new
    {
        looks,
        sound,
        sources = sources.Count,
        named = sources.Count(names.ContainsKey),
        listed = names.Count,
        learned_from_frames = learned,
        turns_from_frames = tileTurns,
        main_speaker = dominant,
    };

    private void Hear(string key, long from, long to, long? source, string? name)
    {
        if (open.TryGetValue(key, out var turn)) turn.To = to;
        else open[key] = new Open(from, to, source, name);
    }

    private void Write(Open turn)
    {
        if (turn.Source is null) tileTurns++;
        write(new SpeakingEntry(turn.From, turn.To, turn.Source, turn.Name));
    }

    private void Name(long source, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || names.TryGetValue(source, out var known) && known == name) return;
        names[source] = name;
        write(new SpeakingEntry(null, null, source, name));
    }

    private void Vote(long source, string name)
    {
        if (!votes.TryGetValue(source, out var count)) votes[source] = count = new(StringComparer.Ordinal);
        count[name] = count.GetValueOrDefault(name) + 1;
        if (count[name] < Votes || count[name] < count.Values.Sum() * Share) return;
        learned++;
        Name(source, name);
    }

    /// <summary>
    /// The name on a frame: words the list of participants knows, else the first
    /// that look like a name. Teams writes ids of its own in the same places, and
    /// one of those in the minutes would be worse than none.
    /// </summary>
    private string? NameOn(IReadOnlyList<string> words)
    {
        var said = words.Select(word => word.Trim()).Where(word => word.Length > 0).ToArray();
        var listed = said.Select(word => names.Values.FirstOrDefault(name => word == name || word.StartsWith(name + ",", StringComparison.Ordinal))).FirstOrDefault(name => name is not null);
        var found = listed ?? said.Select(word => word.Split(',')[0].Trim()).FirstOrDefault(LooksLikeName);
        // Compared as written: the bot's name has its owner's in it, and that is somebody else.
        return found is null || found.StartsWith(botName, StringComparison.Ordinal) ? null : found;
    }

    private static bool LooksLikeName(string word) =>
        word.Length is > 1 and < 80
        && char.IsUpper(word[0])
        && !word.Any(letter => char.IsDigit(letter) || letter is ':' or '_' or '/' or '{')
        && word.Contains(' ', StringComparison.Ordinal);
}
