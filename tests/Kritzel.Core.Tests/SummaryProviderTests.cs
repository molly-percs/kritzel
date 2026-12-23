using System.Text.Json.Nodes;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class SummaryProviderTests
{
    [Fact]
    public void Provider_selection_survives_saving_while_the_custom_URL_is_retained()
    {
        var settings = AppSettings.CreateDefault("C:\\Docs");
        settings.Summary.OpenAiBaseUrl = "https://router.example/api/v1";
        settings = SettingsDocument.With(settings, "summary.openai_compatible", JsonValue.Create(false), "C:\\Docs");
        var saved = SettingsDocument.ToNode(settings);
        var selected = SettingsDocument.Get(saved, "summary.openai_compatible");
        Assert.NotNull(selected);
        Assert.False(selected.GetValue<bool>());
        Assert.Equal("https://router.example/api/v1", settings.Summary.OpenAiBaseUrl);
        Assert.Equal("https://api.openai.com/v1", settings.Summary.EffectiveOpenAiBaseUrl);
        Assert.Equal("openai-key", KeyRouting.SummaryOpenAiKey(settings.Summary.EffectiveOpenAiBaseUrl, "openai-key", "router-key"));
        settings = SettingsDocument.With(settings, "summary.openai_compatible", JsonValue.Create(true), "C:\\Docs");
        Assert.Equal("https://router.example/api/v1", settings.Summary.EffectiveOpenAiBaseUrl);
        Assert.Equal("router-key", KeyRouting.SummaryOpenAiKey(settings.Summary.EffectiveOpenAiBaseUrl, "openai-key", "router-key"));
    }
    [Fact]
    public void Legacy_custom_endpoints_select_compatible_without_changing_the_route()
    {
        var settings = new SummarySettings { OpenAiBaseUrl = "https://router.example/api/v1" };
        Assert.True(settings.UsesCompatibleOpenAi);
        Assert.Equal("https://router.example/api/v1", settings.EffectiveOpenAiBaseUrl);
    }

    [Fact]
    public void The_default_note_puts_the_outcome_and_decisions_first_and_leaves_the_language_to_the_setting()
    {
        var lines = SummaryTemplate.Default.Split('\n').Select(line => line.Trim()).ToArray();
        var bold = lines.Where(line => line.StartsWith("**")).ToArray();
        Assert.Equal(["**Meetingtitel | TT.MM.JJJJ**", "**Kernbotschaft:** ein bis drei Sätze", "**Wesentliche Themen & Entscheidungen**", "**Nächste Schritte**"], bold);
        Assert.Contains("- **Thema:**", SummaryTemplate.Default);
        Assert.Contains("beschlossen, nicht offiziell beschlossen, offen", SummaryTemplate.Default);
        Assert.Contains("- Aufgabe – Verantwortliche(r) – Frist", SummaryTemplate.Default);
        Assert.DoesNotContain("Write in", SummaryTemplate.Default);
    }

    [Fact]
    public void The_default_note_has_bold_lines_for_headings_and_bullets_without_a_full_stop()
    {
        // The notes go into mails and OneNote, where a Markdown heading arrives
        // far too large, and the team's own notes end no bullet with a stop.
        Assert.DoesNotContain(SummaryTemplate.Default.Split('\n'), line => line.TrimStart().StartsWith('#'));
        Assert.Contains("Überschriften nur als fette Zeilen, keine #-Überschriften", SummaryTemplate.Default);
        Assert.Contains("Kein Stichpunkt endet mit einem Punkt", SummaryTemplate.Default);
        // The template's own example bullets follow the rule they state.
        Assert.All(SummaryTemplate.Default.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("- ")),
            bullet => Assert.False(bullet.EndsWith('.'), bullet));
    }

    [Fact]
    public void The_calendar_line_is_asked_for_only_with_its_times_and_the_date_comes_from_the_recording()
    {
        Assert.Contains("Die Zeile zum Kalendertermin nur, wenn Beginn und Ende des Termins angegeben sind, sonst weglassen", SummaryTemplate.Default);
        var started = new DateTimeOffset(2026, 11, 12, 8, 14, 0, TimeSpan.FromHours(1));
        var line = SummaryTemplate.RecordingInstruction(started);
        Assert.Contains("12.11.2026 at 08:14", line);
        Assert.Contains("planned times of the calendar appointment are not known", line);
        Assert.Equal("system\n\n" + line, SummaryTemplate.WithRecordingInstruction("system", started));
        Assert.Equal("system", SummaryTemplate.WithRecordingInstruction("system", null));
        Assert.Equal("", SummaryTemplate.RecordingInstruction(null));
    }

    [Fact]
    public void The_default_note_keeps_the_meeting_title_and_only_what_was_said_in_a_handful_of_lines()
    {
        // The title from Outlook stays as it is, so the note is found under the
        // name everyone knows the meeting by.
        Assert.Contains("erste Zeile des Transkripts, wörtlich übernommen", SummaryTemplate.Default);
        Assert.Contains("Nichts hinzufügen", SummaryTemplate.Default);
        Assert.Contains("Namen, Zahlen und Begriffe exakt übernehmen", SummaryTemplate.Default);
        Assert.Contains("Abschnitte ohne Inhalt weglassen", SummaryTemplate.Default);
        // Short enough to be read as the grey text of the empty template field.
        Assert.InRange(SummaryTemplate.Default.Split('\n').Count(line => line.Trim().Length > 0), 5, 12);
    }

    [Fact]
    public void The_empty_template_field_shows_the_default_prompt_that_runs_in_its_place()
    {
        var entry = SettingsSchema.Find("summary.template")!;
        Assert.Equal(SummaryTemplate.Default, SettingsSchema.DescribeDefault(entry, "C:\\Docs"));
    }

    [Fact]
    public void A_compatible_provider_without_its_own_URL_does_not_use_OpenAI()
    {
        var settings = new SummarySettings { OpenAiCompatible = true };
        Assert.Empty(settings.EffectiveOpenAiBaseUrl);
        Assert.False(KeyRouting.AcceptableServer(settings.EffectiveOpenAiBaseUrl));
    }
}
