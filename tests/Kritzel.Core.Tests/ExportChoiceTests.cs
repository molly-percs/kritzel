using Kritzel.Core.Configuration;

namespace Kritzel.Core.Tests;

public sealed class ExportChoiceTests
{
    [Theory]
    [InlineData(null, false, ExportChoice.Off)]
    [InlineData(" ", false, ExportChoice.Off)]
    [InlineData(@"C:\Team", false, ExportChoice.Folder)]
    [InlineData(null, true, ExportChoice.OneNote)]
    [InlineData(@"C:\Team", true, ExportChoice.FolderAndOneNote)]
    public void A_file_from_before_there_was_one_choice_reads_as_what_it_did(string? folder, bool oneNote, ExportChoice expected)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { export = new { folder, onenote = oneNote, onenote_section = "Notebook › Section" } });
        var settings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json, AppSettings.JsonOptions)!;
        Assert.Equal(expected, Export.Read(settings));
        Assert.Equal(expected.UsesFolder() ? folder : null, settings.Export.TranscriptTarget);
        Assert.Equal(expected.UsesFolder() ? folder : null, settings.Export.SummaryTarget);
    }

    [Fact]
    public void Every_choice_survives_being_written_and_read_back_and_keeps_the_folder()
    {
        foreach (var before in Enum.GetValues<ExportChoice>())
            foreach (var choice in Enum.GetValues<ExportChoice>())
            {
                var settings = new AppSettings();
                settings.Export.Folder = @"C:\Team";
                settings.Export.SummaryFolder = @"C:\Chefs";
                settings.Export.OneNoteSection = "Notebook › Section";
                before.ApplyTo(settings);
                choice.ApplyTo(settings);
                Assert.Equal(choice, Export.Read(settings));
                Assert.Equal((@"C:\Team", @"C:\Chefs", "Notebook › Section"), (settings.Export.Folder, settings.Export.SummaryFolder, settings.Export.OneNoteSection));
                Assert.Equal(choice.UsesFolder() ? @"C:\Team" : null, settings.Export.TranscriptTarget);
                Assert.Equal(choice.UsesFolder() ? @"C:\Chefs" : null, settings.Export.SummaryTarget);
            }
    }

    [Fact]
    public void A_folder_for_the_summaries_alone_is_nothing_the_choice_offers_and_can_be_switched_off()
    {
        var settings = new AppSettings();
        settings.Export.SummaryFolder = @"C:\Chefs";
        Assert.Null(Export.Read(settings));
        ExportChoice.Off.ApplyTo(settings);
        Assert.Equal(ExportChoice.Off, Export.Read(settings));
        Assert.Null(settings.Export.SummaryTarget);
    }

    [Fact]
    public void Without_a_folder_there_is_nothing_to_note_in_the_file()
    {
        var settings = new AppSettings();
        foreach (var choice in new[] { ExportChoice.OneNote, ExportChoice.Off })
        {
            choice.ApplyTo(settings);
            Assert.True(settings.Export.ToFolder);
            Assert.Equal(choice, Export.Read(settings));
        }
    }
}
