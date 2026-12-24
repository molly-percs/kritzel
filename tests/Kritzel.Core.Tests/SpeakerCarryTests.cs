using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class SpeakerCarryTests
{
    private static readonly Dictionary<string, string> Names = new() { ["me"] = "Sam", ["them A"] = "Anna", ["them B"] = "Ben" };

    private static TranscriptDocument Told(bool? voices, params string[] labels) =>
        new("local", "parakeet", DateTimeOffset.UnixEpoch, labels.Select((label, index) => new TranscriptSegment(index * 1_000, index * 1_000 + 900, "word", label)).ToArray()) { VoicesTold = voices };

    [Fact]
    public void Names_stay_while_a_side_has_as_many_voices_as_before() =>
        Assert.Equal(Names, SpeakerLabels.Carry(Names, Told(true, "me", "them A", "them B"), Told(true, "them A", "me", "them B")));

    [Fact]
    public void A_lettered_name_does_not_follow_into_another_number_of_voices()
    {
        Assert.Equal(new Dictionary<string, string> { ["me"] = "Sam" },
            SpeakerLabels.Carry(Names, Told(true, "me", "them A", "them B"), Told(true, "me", "them A", "them B", "them C")));
        // The other side keeps its own.
        Assert.Equal(Names, SpeakerLabels.Carry(Names, Told(true, "me", "them A", "them B"), Told(true, "me A", "me B", "them A", "them B")));
    }

    [Fact]
    public void Without_voices_told_apart_here_everything_is_as_it_was()
    {
        Assert.Same(Names, SpeakerLabels.Carry(Names, Told(null, "me", "them A", "them B"), Told(null, "me", "them A")));
        Assert.Same(Names, SpeakerLabels.Carry(Names, null, Told(true, "me")));
    }
}
