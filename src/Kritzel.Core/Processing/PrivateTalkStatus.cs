using static Kritzel.Core.Localization.Localized;

namespace Kritzel.Core.Processing;

public enum PrivateTalkState
{
    /// <summary>Something was taken out.</summary>
    Removed,
    /// <summary>Checked, and there was nothing.</summary>
    Nothing,
    /// <summary>Everything that was taken out is back.</summary>
    BroughtBack,
    /// <summary>A cut that was interrupted. Some of it may be left in the files.</summary>
    Unfinished,
    /// <summary>The transcript is clean, the kept sound is not.</summary>
    SoundLeft,
    /// <summary>Not checked yet: the service could not be reached, gave up, or has yet to be asked.</summary>
    Open,
    /// <summary>So much was found that somebody has to say whether it may go.</summary>
    Asked,
    /// <summary>Never checked, because no language model is chosen for it.</summary>
    NoService,
}

/// <summary>
/// What a meeting's own files say about private talk in it, for the line under
/// its title.
/// </summary>
/// <remarks>
/// A meeting that was never to be checked has no such line, and neither has one
/// whose private talk was kept on purpose. The text must never say more than is
/// true: "removed" only when every step of the cut is done.
/// </remarks>
public sealed record PrivateTalkStatus(PrivateTalkState State, int Count = 0, string? Reason = null, double? Share = null, bool Filed = false, bool OldSummary = false)
{
    /// <summary>What private.off says when no language model is chosen. Any other word means that somebody wanted to keep everything.</summary>
    public const string NoServiceReason = "no-service";

    /// <summary>What it says after "Keep everything" and "Use as it is".</summary>
    public const string KeptReason = "kept";

    /// <summary>
    /// Whether names, summary and copies wait. They do for everything that may still
    /// be in the transcript, and not for sound, which none of them reads.
    /// </summary>
    public bool HoldsBack => State is PrivateTalkState.Open or PrivateTalkState.Asked or PrivateTalkState.Unfinished;

    public string Text => State switch
    {
        PrivateTalkState.Removed when OldSummary => Cut + ". " + T("The summary is older and may still contain them", "Die Zusammenfassung ist älter und kann sie noch enthalten") + ". " + Hint,
        PrivateTalkState.Removed when Filed => Cut + ". " + FiledText + ". " + Hint,
        PrivateTalkState.Removed => Cut + ". " + Hint,
        PrivateTalkState.Nothing => T("Checked for private talk, nothing removed", "Auf Privates geprüft, nichts entfernt") + ". " + Hint,
        PrivateTalkState.BroughtBack when Filed => T("Private talk brought back", "Privates zurückgeholt") + ". " + FiledText,
        PrivateTalkState.BroughtBack => T("Private talk brought back", "Privates zurückgeholt"),
        PrivateTalkState.Unfinished => T("Removing private talk is not finished yet", "Das Entfernen von Privatem ist noch nicht abgeschlossen"),
        PrivateTalkState.SoundLeft => Reason ?? T("The private parts are still in the kept sound", "Im behaltenen Ton ist Privates noch zu hören"),
        PrivateTalkState.Asked when Share is { } share => T($"{Percent(share)} % of this meeting looks private", $"{Percent(share)} % dieses Meetings wirken privat"),
        PrivateTalkState.Asked => T("Much of this meeting looks private", "Vieles in diesem Meeting wirkt privat"),
        PrivateTalkState.NoService => T("Private talk was not removed, no language model is chosen", "Privates wurde nicht entfernt, es ist kein Sprachmodell ausgewählt"),
        _ => T($"Private talk is still in this transcript: {Reason ?? "not checked yet"}", $"Privates steht noch in diesem Transkript: {Reason ?? "noch nicht geprüft"}"),
    };

    private string Cut => Count == 1 ? T("1 private passage removed", "1 private Stelle entfernt") : T($"{Count} private passages removed", $"{Count} private Stellen entfernt");

    /// <summary>
    /// A model does not find everything, and asking it twice hardly helps. Nobody
    /// may take a count of what was removed for a promise that nothing is left.
    /// </summary>
    private static string Hint => T("Private talk can be missed, read the transcript before passing it on", "Privates kann übersehen werden, vor dem Weitergeben durchlesen");

    private static string FiledText => T("Copies already filed stay as they are", "Bereits abgelegte Kopien bleiben unverändert");

    private static int Percent(double share) => (int)Math.Round(share * 100);

    /// <summary>Null when there is nothing to say, as for every meeting from before there was a check.</summary>
    public static PrivateTalkStatus? Read(string sessionDirectory)
    {
        var record = PrivateTalkFiles.Read(sessionDirectory);
        if (Has(PrivateTalkFiles.Requested)) return new(PrivateTalkState.Open);
        if (Has(PrivateTalkFiles.Question)) return new(PrivateTalkState.Asked, Share: PrivateTalkFiles.ReadQuestion(sessionDirectory)?.Share);
        if (record?.Pending is { OnlySound: true }) return new(PrivateTalkState.SoundLeft, record.Removed, Reason: Text(PrivateTalkFiles.Deferred));
        if (record?.Pending is not null) return new(PrivateTalkState.Unfinished, record.Removed);
        if (Has(PrivateTalkFiles.Failed)) return new(PrivateTalkState.Open, Reason: Text(PrivateTalkFiles.Failed));
        if (Has(PrivateTalkFiles.Deferred)) return new(PrivateTalkState.Open, Reason: Text(PrivateTalkFiles.Deferred));
        var off = Text(PrivateTalkFiles.Off);
        if (off == NoServiceReason) return new(PrivateTalkState.NoService);
        if (record is null) return null;
        if (record.Removed > 0) return new(PrivateTalkState.Removed, record.Removed, Filed: record.Filed == true, OldSummary: record.OldSummary == true);
        if (record.Passages.Count > 0) return new(PrivateTalkState.BroughtBack, Filed: record.Filed == true);
        // Kept as it is after another check found nothing in an earlier transcript.
        return off is null && !Has(PrivateTalkFiles.Off) ? new(PrivateTalkState.Nothing) : null;

        bool Has(string name) => File.Exists(Path.Combine(sessionDirectory, name));

        string? Text(string name)
        {
            try
            {
                var path = Path.Combine(sessionDirectory, name);
                return File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } text ? text : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return null; }
        }
    }
}
