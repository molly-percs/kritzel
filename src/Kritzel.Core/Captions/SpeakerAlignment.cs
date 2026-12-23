namespace Kritzel.Core.Captions;

public sealed record AlignmentWord(long StartMs, long EndMs, string Text);

/// <summary>A transcript segment as alignment sees it; <see cref="Words"/> only where the engine kept word times.</summary>
public sealed record AlignmentSegment(long StartMs, long EndMs, string Text, string? Speaker, IReadOnlyList<AlignmentWord>? Words = null);

/// <summary>
/// A segment, or part of one, with the caption speaker it was put to. Null
/// means no speaker was clear enough, and the segment keeps its old label.
/// </summary>
public sealed record AlignedSegment(long StartMs, long EndMs, string Text, string? Speaker, string? CaptionSpeaker, int SourceIndex);

public sealed record AlignmentResult(IReadOnlyList<AlignedSegment> Segments, long LagMs, IReadOnlySet<string> OwnCaptionNames)
{
    public int Named => Segments.Count(segment => segment.CaptionSpeaker is not null);
}

/// <summary>
/// Puts Teams caption speakers onto the call side of a transcript. The text
/// stays the transcript's own; captions only say who was talking. Time comes
/// first, because Teams knows who held the floor; the words decide when two
/// people overlap, and because captions trail the audio by a second or three
/// every comparison is made against captions shifted back by a lag that is
/// measured on the recording itself. Where neither settles it the segment
/// keeps its label: a wrong name in the minutes does more harm than none.
/// </summary>
public static class SpeakerAlignment
{
    /// <summary>The lag assumed when no caption shares a word with the transcript.</summary>
    public const long DefaultLagMs = 1500;

    private const long MaxLagMs = 5000;
    private const long LagStepMs = 250;
    /// <summary>Slack around a caption line's lag-corrected span, for the jitter of polling and rendering.</summary>
    private const long PadMs = 1000;
    /// <summary>How far beyond a segment captions are searched for its words.</summary>
    private const long TextWindowMs = 2500;

    public static AlignmentResult Align(
        IReadOnlyList<AlignmentSegment> segments,
        SpeakerTimeline timeline,
        Func<string?, bool> isCallSide,
        string? ownName = null)
    {
        var unchanged = segments.Select((segment, index) =>
            new AlignedSegment(segment.StartMs, segment.EndMs, segment.Text, segment.Speaker, null, index)).ToArray();
        if (timeline.Lines.Count == 0) return new AlignmentResult(unchanged, DefaultLagMs, new HashSet<string>());

        var lag = EstimateLag(segments, timeline);
        var own = OwnSpeakers(segments, timeline, isCallSide, lag, ownName);
        var lines = timeline.Lines.Where(line => !own.Contains(line.Speaker)).ToArray();
        var aligned = new List<AlignedSegment>();
        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            if (!isCallSide(segment.Speaker) || lines.Length == 0)
            {
                aligned.Add(unchanged[index]);
                continue;
            }
            var end = Math.Max(segment.EndMs, segment.StartMs + 500);
            var tokens = Tokens.Of(segment.Text);
            var scores = Score(lines, segment.StartMs, end, tokens, lag);
            var speaker = Decide(scores, tokens.Count);
            if (speaker is null && segment.Words is { Count: > 1 } words && scores.Count(score => score.Time > 0) > 1
                && SplitByWords(lines, segment, words, lag, index) is { } parts)
            {
                aligned.AddRange(parts);
                continue;
            }
            aligned.Add(unchanged[index] with { CaptionSpeaker = speaker });
        }
        return new AlignmentResult(aligned, lag, own);
    }

    private sealed record SpeakerScore(string Speaker, double Time, double Text, int Matched);

    /// <summary>
    /// The shift that lines the most caption words up with the transcript's.
    /// A tie goes to the shift nearest the usual lag, so a recording whose
    /// captions match everywhere alike is not pushed to an extreme.
    /// </summary>
    public static long EstimateLag(IReadOnlyList<AlignmentSegment> segments, SpeakerTimeline timeline)
    {
        var tokens = segments.Select(segment => Tokens.Of(segment.Text)).ToArray();
        var lineTokens = timeline.Lines.Select(line => Tokens.Of(line.Text)).ToArray();
        var best = DefaultLagMs;
        var bestScore = 0;
        for (var lag = 0L; lag <= MaxLagMs; lag += LagStepMs)
        {
            var score = 0;
            for (var index = 0; index < segments.Count; index++)
            {
                if (tokens[index].Count == 0) continue;
                var heard = new HashSet<string>(StringComparer.Ordinal);
                for (var line = 0; line < timeline.Lines.Count; line++)
                {
                    var (from, to) = Span(timeline.Lines[line], lag, PadMs / 2);
                    if (from <= Math.Max(segments[index].EndMs, segments[index].StartMs + 500) && to >= segments[index].StartMs)
                        heard.UnionWith(lineTokens[line]);
                }
                score += tokens[index].Count(heard.Contains);
            }
            if (score > bestScore || score == bestScore && score > 0 && Math.Abs(lag - DefaultLagMs) < Math.Abs(best - DefaultLagMs))
            {
                best = lag;
                bestScore = score;
            }
        }
        return best;
    }

    /// <summary>
    /// Teams captions the person recording too. Their lines belong to the
    /// microphone track, which is already theirs; left among the candidates they
    /// would claim call-side segments whenever both talked at once. They are
    /// known by name where it is given, else by matching the microphone side
    /// clearly better than the call side.
    /// </summary>
    private static HashSet<string> OwnSpeakers(IReadOnlyList<AlignmentSegment> segments, SpeakerTimeline timeline,
        Func<string?, bool> isCallSide, long lag, string? ownName)
    {
        var own = new HashSet<string>(StringComparer.Ordinal);
        foreach (var speaker in timeline.Speakers)
        {
            if (ownName is not null && AttendeeNames.SamePerson(speaker, ownName))
            {
                own.Add(speaker);
                continue;
            }
            var lines = timeline.Lines.Where(line => line.Speaker == speaker).ToArray();
            int mine = 0, theirs = 0;
            foreach (var segment in segments.Where(segment => segment.Speaker is not null))
            {
                var tokens = Tokens.Of(segment.Text);
                var matched = Score(lines, segment.StartMs, Math.Max(segment.EndMs, segment.StartMs + 500), tokens, lag)
                    .Sum(score => score.Matched);
                if (isCallSide(segment.Speaker)) theirs += matched;
                else mine += matched;
            }
            if (mine >= 4 && mine >= 2 * theirs) own.Add(speaker);
        }
        return own;
    }

    private static List<SpeakerScore> Score(IReadOnlyList<CaptionLine> lines, long start, long end, IReadOnlySet<string> tokens, long lag)
    {
        var duration = Math.Max(1, end - start);
        var scores = new List<SpeakerScore>();
        foreach (var group in lines.GroupBy(line => line.Speaker, StringComparer.Ordinal))
        {
            var covered = Covered(group.Select(line => Span(line, lag, PadMs)), start, end);
            var heard = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in group)
            {
                var (from, to) = Span(line, lag, PadMs);
                if (from <= end + TextWindowMs && to >= start - TextWindowMs) heard.UnionWith(Tokens.Of(line.Text));
            }
            var matched = tokens.Count(heard.Contains);
            var time = (double)covered / duration;
            if (time > 0 || matched > 0)
                scores.Add(new SpeakerScore(group.Key, time, tokens.Count == 0 ? 0 : (double)matched / tokens.Count, matched));
        }
        return scores;
    }

    /// <summary>
    /// The decision for one segment. A long segment needs its words in one
    /// speaker's captions clearly more than in anyone else's, or the floor to
    /// itself with nobody else's words in it; a short one, too short for its
    /// words to prove much, needs to sit alone inside one speaker's captions.
    /// </summary>
    private static string? Decide(IReadOnlyList<SpeakerScore> scores, int tokenCount)
    {
        if (scores.Count == 0) return null;
        var byText = scores.OrderByDescending(score => score.Text).ThenByDescending(score => score.Time).ToArray();
        var best = byText[0];
        var second = byText.Length > 1 ? byText[1].Text : 0;
        var onFloor = scores.Where(score => score.Time >= 0.2).ToArray();
        if (tokenCount >= 3)
        {
            if (best.Text >= 0.34 && best.Text - second >= 0.2) return best.Speaker;
            if (onFloor.Length == 1 && onFloor[0].Time >= 0.6
                && scores.All(score => score.Speaker == onFloor[0].Speaker || score.Text < 0.15))
                return onFloor[0].Speaker;
            return null;
        }
        if (onFloor.Length == 1 && onFloor[0].Time >= 0.5 && scores.All(score => score.Speaker == onFloor[0].Speaker || score.Matched == 0))
            return onFloor[0].Speaker;
        if (tokenCount > 0 && best.Text >= 0.5 && best.Time > 0 && second == 0) return best.Speaker;
        return null;
    }

    /// <summary>
    /// Two people inside one segment: each word goes to whoever had the floor
    /// at that word, or, while both had it, to whoever's captions hold that
    /// word. The split is kept only when most words were placed that way; the
    /// rest take their neighbour's speaker, and a one-word run is folded into
    /// the run before it, because a turn of one word is likelier a stray match.
    /// </summary>
    private static IReadOnlyList<AlignedSegment>? SplitByWords(IReadOnlyList<CaptionLine> lines, AlignmentSegment segment,
        IReadOnlyList<AlignmentWord> words, long lag, int index)
    {
        var speakers = new string?[words.Count];
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            var end = Math.Max(word.EndMs, word.StartMs + 200);
            var scores = Score(lines, word.StartMs, end, Tokens.Of(word.Text), lag);
            var floor = scores.Where(score => score.Time > 0).ToArray();
            if (floor.Length == 1) speakers[i] = floor[0].Speaker;
            else if (floor.Count(score => score.Matched > 0) == 1) speakers[i] = floor.First(score => score.Matched > 0).Speaker;
        }
        if (speakers.Count(speaker => speaker is not null) < words.Count * 0.6) return null;
        for (var i = 1; i < words.Count; i++) speakers[i] ??= speakers[i - 1];
        for (var i = words.Count - 2; i >= 0; i--) speakers[i] ??= speakers[i + 1];

        var runs = new List<(string Speaker, int From, int To)>();
        for (var i = 0; i < words.Count; i++)
        {
            if (runs.Count > 0 && runs[^1].Speaker == speakers[i]) runs[^1] = runs[^1] with { To = i };
            else runs.Add((speakers[i]!, i, i));
        }
        for (var r = runs.Count - 1; r >= 0 && runs.Count > 1; r--)
        {
            if (runs[r].To > runs[r].From) continue;
            var into = r > 0 ? r - 1 : r + 1;
            runs[into] = (runs[into].Speaker, Math.Min(runs[into].From, runs[r].From), Math.Max(runs[into].To, runs[r].To));
            runs.RemoveAt(r);
        }
        for (var r = runs.Count - 1; r > 0; r--)
            if (runs[r].Speaker == runs[r - 1].Speaker)
            {
                runs[r - 1] = runs[r - 1] with { To = runs[r].To };
                runs.RemoveAt(r);
            }
        return runs.Select(run => new AlignedSegment(
            words[run.From].StartMs,
            words[run.To].EndMs,
            string.Join(" ", words.Skip(run.From).Take(run.To - run.From + 1).Select(word => word.Text.Trim())),
            segment.Speaker,
            run.Speaker,
            index)).ToArray();
    }

    /// <summary>When a caption line was most likely spoken: its screen time moved back by the lag, padded.</summary>
    private static (long From, long To) Span(CaptionLine line, long lag, long pad) =>
        (line.FirstSeenMs - lag - pad, Math.Max(line.LastChangedMs, line.FirstSeenMs) - lag + pad);

    private static long Covered(IEnumerable<(long From, long To)> spans, long start, long end)
    {
        long covered = 0, reached = start;
        foreach (var (from, to) in spans.OrderBy(span => span.From))
        {
            var left = Math.Max(from, reached);
            var right = Math.Min(to, end);
            if (right > left)
            {
                covered += right - left;
                reached = right;
            }
        }
        return covered;
    }
}
