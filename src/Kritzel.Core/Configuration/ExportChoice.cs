namespace Kritzel.Core.Configuration;

/// <summary>
/// Where copies of a finished meeting go, as the one choice it is to a person. In
/// config.json it is a folder, whether that is used, and whether OneNote is.
/// </summary>
public enum ExportChoice
{
    Off,
    Folder,
    OneNote,
    FolderAndOneNote,
}

public static class Export
{
    /// <summary>The choice in force, or null for a folder of the summaries alone, which only the file can ask for.</summary>
    public static ExportChoice? Read(AppSettings settings)
    {
        var export = settings.Export;
        if (export.TranscriptTarget is null && export.SummaryTarget is not null) return null;
        return (export.TranscriptTarget is not null, export.OneNote) switch
        {
            (true, true) => ExportChoice.FolderAndOneNote,
            (true, false) => ExportChoice.Folder,
            (false, true) => ExportChoice.OneNote,
            _ => ExportChoice.Off,
        };
    }

    public static bool UsesFolder(this ExportChoice choice) => choice is ExportChoice.Folder or ExportChoice.FolderAndOneNote;

    public static bool UsesOneNote(this ExportChoice choice) => choice is ExportChoice.OneNote or ExportChoice.FolderAndOneNote;

    /// <summary>
    /// Writes the choice back. The folder and the section stay in the file when
    /// they are not used, so choosing them again returns to what there was before.
    /// </summary>
    public static void ApplyTo(this ExportChoice choice, AppSettings settings)
    {
        // With no folder at all nothing has to be switched off, and the file stays without a line about it.
        settings.Export.ToFolder = choice.UsesFolder() || string.IsNullOrWhiteSpace(settings.Export.Folder) && string.IsNullOrWhiteSpace(settings.Export.SummaryFolder);
        settings.Export.OneNote = choice.UsesOneNote();
    }
}
