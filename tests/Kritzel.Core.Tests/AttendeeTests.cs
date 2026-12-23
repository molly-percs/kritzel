using Kritzel.Core.Calendar;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class AttendeeTests
{
    private static CalendarRecipient Required(string? display, string? address = null, string? first = null, string? last = null, bool resource = false) =>
        new(AttendeeRole.Required, display, address, first, last, resource);

    [Theory]
    [InlineData("Yildiz, Deniz", "Deniz Yildiz")]
    [InlineData("Yildiz, Deniz (Extern)", "Deniz Yildiz")]
    [InlineData("Yildiz, Deniz (EXT)", "Deniz Yildiz")]
    [InlineData("Yildiz, Deniz EXT", "Deniz Yildiz")]
    [InlineData("Deniz Yildiz.EXT", "Deniz Yildiz")]
    [InlineData("Deniz Yildiz [ACME GmbH]", "Deniz Yildiz")]
    [InlineData("Deniz Yildiz - ACME GmbH", "Deniz Yildiz")]
    [InlineData("MUSTERMANN, Max", "Max Mustermann")]
    [InlineData("hans-peter müller", "Hans-Peter Müller")]
    [InlineData("Ursula von der Leyen", "Ursula von der Leyen")]
    [InlineData("Ian McLean", "Ian McLean")]
    public void Display_names_read_as_first_name_then_last_name(string raw, string expected) =>
        Assert.Equal(expected, AttendeeNames.Normalize(raw));

    [Theory]
    [InlineData("deniz.yildiz@example.com")]
    [InlineData("R 3.12 (12 Plätze)")]
    [InlineData("A, B, C")]
    [InlineData("")]
    public void What_is_no_name_gives_none(string raw) => Assert.Null(AttendeeNames.Normalize(raw));

    [Theory]
    [InlineData("deniz.yildiz@example.com", "Deniz Yildiz")]
    [InlineData("deniz_yildiz@example.com", "Deniz Yildiz")]
    [InlineData("deniz-yildiz@example.com", "Deniz Yildiz")]
    [InlineData("deniz.yildiz.ext@example.com", "Deniz Yildiz")]
    [InlineData("deniz.yildiz-ext@example.com", "Deniz Yildiz")]
    [InlineData("ext.deniz.yildiz@example.com", "Deniz Yildiz")]
    [InlineData("deniz.yildiz2@example.com", "Deniz Yildiz")]
    [InlineData("max.mueller@example.com", "Max Mueller")]
    [InlineData("hans-peter.mueller@example.com", "Hans-Peter Mueller")]
    [InlineData("max.j.mustermann+tag@example.com", "Max Mustermann")]
    public void Addresses_give_names_when_they_clearly_hold_one(string address, string expected) =>
        Assert.Equal(expected, AttendeeNames.FromEmail(address));

    [Theory]
    [InlineData("info@example.com")]
    [InlineData("dyildiz@example.com")]
    [InlineData("d.yildiz@example.com")]
    [InlineData("team.sales@example.com")]
    [InlineData("12345@example.com")]
    public void Addresses_of_one_word_initials_or_teams_give_no_name(string address) =>
        Assert.Null(AttendeeNames.FromEmail(address));

    [Fact]
    public void Exchange_names_win_over_the_display_name_and_the_address()
    {
        var person = AttendeeNames.Person(Required("Yildiz, D. (IT)", "deniz.yildiz@example.com", "Deniz", "Yıldız"));

        Assert.Equal(new Attendee("Deniz Yıldız", "deniz.yildiz@example.com", AttendeeRole.Required), person);
    }

    [Fact]
    public void Rooms_and_resources_are_left_out()
    {
        var people = AttendeeNames.Clean([
            Required("Besprechungsraum 3.OG", "raum3@example.com"),
            Required("Meeting Room Berlin", "room.berlin@example.com"),
            Required("Konferenz 1"),
            Required("Anna Schmidt", "anna.schmidt@example.com", resource: true),
            Required("Lena Bauer", "lena.bauer@example.com"),
            Required("Saalfeld, Tom", "tom.saalfeld@example.com"),
            Required("Broom, Ella"),
        ]);

        Assert.Equal(["Lena Bauer", "Tom Saalfeld", "Ella Broom"], people.Select(person => person.Name));
    }

    [Fact]
    public void Each_person_is_listed_once_with_the_strongest_role_and_the_exchange_spelling()
    {
        var people = AttendeeNames.Clean([
            Required(null, "max.mueller.ext@partner.example"),
            Required("Mustermann, Max", "MAX.MUSTERMANN@example.com"),
            new CalendarRecipient(AttendeeRole.Organizer, "Max Mustermann", "max.mustermann@example.com"),
            new CalendarRecipient(AttendeeRole.Optional, "Müller, Max (EXT)", "max.mueller@example.com", "Max", "Müller"),
            Required("max.mueller@example.de", "max.mueller@example.de"),
        ]);

        Assert.Equal(2, people.Count);
        Assert.Equal(new Attendee("Max Mustermann", "max.mustermann@example.com", AttendeeRole.Organizer), people[0]);
        Assert.Equal("Max Müller", people[1].Name);
        Assert.Equal(AttendeeRole.Required, people[1].Role);
        Assert.DoesNotContain(people, person => person.Name.Contains('@'));
    }

    [Fact]
    public void The_list_stops_at_the_cap()
    {
        var many = Enumerable.Range(0, 80).Select(index => Required($"Person{(char)('a' + index % 26)}{(char)('a' + index / 26)} Example")).ToArray();

        Assert.Equal(AttendeeNames.MaximumAttendees, AttendeeNames.Clean(many).Count);
    }

    [Fact]
    public async Task The_list_is_written_once_from_the_source_and_read_back()
    {
        using var temporary = new TemporaryDirectory();
        var source = new FakeSource([Required("Yildiz, Deniz", "deniz.yildiz@example.com"), Required("Raum 1")]);

        var written = await AttendeeFile.RecordAsync(source, temporary.Path, DateTimeOffset.Now, DateTimeOffset.Now.AddHours(1));
        var again = await AttendeeFile.RecordAsync(new FakeSource([Required("Somebody Else")]), temporary.Path, DateTimeOffset.Now, DateTimeOffset.Now);

        Assert.Equal(1, written);
        Assert.Equal(0, again);
        Assert.Equal([new Attendee("Deniz Yildiz", "deniz.yildiz@example.com", AttendeeRole.Required)], AttendeeFile.Read(temporary.Path));
        Assert.Contains("\"role\": \"Required\"", File.ReadAllText(Path.Combine(temporary.Path, AttendeeFile.FileName)));
    }

    [Fact]
    public async Task Nobody_from_the_source_writes_no_file()
    {
        using var temporary = new TemporaryDirectory();

        Assert.Equal(0, await AttendeeFile.RecordAsync(new FakeSource([]), temporary.Path, DateTimeOffset.Now, DateTimeOffset.Now));
        Assert.False(File.Exists(Path.Combine(temporary.Path, AttendeeFile.FileName)));
        Assert.Empty(AttendeeFile.Read(temporary.Path));
    }

    [Fact]
    public void A_damaged_file_reads_as_nobody_and_the_switch_hides_a_kept_list()
    {
        using var temporary = new TemporaryDirectory();
        File.WriteAllText(Path.Combine(temporary.Path, AttendeeFile.FileName), "{ not json");
        Assert.Empty(AttendeeFile.Read(temporary.Path));

        AttendeeFile.Write(temporary.Path, [new Attendee("Anna Schmidt", null, AttendeeRole.Required)]);
        var settings = AppSettings.CreateDefault(temporary.Path);
        Assert.True(settings.MeetingPrompts.OutlookAttendees);
        Assert.Single(AttendeeFile.ReadIfEnabled(temporary.Path, settings));
        settings.MeetingPrompts.OutlookAttendees = false;
        Assert.Empty(AttendeeFile.ReadIfEnabled(temporary.Path, settings));
    }

    [Fact]
    public void The_switch_sits_with_the_names_on_the_notes_page()
    {
        var section = SettingsSchema.NotesSections.Single(candidate => candidate.Id == "names");
        var entry = section.Entries.Single(candidate => candidate.Path == "meeting_prompts.outlook_attendees");

        Assert.Equal(SettingPlace.Notes, entry.Place);
        Assert.Equal(SettingKind.Toggle, entry.Kind);
        Assert.Null(SettingsSchema.Governor(entry.Path));
        Assert.True(SettingsSchema.DefaultFor(entry.Path, Path.GetTempPath())!.GetValue<bool>());
    }

    private static readonly Attendee[] Team =
    [
        new("Deniz Yildiz", "deniz.yildiz@example.com", AttendeeRole.Organizer),
        new("Anna Schmidt", "anna.schmidt@example.com", AttendeeRole.Required),
        new("Max Müller", null, AttendeeRole.Optional),
    ];

    [Fact]
    public void The_summary_is_told_the_names_and_never_the_addresses()
    {
        var system = AttendeeContext.WithSummaryInstruction("template", Team);

        Assert.StartsWith("template\n\n", system);
        Assert.Contains("Deniz Yildiz, Anna Schmidt, Max Müller", system);
        Assert.Contains("exactly as spelled here", system);
        Assert.Contains("Do not invent people", system);
        Assert.DoesNotContain("@", system);
        Assert.Equal("template", AttendeeContext.WithSummaryInstruction("template", []));
    }

    [Fact]
    public void The_transcript_has_a_small_participants_line_under_its_heading()
    {
        var transcript = new TranscriptDocument("parakeet", "parakeet-v3", DateTimeOffset.UtcNow, [new(0, 1000, "Hallo Deniz.", "them")]);

        var markdown = TranscriptWriter.RenderMarkdown("Weekly", transcript, attendees: Team);
        var plain = TranscriptWriter.RenderMarkdown("Weekly", transcript);

        Assert.StartsWith("# Weekly\n\n*Participants: Deniz Yildiz, Anna Schmidt, Max Müller*\n\nengine: ", markdown.Replace("\r\n", "\n"));
        Assert.DoesNotContain("@", markdown);
        Assert.DoesNotContain("Participants", plain);
        Assert.Contains("Hallo Deniz.", markdown);
        using (Kritzel.Core.Localization.Localized.Use(Kritzel.Core.Localization.InterfaceLanguage.German))
            Assert.Contains("*Teilnehmer: Deniz Yildiz, Anna Schmidt, Max Müller*", TranscriptWriter.RenderMarkdown("Weekly", transcript, attendees: Team));
    }

    [Fact]
    public async Task The_transcript_json_keeps_what_was_heard()
    {
        using var temporary = new TemporaryDirectory();
        var transcript = new TranscriptDocument("parakeet", "parakeet-v3", DateTimeOffset.UtcNow, [new(0, 1000, "Hallo Jilmaz.", "them")]);

        await TranscriptWriter.WriteAsync(temporary.Path, "Weekly", transcript, attendees: Team);

        Assert.Contains("Hallo Jilmaz.", File.ReadAllText(Path.Combine(temporary.Path, "transcript.json")));
        Assert.Contains("Hallo Jilmaz.", File.ReadAllText(Path.Combine(temporary.Path, "transcript.md")));
    }

    [Fact]
    public void Speaker_candidates_leave_out_who_is_already_named()
    {
        var candidates = AttendeeContext.SpeakerCandidates(Team, ["Deniz Yildiz"]);
        var umlauts = AttendeeContext.SpeakerCandidates(Team, ["Max Mueller"]);

        Assert.Equal(["Anna Schmidt", "Max Müller"], candidates);
        Assert.Equal(["Deniz Yildiz", "Anna Schmidt"], umlauts);
        Assert.Contains("Anna Schmidt, Max Müller", AttendeeContext.SpeakerInstruction(candidates));
        Assert.Equal("", AttendeeContext.SpeakerInstruction([]));
    }

    [Theory]
    [InlineData("Anna", "Anna Schmidt")]
    [InlineData("Frau Schmidt", "Anna Schmidt")]
    [InlineData("max mueller", "Max Müller")]
    [InlineData("Deniz Yildiz", "Deniz Yildiz")]
    [InlineData("Peter", null)]
    [InlineData("Anna Yildiz", null)]
    public void A_proposed_speaker_name_takes_the_invitation_spelling(string proposed, string? expected) =>
        Assert.Equal(expected, AttendeeContext.PreferredSpelling(proposed, Team));

    [Fact]
    public void A_first_name_two_people_share_stays_as_proposed()
    {
        Attendee[] two = [new("Anna Schmidt", null, AttendeeRole.Required), new("Anna Weber", null, AttendeeRole.Required)];

        Assert.Null(AttendeeContext.PreferredSpelling("Anna", two));
        Assert.Equal("Anna Weber", AttendeeContext.PreferredSpelling("Anna Weber", two));
    }

    private sealed class FakeSource(IReadOnlyList<CalendarRecipient> recipients) : IAttendeeSource
    {
        public Task<IReadOnlyList<CalendarRecipient>> ReadAsync(DateTimeOffset start, DateTimeOffset end) => Task.FromResult(recipients);
    }
}
