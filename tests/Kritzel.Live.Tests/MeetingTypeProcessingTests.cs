using System.IO;
using Kritzel.App;
using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>Which template the queue writes a summary after, and what choosing another type does.</summary>
public sealed class MeetingTypeProcessingTests
{
    private static readonly TranscriptSegment[] Words = [new(0, 4000, "Good morning", "me"), new(5000, 9000, "Hello", "them")];

    private static void ByType(AppSettings settings) => settings.Summary.MeetingTypes = true;

    [Fact]
    public async Task The_title_decides_the_template_and_every_request_has_it()
    {
        await using var world = new ProcessingWorld(ByType);
        var weekly = await world.TranscribedAsync("Team weekly", Enumerable.Range(0, 400).Select(index =>
            new TranscriptSegment(index * 9000, index * 9000 + 8000, new string('x', 500), "me")).ToArray());
        await world.ProcessAsync(weekly);
        Assert.True(world.Model.Asked.Count > 2);
        // The parts, and the one that puts them together.
        Assert.All(world.Model.Asked, request => Assert.Contains(MeetingTypes.BuiltIn(MeetingTypes.Weekly), request.System));
        Assert.Equal(new MeetingTypeChoice(MeetingTypes.Weekly, ByUser: false), MeetingTypeChoice.Read(weekly));
    }

    [Fact]
    public async Task Another_type_writes_exactly_one_new_summary_and_files_nothing_again()
    {
        await using var world = new ProcessingWorld(ByType);
        world.Settings.Export.Folder = Path.Combine(world.Root, "copies");
        var meeting = await world.TranscribedAsync("Planning", Words, summary: "The old note");
        world.Answer = (_, _) => "The new note";
        // Before that it was a standard one, for which nothing is written down.
        await world.ProcessAsync(meeting);
        Assert.Empty(world.Model.Asked);
        Assert.False(ProcessingWorld.Has(meeting, MeetingTypeChoice.FileName));

        string? during = null;
        world.Answer = (_, _) => { during = ProcessingWorld.Read(meeting, "summary.md"); return "The new note"; };
        using (Localized.Use(InterfaceLanguage.English))
            Assert.Equal("complete", (await world.SettledAsync(meeting, () => world.Queue.SetMeetingType(meeting, MeetingTypes.Client))).Stage);
        Assert.Contains(world.Statuses, status => status.Message == "Rewriting the summary…");
        Assert.Contains(MeetingTypes.BuiltIn(MeetingTypes.Client), Assert.Single(world.Model.Asked).System);
        // Readable until the new one is there.
        Assert.Equal("The old note", during);
        Assert.Equal("The new note", ProcessingWorld.Read(meeting, "summary.md").Trim());
        Assert.False(ProcessingWorld.Has(meeting, "summary.stale"));
        Assert.False(Directory.Exists(world.Settings.Export.Folder));
        Assert.Equal(new MeetingTypeChoice(MeetingTypes.Client, ByUser: true), MeetingTypeChoice.Read(meeting));

        await world.ProcessAsync(meeting);
        Assert.Single(world.Model.Asked);
    }

    [Fact]
    public async Task Choosing_a_type_asks_again_for_a_summary_that_gave_up_or_was_off()
    {
        await using var world = new ProcessingWorld(ByType);
        var meeting = await world.TranscribedAsync("Planning", Words);
        File.WriteAllText(Path.Combine(meeting, "summary.failed"), "no answer");
        File.WriteAllText(Path.Combine(meeting, "summary.off"), "disabled");
        await world.SettledAsync(meeting, () => world.Queue.SetMeetingType(meeting, "interview"));
        Assert.Equal("The note", ProcessingWorld.Read(meeting, "summary.md").Trim());
        Assert.False(ProcessingWorld.Has(meeting, "summary.failed"));
    }

    [Fact]
    public async Task A_template_of_somebodys_own_is_used_and_one_that_is_gone_means_the_standard_one()
    {
        await using var world = new ProcessingWorld(ByType);
        Directory.CreateDirectory(world.Templates);
        File.WriteAllText(Path.Combine(world.Templates, "Board_meeting.md"), "Write three lines for the board");
        var meeting = await world.TranscribedAsync("Planning", Words);
        await world.SettledAsync(meeting, () => world.Queue.SetMeetingType(meeting, "Board_meeting"));
        Assert.StartsWith("Write three lines for the board", world.Model.Asked[^1].System);
        File.Delete(Path.Combine(world.Templates, "Board_meeting.md"));
        await world.SettledAsync(meeting, () => world.Queue.SetMeetingType(meeting, "Board_meeting"));
        Assert.StartsWith(SummaryTemplate.Default, world.Model.Asked[^1].System);
    }

    [Fact]
    public async Task With_the_switch_off_a_choice_on_disk_changes_nothing_and_none_is_written()
    {
        await using var world = new ProcessingWorld();
        var weekly = await world.TranscribedAsync("Team weekly", Words);
        await world.ProcessAsync(weekly);
        Assert.StartsWith(SummaryTemplate.Default, Assert.Single(world.Model.Asked).System);
        Assert.False(ProcessingWorld.Has(weekly, MeetingTypeChoice.FileName));
        Assert.DoesNotContain("private", ProcessingWorld.Read(weekly, "processing.json"));
    }
}
