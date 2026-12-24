using Kritzel.Core.Captions;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class CaptionSpeakerTests
{
    private static CaptionEvent Seen(long ms, string line, string speaker, string text) => new(ms, line, speaker, text);

    private static TranscriptDocument Transcript(params TranscriptSegment[] segments) =>
        new("local", "parakeet", DateTimeOffset.UnixEpoch, segments);

    private static TranscriptSegment Them(long start, long end, string text, string label = "them") => new(start, end, text, label);

    private static TranscriptSegment Me(long start, long end, string text) => new(start, end, text, "me");

    private static CaptionNaming Apply(TranscriptDocument transcript, IEnumerable<CaptionEvent> captions,
        IReadOnlyList<Attendee>? attendees = null, IReadOnlyDictionary<string, string>? names = null, string? ownName = null) =>
        CaptionSpeakerNames.Apply(transcript, SpeakerTimeline.Build(captions), attendees ?? [], names ?? new Dictionary<string, string>(), ownName);

    [Fact]
    public void A_growing_and_corrected_caption_line_keeps_its_last_text_and_when_it_last_changed()
    {
        var timeline = SpeakerTimeline.Build(
        [
            Seen(1000, "7", "Anna Müller", "Hallo"),
            Seen(1500, "7", "Anna Müller", "Hallo zusammen"),
            Seen(2000, "7", "Anna Müller", "Hallo zusammen, schön das"),
            Seen(2600, "7", "Anna Müller", "Hallo zusammen, schön dass ihr da seid."),
            Seen(3100, "7", "Anna Müller", "Hallo zusammen, schön dass ihr da seid."),
        ]);

        var line = Assert.Single(timeline.Lines);
        Assert.Equal("Hallo zusammen, schön dass ihr da seid.", line.Text);
        Assert.Equal(1000, line.FirstSeenMs);
        Assert.Equal(2600, line.LastChangedMs);
    }

    [Fact]
    public void A_line_teams_renders_again_under_a_new_id_is_still_one_line()
    {
        var timeline = SpeakerTimeline.Build(
        [
            Seen(1000, "a", "Ben", "Der Zeitplan für Phase zwei"),
            Seen(2500, "b", "Ben", "Der Zeitplan für Phase zwei steht seit gestern"),
            Seen(9000, "c", "Anna", "Gut"),
        ]);

        Assert.Equal(2, timeline.Lines.Count);
        Assert.Equal("Der Zeitplan für Phase zwei steht seit gestern", timeline.Lines[0].Text);
        Assert.Equal((1000, 2500), (timeline.Lines[0].FirstSeenMs, timeline.Lines[0].LastChangedMs));
    }

    [Fact]
    public void The_caption_log_reads_back_what_it_wrote_and_skips_a_torn_last_line()
    {
        var text = CaptionLog.Format(Seen(1200, "4.2", "Jürgen „JJ“ Weiß", "Grüße\nan alle")) + "\n{\"ms\":13";

        var read = Assert.Single(CaptionLog.Parse(text));

        Assert.Equal(Seen(1200, "4.2", "Jürgen „JJ“ Weiß", "Grüße\nan alle"), read);
    }

    [Fact]
    public void Captions_that_trail_the_audio_name_the_segments_they_were_spoken_in()
    {
        // Captions appear about one and a half seconds after the words are said.
        var transcript = Transcript(
            Me(0, 1500, "Dann fangen wir an"),
            Them(2000, 4500, "Wir sollten zuerst das Budget prüfen"),
            Them(6000, 9000, "Der Zeitplan für Phase zwei steht bereits"));
        var captions = new[]
        {
            Seen(3500, "1", "Anna Müller", "Wir sollten zuerst"),
            Seen(6000, "1", "Anna Müller", "Wir sollten zuerst das Budget prüfen"),
            Seen(7500, "2", "Ben Schulz", "Der Zeitplan"),
            Seen(10500, "2", "Ben Schulz", "Der Zeitplan für Phase zwei steht bereits"),
        };

        var naming = Apply(transcript, captions);

        Assert.Equal(["me", "them A", "them B"], naming.Transcript.Segments.Select(segment => segment.Speaker));
        Assert.Equal("Anna Müller", naming.Names["them A"]);
        Assert.Equal("Ben Schulz", naming.Names["them B"]);
        Assert.Equal(transcript.Segments.Select(segment => segment.Text), naming.Transcript.Segments.Select(segment => segment.Text));
    }

    [Fact]
    public void A_late_caption_still_lands_on_its_segment_and_the_lag_is_measured_from_shared_words()
    {
        var transcript = Transcript(Them(0, 1000, "Projektstatus Freigabe"), Them(8000, 9500, "Rechnungsprüfung offen"));
        var captions = new[] { Seen(4000, "1", "Anna", "Projektstatus Freigabe"), Seen(12000, "2", "Ben", "Rechnungsprüfung offen") };

        var timeline = SpeakerTimeline.Build(captions);
        var lag = SpeakerAlignment.EstimateLag(
            transcript.Segments.Select(segment => new AlignmentSegment(segment.StartMs, segment.EndMs, segment.Text, segment.Speaker)).ToArray(), timeline);
        var naming = Apply(transcript, captions);

        Assert.InRange(lag, 2500, 3500);
        Assert.Equal(["Anna", "Ben"], naming.Transcript.Segments.Select(segment => naming.Names[segment.Speaker!]));
    }

    [Fact]
    public void Without_shared_words_the_usual_lag_is_assumed()
    {
        var timeline = SpeakerTimeline.Build([Seen(4000, "1", "Anna", "völlig anderes Thema")]);

        Assert.Equal(SpeakerAlignment.DefaultLagMs,
            SpeakerAlignment.EstimateLag([new AlignmentSegment(0, 1000, "Projektstatus Freigabe", "them")], timeline));
    }

    [Fact]
    public void When_two_talk_at_once_the_words_decide_who_said_the_segment()
    {
        var transcript = Transcript(Them(2000, 6000, "Der Zeitplan für Phase zwei steht bereits"));
        var captions = new[]
        {
            Seen(3000, "1", "Anna", "Moment kurz eine Frage"),
            Seen(7000, "1", "Anna", "Moment kurz eine Frage zum Budget"),
            Seen(3200, "2", "Ben", "Der Zeitplan für Phase"),
            Seen(7300, "2", "Ben", "Der Zeitplan für Phase zwei steht bereits"),
        };

        var naming = Apply(transcript, captions);

        Assert.Equal("Ben", naming.Names[naming.Transcript.Segments[0].Speaker!]);
    }

    [Fact]
    public void Overlapping_speech_is_split_at_the_words_when_word_times_exist()
    {
        AlignmentWord[] words =
        [
            new(0, 500, "Budget"), new(500, 1000, "prüfen"), new(1000, 1500, "bitte"), new(1500, 2000, "heute"),
            new(4000, 4500, "Zeitplan"), new(4500, 5000, "steht"), new(5000, 5500, "morgen"), new(5500, 6000, "fest"),
        ];
        var segment = new AlignmentSegment(0, 6000, "Budget prüfen bitte heute Zeitplan steht morgen fest", "them", words);
        var timeline = SpeakerTimeline.Build(
        [
            Seen(1500, "1", "Anna", "Budget prüfen"),
            Seen(3000, "1", "Anna", "Budget prüfen bitte heute"),
            Seen(4500, "2", "Ben", "Zeitplan steht"),
            Seen(7500, "2", "Ben", "Zeitplan steht morgen fest"),
        ]);

        var result = SpeakerAlignment.Align([segment], timeline, CaptionSpeakerNames.IsCallSide);

        Assert.Equal(["Anna", "Ben"], result.Segments.Select(part => part.CaptionSpeaker));
        Assert.Equal("Budget prüfen bitte heute", result.Segments[0].Text);
        Assert.Equal((4000L, 6000L), (result.Segments[1].StartMs, result.Segments[1].EndMs));
    }

    [Fact]
    public void Two_speakers_and_no_telling_words_leave_the_segment_unnamed()
    {
        var transcript = Transcript(Them(2000, 6000, "Das sehe ich ganz genauso wie besprochen"));
        var captions = new[]
        {
            Seen(3000, "1", "Anna", "Kaffee"),
            Seen(7000, "1", "Anna", "Kaffee holen gleich"),
            Seen(3200, "2", "Ben", "Kamera geht"),
            Seen(7300, "2", "Ben", "Kamera geht wieder"),
        };

        var naming = Apply(transcript, captions);

        Assert.False(naming.Changed);
        Assert.Equal("them", naming.Transcript.Segments[0].Speaker);
    }

    [Fact]
    public void Segments_far_from_any_caption_stay_gegenseite_while_the_others_are_named()
    {
        var transcript = Transcript(
            Them(2000, 4500, "Wir sollten zuerst das Budget prüfen"),
            Them(60_000, 63_000, "Und noch etwas ganz anderes zum Schluss"));
        var naming = Apply(transcript,
            [Seen(3500, "1", "Anna", "Wir sollten zuerst"), Seen(6000, "1", "Anna", "Wir sollten zuerst das Budget prüfen")]);

        Assert.Equal(["them A", "them"], naming.Transcript.Segments.Select(segment => segment.Speaker));
    }

    [Fact]
    public void The_person_recording_is_never_put_on_the_call_side()
    {
        var transcript = Transcript(
            Me(2000, 6000, "Ich stelle kurz die Agenda vor"),
            Them(2500, 6000, "Bitte auch die Kosten zeigen"));
        var captions = new[]
        {
            Seen(3000, "1", "Maria Muster", "Ich stelle kurz"),
            Seen(7000, "1", "Maria Muster", "Ich stelle kurz die Agenda vor"),
            Seen(3800, "2", "Ben", "Bitte auch"),
            Seen(7200, "2", "Ben", "Bitte auch die Kosten zeigen"),
        };

        var naming = Apply(transcript, captions, ownName: "Maria Muster");

        Assert.Equal(["me", "them A"], naming.Transcript.Segments.Select(segment => segment.Speaker));
        Assert.Equal("Ben", naming.Names["them A"]);
        Assert.DoesNotContain("Maria Muster", naming.Names.Values);
    }

    [Fact]
    public void New_labels_skip_letters_the_session_already_uses_or_named()
    {
        var transcript = Transcript(Them(2000, 4500, "Wir sollten zuerst das Budget prüfen", "them A"));
        var naming = Apply(transcript,
            [Seen(3500, "1", "Anna", "Wir sollten zuerst"), Seen(6000, "1", "Anna", "Wir sollten zuerst das Budget prüfen")],
            names: new Dictionary<string, string> { ["them B"] = "Typed by hand" });

        Assert.Equal("them C", naming.Transcript.Segments[0].Speaker);
    }

    private static readonly string[] Topics = ["Budget", "Zeitplan", "Vertrag", "Lieferung", "Schulung", "Abnahme", "Rechnung", "Prototyp", "Workshop", "Testlauf", "Hosting", "Support"];

    /// <summary>Lines of three seconds, ten apart, each by one voice; the captions give each to somebody or, with null, miss it.</summary>
    private static CaptionNaming Voices(IReadOnlyDictionary<string, string>? names, params (string Voice, string? Caption)[] lines) => Voices(null, names, lines);

    private static CaptionNaming Voices(bool? told, IReadOnlyDictionary<string, string>? names, params (string Voice, string? Caption)[] lines) => Apply(
        Transcript(lines.Select((line, index) => Them(index * 10_000, index * 10_000 + 3_000, $"Thema {Topics[index]} besprechen wir ausführlich", line.Voice)).ToArray()) with { VoicesTold = told },
        lines.Select((line, index) => (line.Caption, Index: index)).Where(line => line.Caption is not null).SelectMany(line => new[]
        {
            Seen(line.Index * 10_000 + 1_500, line.Index.ToString(), line.Caption!, $"Thema {Topics[line.Index]}"),
            Seen(line.Index * 10_000 + 4_500, line.Index.ToString(), line.Caption!, $"Thema {Topics[line.Index]} besprechen wir ausführlich"),
        }),
        names: names);

    private static IEnumerable<string?> Labels(CaptionNaming naming) => naming.Transcript.Segments.Select(segment => segment.Speaker);

    [Fact]
    public void A_voice_the_captions_give_to_one_person_is_that_person_throughout()
    {
        // Nine lines are Anna's and one is Ben's; the captions missed one.
        var naming = Voices(null, [.. Enumerable.Repeat(("them A", (string?)"Anna"), 9), ("them A", "Ben"), ("them A", null)]);

        Assert.Equal([.. Enumerable.Repeat("them A", 9), "them B", "them A"], Labels(naming));
        Assert.Equal(new Dictionary<string, string> { ["them A"] = "Anna", ["them B"] = "Ben" }, naming.Names);
    }

    [Fact]
    public void A_voice_the_captions_share_out_between_two_people_is_named_line_by_line()
    {
        var naming = Voices(null, ("them A", "Anna"), ("them A", "Ben"), ("them A", "Anna"), ("them A", "Ben"), ("them A", null), ("them B", null));

        Assert.Equal(["them C", "them D", "them C", "them D", "them A", "them B"], Labels(naming));
        Assert.Equal(new Dictionary<string, string> { ["them C"] = "Anna", ["them D"] = "Ben" }, naming.Names);
    }

    [Fact]
    public void A_voice_without_captions_keeps_its_label_and_a_few_seconds_prove_nothing()
    {
        // Three lines are nine seconds, and the rule asks for ten.
        var naming = Voices(null, ("them A", null), ("them B", "Ben"), ("them B", "Ben"), ("them B", "Ben"), ("them B", null), ("them A", null));

        Assert.Equal(["them A", "them C", "them C", "them C", "them B", "them A"], Labels(naming));
        Assert.Equal("Ben", Assert.Single(naming.Names).Value);
    }

    [Fact]
    public void Two_voices_the_captions_give_to_the_same_person_become_one_label()
    {
        var naming = Voices(null,
            ("them A", "Anna"), ("them B", "Anna"), ("them A", "Anna"), ("them B", "Anna"), ("them A", "Anna"), ("them B", "Anna"),
            ("them A", "Anna"), ("them B", "Anna"), ("them A", null), ("them B", null), ("them C", null));

        Assert.Equal([.. Enumerable.Repeat("them A", 10), "them C"], Labels(naming));
        Assert.Equal(new Dictionary<string, string> { ["them A"] = "Anna" }, naming.Names);
    }

    [Fact]
    public void A_name_somebody_typed_for_a_voice_outlasts_the_captions()
    {
        var typed = new Dictionary<string, string> { ["them A"] = "Typed by hand" };
        var naming = Voices(typed, ("them A", "Anna"), ("them A", "Anna"), ("them A", "Anna"), ("them A", "Anna"), ("them A", null));

        Assert.All(Labels(naming), label => Assert.Equal("them A", label));
        Assert.Empty(naming.Names);

        // What is clearly somebody else's still goes to them.
        naming = Voices(typed, [.. Enumerable.Repeat(("them A", (string?)"Anna"), 9), ("them A", "Ben")]);
        Assert.Equal([.. Enumerable.Repeat("them A", 9), "them B"], Labels(naming));
        Assert.Equal(new Dictionary<string, string> { ["them B"] = "Ben" }, naming.Names);
    }

    [Fact]
    public void A_call_side_nobody_told_apart_is_no_voice()
    {
        var naming = Voices(null, [.. Enumerable.Repeat(("them", (string?)"Anna"), 9), ("them", null)]);

        Assert.Equal([.. Enumerable.Repeat("them A", 9), "them"], Labels(naming));

        // Nor one that could not be told apart.
        Assert.Equal(Labels(naming), Labels(Voices(false, null, [.. Enumerable.Repeat(("them", (string?)"Anna"), 9), ("them", null)])));
    }

    [Fact]
    public void The_only_voice_that_was_heard_on_a_call_is_one_person_with_all_its_lines()
    {
        var naming = Voices(true, null, [.. Enumerable.Repeat(("them", (string?)"Anna"), 9), ("them", null)]);

        Assert.All(Labels(naming), label => Assert.Equal("them", label));
        Assert.Equal(new Dictionary<string, string> { ["them"] = "Anna" }, naming.Names);
    }

    [Fact]
    public void No_captions_change_nothing()
    {
        var transcript = Transcript(Them(0, 1000, "Hallo"));

        var naming = Apply(transcript, []);

        Assert.False(naming.Changed);
        Assert.Same(transcript, naming.Transcript);
    }

    [Fact]
    public void A_caption_name_takes_the_invitations_spelling_when_exactly_one_attendee_fits()
    {
        Attendee[] attendees =
        [
            new("Anna Müller", "anna.mueller@example.com"),
            new("Benjamin Schulz-Koch", "b.schulz@example.com"),
            new("Anna Becker", "anna.becker@example.com"),
        ];

        Assert.Equal("Anna Müller", AttendeeNames.Spell("Müller, Anna (Gast)", attendees));
        Assert.Equal("Anna Müller", AttendeeNames.Spell("Anna Mueller", attendees));
        Assert.Equal("Benjamin Schulz-Koch", AttendeeNames.Spell("Benjamin Schulz Koch [Extern]", attendees));
        // A first name alone fits two people and so stays as Teams wrote it.
        Assert.Equal("Anna", AttendeeNames.Spell("Anna", attendees));
        Assert.Equal("Carla Neu", AttendeeNames.Spell("Neu, Carla (External)", attendees));
    }

    [Fact]
    public void Attendees_are_read_bare_or_under_a_key_and_bad_files_are_no_attendees()
    {
        Assert.Equal(2, AttendeeNames.Parse("""[{"name":"Anna Müller","email":"a@x.de","role":"required"},{"name":"","email":"b@x.de"}]""").Count);
        Assert.Single(AttendeeNames.Parse("""{"attendees":[{"name":"Ben","email":null,"role":"organizer"}]}"""));
        Assert.Empty(AttendeeNames.Parse("not json"));
    }

    [Fact]
    public void Attendee_spelling_reaches_the_names_the_transcript_shows()
    {
        var transcript = Transcript(Them(2000, 4500, "Wir sollten zuerst das Budget prüfen"));
        var naming = Apply(transcript,
            [Seen(3500, "1", "Müller, Anna (Gast)", "Wir sollten zuerst"), Seen(6000, "1", "Müller, Anna (Gast)", "Wir sollten zuerst das Budget prüfen")],
            attendees: [new Attendee("Anna Müller", "anna.mueller@example.com")]);

        Assert.Equal("Anna Müller", naming.Names["them A"]);
    }

    private sealed class FakeCaptionSource : ICaptionSource
    {
        public Queue<Func<IReadOnlyList<CaptionSnapshotLine>?>> Screens { get; } = new();
        public int Described { get; private set; }

        public IReadOnlyList<CaptionSnapshotLine>? Read() => Screens.Count > 0 ? Screens.Dequeue()() : null;

        public string Describe()
        {
            Described++;
            return """{"windows":[]}""";
        }
    }

    [Fact]
    public void The_recorder_writes_a_line_when_it_is_new_or_changed_and_nothing_while_paused()
    {
        var source = new FakeCaptionSource();
        var written = new List<CaptionEvent>();
        var recorder = new CaptionRecorder(source, written.Add);
        source.Screens.Enqueue(() => []);
        source.Screens.Enqueue(() => [new("1", "Anna", "Hallo")]);
        source.Screens.Enqueue(() => [new("1", "Anna", "Hallo")]);
        source.Screens.Enqueue(() => [new("1", "Anna", "Hallo zusammen"), new("2", "Ben", "Hi")]);
        source.Screens.Enqueue(() => throw new InvalidOperationException("Teams went away"));
        source.Screens.Enqueue(() => []);
        source.Screens.Enqueue(() => [new("3", "Ben", "Das bleibt privat")]);
        source.Screens.Enqueue(() => [new("4", "", "ohne Sprecher")]);

        recorder.Poll(500, paused: false);
        recorder.Poll(1000, paused: false);
        recorder.Poll(1500, paused: false);
        recorder.Poll(2000, paused: false);
        Assert.False(recorder.Poll(2500, paused: false));
        recorder.Poll(2700, paused: false);
        recorder.Poll(3000, paused: true);
        recorder.Poll(3500, paused: false);

        Assert.Equal(
            [Seen(1000, "1", "Anna", "Hallo"), Seen(2000, "1", "Anna", "Hallo zusammen"), Seen(2000, "2", "Ben", "Hi")],
            written);
    }

    [Fact]
    public void Lines_already_on_screen_when_the_pane_is_found_are_not_given_the_time_they_were_found()
    {
        var source = new FakeCaptionSource();
        var written = new List<CaptionEvent>();
        var recorder = new CaptionRecorder(source, written.Add);
        source.Screens.Enqueue(() => null);
        source.Screens.Enqueue(() => [new("1", "Anna", "Gesagt bevor die Aufnahme lief")]);
        source.Screens.Enqueue(() => [new("1", "Anna", "Gesagt bevor die Aufnahme lief"), new("2", "Ben", "Neu")]);

        recorder.Poll(1000, false);
        recorder.Poll(3000, false);
        recorder.Poll(3500, false);

        Assert.Equal([Seen(3500, "2", "Ben", "Neu")], written);
    }

    [Fact]
    public void The_recorder_says_once_that_captions_stayed_away_and_describes_what_it_saw()
    {
        var source = new FakeCaptionSource();
        var recorder = new CaptionRecorder(source, _ => { });
        var told = new List<string>();
        recorder.CaptionsMissing += (_, shape) => told.Add(shape);

        recorder.Poll(10_000, false);
        recorder.Poll((long)CaptionRecorder.MissingAfter.TotalMilliseconds, false);
        recorder.Poll((long)CaptionRecorder.MissingAfter.TotalMilliseconds + 60_000, false);

        Assert.Equal(["""{"windows":[]}"""], told);
        Assert.Equal(1, source.Described);
        Assert.False(recorder.SawPane);
    }

    [Fact]
    public void A_recording_with_captions_never_says_they_are_missing()
    {
        var source = new FakeCaptionSource();
        var recorder = new CaptionRecorder(source, _ => { });
        var told = 0;
        recorder.CaptionsMissing += (_, _) => told++;
        source.Screens.Enqueue(() => []);
        source.Screens.Enqueue(() => [new("1", "Anna", "Hallo")]);

        recorder.Poll(500, false);
        recorder.Poll(1000, false);
        recorder.Poll(200_000, false);

        Assert.Equal(0, told);
        Assert.True(recorder.SawCaptions);
    }
}
