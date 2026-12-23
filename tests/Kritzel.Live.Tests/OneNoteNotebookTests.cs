using Kritzel.App;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>
/// Reads the section list of the OneNote app of whoever runs it — never writes
/// a page — and so runs only with KRITZEL_ONENOTE_LIVE=1 on a computer with OneNote.
/// </summary>
public sealed class OneNoteNotebookTests
{
    [Fact]
    public async Task The_sections_onenote_has_open_are_listed_by_notebook_and_name()
    {
        if (Environment.GetEnvironmentVariable("KRITZEL_ONENOTE_LIVE") != "1") return;

        var sections = await OneNoteNotebook.SectionsAsync();

        Assert.NotEmpty(sections);
        Assert.All(sections, path => Assert.Contains(OneNoteNotebook.Separator, path));
        Assert.Equal(sections.Count, sections.Distinct().Count());
        Console.WriteLine($"OneNote: {sections.Count} sections.");
    }
}
