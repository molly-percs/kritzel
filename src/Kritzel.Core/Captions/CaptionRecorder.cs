namespace Kritzel.Core.Captions;

/// <summary>A caption line as it reads on screen right now.</summary>
public sealed record CaptionSnapshotLine(string Line, string Speaker, string Text);

/// <summary>
/// Where captions are read from: the Teams window through UI Automation in
/// the app, a list in the tests. Reading never touches Teams, it only looks.
/// </summary>
public interface ICaptionSource
{
    /// <summary>The caption lines on screen, or null when no caption pane can be found at all.</summary>
    IReadOnlyList<CaptionSnapshotLine>? Read();

    /// <summary>
    /// The shape of what the source can see, as JSON, with no names or text in
    /// it: what the next real call needs to show when captions were not found.
    /// </summary>
    string Describe();
}

/// <summary>
/// The bookkeeping of one Teams recording's captions, apart from the polling
/// and the files so it can be tested: it turns screen snapshots into the
/// sightings captions.jsonl keeps, writing a line only when it is new or its
/// text or speaker changed, and it says once when captions stayed away so
/// the person can be told how to get names, and the tree can be described.
/// </summary>
public sealed class CaptionRecorder(ICaptionSource source, Action<CaptionEvent> write)
{
    /// <summary>How long a Teams recording runs without a caption before kritzel says so.</summary>
    public static readonly TimeSpan MissingAfter = TimeSpan.FromSeconds(90);

    private readonly Dictionary<string, (string Speaker, string Text)> seen = new(StringComparer.Ordinal);
    private bool missingReported;
    private bool paneBefore;

    /// <summary>Whether any caption line was seen in this recording.</summary>
    public bool SawCaptions { get; private set; }

    /// <summary>Whether the caption pane itself was found, with or without lines in it.</summary>
    public bool SawPane { get; private set; }

    /// <summary>Raised once per recording when captions stayed away for <see cref="MissingAfter"/>, with the shape of what was visible.</summary>
    public event EventHandler<string>? CaptionsMissing;

    /// <returns>Whether the pane was there this time, which the caller uses to poll faster.</returns>
    public bool Poll(long elapsedMs, bool paused)
    {
        IReadOnlyList<CaptionSnapshotLine>? lines;
        try
        {
            lines = source.Read();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Teams closing its pane or restarting mid-read is ordinary; the
            // next poll looks again from the start.
            lines = null;
        }
        // Lines already on screen when the pane is found were said at some
        // unknown moment before, at the start of the recording or while the
        // pane was out of sight. Stamped with the time they were found they
        // would point at the wrong segments, so they only become the baseline.
        var baseline = lines is not null && !paneBefore;
        paneBefore = lines is not null;
        if (lines is not null) SawPane = true;
        // Paused means the person wanted that stretch out of the meeting, so
        // what was said in it is not kept here either.
        if (lines is not null && !paused)
        {
            foreach (var line in lines)
            {
                var speaker = line.Speaker.Trim();
                var text = line.Text.Trim();
                if (speaker.Length == 0 || text.Length == 0) continue;
                if (seen.TryGetValue(line.Line, out var before) && before == (speaker, text)) continue;
                seen[line.Line] = (speaker, text);
                if (baseline) continue;
                SawCaptions = true;
                write(new CaptionEvent(elapsedMs, line.Line, speaker, text));
            }
        }
        if (!SawCaptions && !missingReported && elapsedMs >= MissingAfter.TotalMilliseconds)
        {
            missingReported = true;
            string shape;
            try { shape = source.Describe(); }
            catch (Exception exception) when (exception is not OutOfMemoryException) { shape = "{}"; }
            CaptionsMissing?.Invoke(this, shape);
        }
        return lines is not null;
    }
}
