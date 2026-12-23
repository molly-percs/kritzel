using System.Text.Json.Nodes;
using System.Xml.Linq;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class MeetingExportTests
{
    private static readonly DateTimeOffset Nine = new(2026, 11, 9, 9, 1, 0, TimeSpan.FromHours(1));

    [Fact]
    public void A_transcript_is_filed_by_when_and_by_what()
    {
        Assert.Equal($"{Nine.LocalDateTime:yyyy-MM-dd HHmm} Team- und Projekt-Wochenplanung.md", MeetingExport.FileName(Nine, "Team- und Projekt-Wochenplanung"));
        Assert.Equal($"{Nine.LocalDateTime:yyyy-MM-dd HHmm} [internal] Website & Webshop Stand-up.md", MeetingExport.FileName(Nine, "[internal] Website & Webshop: Stand-up"));
        Assert.Equal($"{Nine.LocalDateTime:yyyy-MM-dd HHmm} Meeting.md", MeetingExport.FileName(Nine, null));
        Assert.Equal($"{Nine.LocalDateTime:yyyy-MM-dd HHmm} Meeting.md", MeetingExport.FileName(Nine, " ::: "));
    }

    [Fact]
    public void A_summary_is_filed_beside_its_transcript_under_a_name_of_its_own()
    {
        using var german = Localization.Localized.Use(Localization.InterfaceLanguage.German);
        Assert.Equal($"{Nine.LocalDateTime:yyyy-MM-dd HHmm} Weekly Zusammenfassung.md", MeetingExport.SummaryFileName(Nine, "Weekly"));
        Assert.NotEqual(MeetingExport.FileName(Nine, "Weekly"), MeetingExport.SummaryFileName(Nine, "Weekly"));
    }

    [Fact]
    public void A_summary_goes_to_its_own_folder_else_the_transcript_folder_else_nowhere()
    {
        Assert.Null(new ExportSettings().SummaryTarget);
        Assert.Equal(@"C:\Team", new ExportSettings { Folder = @"C:\Team" }.SummaryTarget);
        Assert.Equal(@"C:\Chefs", new ExportSettings { Folder = @"C:\Team", SummaryFolder = @"C:\Chefs" }.SummaryTarget);
        Assert.Equal(@"C:\Chefs", new ExportSettings { SummaryFolder = @"C:\Chefs" }.SummaryTarget);
        Assert.Equal(@"C:\Team", new ExportSettings { Folder = @"C:\Team", SummaryFolder = "  " }.SummaryTarget);
    }

    [Fact]
    public void The_summary_folder_is_saved_and_read_back_and_is_no_property_of_its_own_in_the_file()
    {
        var settings = AppSettings.CreateDefault(@"C:\Docs");
        settings.Export.SummaryFolder = @"C:\Chefs";
        var node = SettingsDocument.ToNode(settings);

        Assert.Equal(@"C:\Chefs", node["export"]!["summary_folder"]!.GetValue<string>());
        Assert.False(node["export"]!.AsObject().ContainsKey("SummaryTarget"));
    }

    [Fact]
    public void An_export_never_writes_over_another()
    {
        using var folder = new TemporaryDirectory();
        var first = MeetingExport.UniquePath(folder.Path, "2026-11-09 0901 Weekly.md");
        File.WriteAllText(first, "one");
        var second = MeetingExport.UniquePath(folder.Path, "2026-11-09 0901 Weekly.md");

        Assert.EndsWith("2026-11-09 0901 Weekly.md", first);
        Assert.EndsWith("2026-11-09 0901 Weekly (2).md", second);
    }

    [Fact]
    public void A_onenote_page_holds_the_transcript_without_kritzels_heading_and_with_its_markup_escaped()
    {
        const string transcript = "# 2026.11.09-0901\n\nengine: parakeet (parakeet)\n\n**[0:02] ich:** Budget < 5 & mehr\n\n**[0:05] Gegenseite:** Gut.\n";

        var xml = XDocument.Parse(MeetingExport.OneNotePage("{page-id}", "Weekly & Co", "Montag, 9. November 2026, 09:01", transcript));
        XNamespace one = "http://schemas.microsoft.com/office/onenote/2013/onenote";

        Assert.Equal("{page-id}", (string?)xml.Root!.Attribute("ID"));
        Assert.Equal("Weekly &amp; Co", xml.Root.Element(one + "Title")!.Value);
        var lines = xml.Descendants(one + "Outline").Descendants(one + "T").Select(text => text.Value).ToArray();
        Assert.Equal(3, lines.Length);
        Assert.Contains("Montag, 9. November 2026, 09:01", lines[0]);
        Assert.Equal("<span style='font-weight:bold'>[0:02] ich:</span> Budget &lt; 5 &amp; mehr", lines[1]);
        Assert.DoesNotContain(lines, line => line.Contains("engine") || line.Contains("2026.11.09-0901"));
    }
}
