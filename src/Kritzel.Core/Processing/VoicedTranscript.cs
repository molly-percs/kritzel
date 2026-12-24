namespace Kritzel.Core.Processing;

/// <summary>What was recognised on one side of a recording, and which voices were heard there.</summary>
/// <param name="Side"><see cref="SpeakerLabels.Me"/>, <see cref="SpeakerLabels.Them"/>, or empty for a file without sides.</param>
/// <param name="Turns">Null when nobody listened for voices. Timed like the words, from the start of the track.</param>
/// <param name="OffsetMs">How much later than the recording the track begins.</param>
public sealed record SideWords(string Side, IReadOnlyList<TimedWord> Words, IReadOnlyList<VoiceTurn>? Turns, int OffsetMs);

/// <summary>
/// The lines of a transcript made on this computer, from the words and the
/// voices of both sides. Without voices they are the lines kritzel always wrote.
/// </summary>
public static class VoicedTranscript
{
    /// <remarks>
    /// The echo goes before the letters are given out: what the microphone
    /// picked up of the call would otherwise be a second person in the room.
    /// </remarks>
    public static IReadOnlyList<TranscriptSegment> Build(SideWords microphone, SideWords call, VoiceRules rules)
    {
        var theirs = Lines(call, VoiceTurns.PerWord(call.Words, call.Turns, rules));
        var voices = VoiceTurns.PerWord(microphone.Words, microphone.Turns, rules);
        var mine = Lines(microphone, voices);
        var heard = WithoutEcho(mine, theirs);
        if (voices is not null && voices.Distinct().Count() > 1)
        {
            var left = heard.ToHashSet<TranscriptSegment>(ReferenceEqualityComparer.Instance);
            var own = mine.Where(line => left.Contains(line.Segment)).ToArray();
            if (!SeveralInTheRoom(own, rules))
            {
                // One person after all, so the lines are cut anew as if nobody had
                // listened for voices. The echo that was found stays out.
                var words = own.SelectMany(line => microphone.Words.Skip(line.From).Take(line.To - line.From)).ToArray();
                heard = WithoutEcho(Lines(microphone with { Words = words }, null), theirs);
            }
        }
        return SpeakerLabels.Assign(heard);
    }

    /// <summary>A line, and the words it is made of: from the first up to, not including, the last.</summary>
    private readonly record struct Line(TranscriptSegment Segment, int From, int To);

    private static IReadOnlyList<Line> Lines(SideWords side, IReadOnlyList<int>? voices) =>
        TimedWords.Lines(side.Words, voices is null ? null : (one, other) => voices[one] != voices[other]).Select(line =>
        {
            var segment = TimedWords.Segment(side.Words, line.From, line.To, SpeakerLabels.Raw(side.Side, voices?[line.From].ToString()));
            return new Line(segment with { StartMs = segment.StartMs + side.OffsetMs, EndMs = segment.EndMs + side.OffsetMs }, line.From, line.To);
        }).ToArray();

    private static IReadOnlyList<TranscriptSegment> WithoutEcho(IReadOnlyList<Line> mine, IReadOnlyList<Line> theirs) =>
        TranscriptEchoFilter.Filter(mine.Concat(theirs).Select(line => line.Segment).OrderBy(segment => segment.StartMs).ToArray());

    private static bool SeveralInTheRoom(IReadOnlyList<Line> mine, VoiceRules rules)
    {
        var times = mine.GroupBy(line => line.Segment.Speaker, line => line.Segment.EndMs - line.Segment.StartMs)
            .Select(voice => voice.Sum()).OrderDescending().ToArray();
        return times.Length > 1 && times[1] >= rules.RoomMs && times[1] >= times.Sum() * rules.RoomShare;
    }
}
