using System.IO;
using System.Windows;
using System.Windows.Controls;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace Kritzel.App;

internal sealed partial class RecordingsWindow
{
    /// <summary>What became of the private talk in the meeting chosen, under its title; not there for a meeting that was never checked.</summary>
    private readonly WrapPanel privateLine = new() { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock privateText = Ui.Status("");
    private Button bringBack = null!;
    private Button removePrivate = null!;
    private Button keepPrivate = null!;
    /// <summary>Beside Finish: that one tries again, this one stops waiting.</summary>
    private Button useAsItIs = null!;
    /// <summary>When the passages of the meeting chosen can no longer be put back.</summary>
    private DateTimeOffset? privateExpires;

    private void BuildPrivateLine()
    {
        bringBack = Ui.Button(T("Bring back ▾", "Zurückholen ▾"), () => { if (Selected is { } row) OpenBringBackMenu(row); }, small: true);
        removePrivate = Ui.Button(T("Remove", "Entfernen"), () => DecidePrivateTalk(directory => runtime.AnswerPrivateTalk(directory, remove: true)), small: true);
        keepPrivate = Ui.Button(T("Keep everything", "Alles behalten"), () => DecidePrivateTalk(directory => runtime.AnswerPrivateTalk(directory, remove: false)), small: true);
        useAsItIs = Ui.Button(T("Use as it is", "So verwenden"), () => DecidePrivateTalk(directory => runtime.AnswerPrivateTalk(directory, remove: false)));
        useAsItIs.ToolTip = T("Names, summary and copies are made from the transcript with the private talk in it",
            "Namen, Zusammenfassung und Kopien entstehen aus dem Transkript mit dem Privaten darin");
        privateText.Margin = new Thickness(0, 2, 12, 2);
        privateLine.Children.Add(privateText);
        foreach (var button in new[] { bringBack, removePrivate, keepPrivate })
        {
            button.Margin = new Thickness(0, 0, 8, 0);
            privateLine.Children.Add(button);
        }
        useAsItIs.Visibility = Visibility.Collapsed;
    }

    private void ShowPrivateTalk(Row? row)
    {
        var status = row?.Item.PrivateTalk;
        var idle = row is not null && !IsBusy(row);
        privateLine.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
        useAsItIs.Visibility = Shown(status?.State == PrivateTalkState.Open);
        useAsItIs.IsEnabled = idle;
        privateExpires = null;
        if (row is null || status is null) return;

        privateText.Text = status.Text;
        privateText.SetResourceReference(TextBlock.ForegroundProperty,
            status.State is PrivateTalkState.Removed or PrivateTalkState.Nothing or PrivateTalkState.BroughtBack ? Ui.Secondary : Ui.Caution);
        removePrivate.Visibility = keepPrivate.Visibility = Shown(status.State == PrivateTalkState.Asked);
        removePrivate.IsEnabled = keepPrivate.IsEnabled = bringBack.IsEnabled = idle;
        var back = status.State is PrivateTalkState.Removed or PrivateTalkState.SoundLeft && runtime.RemovedPrivateTalk(row.Item.Directory).Count > 0;
        bringBack.Visibility = Shown(back);
        if (back) privateExpires = PrivateTalkFiles.Read(row.Item.Directory)?.Expires;

        static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>At midnight the button goes, also from a window that has been open since yesterday.</summary>
    private void HidePrivateTalkAfterMidnight()
    {
        if (privateExpires is not { } expires || DateTimeOffset.UtcNow < expires) return;
        privateExpires = null;
        bringBack.Visibility = Visibility.Collapsed;
    }

    private void OpenBringBackMenu(Row row)
    {
        var menu = BuildBringBackMenu(row.Item.Directory);
        menu.PlacementTarget = bringBack;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>A passage each, by its time and first words, and all of them.</summary>
    internal ContextMenu BuildBringBackMenu(string directory)
    {
        var menu = new ContextMenu();
        // Read now: it may have become midnight since the button was drawn.
        var passages = runtime.RemovedPrivateTalk(directory);
        if (passages.Count == 0) menu.Items.Add(new MenuItem { Header = T("Gone since midnight", "Seit Mitternacht gelöscht"), IsEnabled = false });
        foreach (var passage in passages) Add($"{MeetingMarks.Time(passage.FromMs)}   {passage.Words}", [passage.Id]);
        if (passages.Count > 1)
        {
            menu.Items.Add(new Separator());
            Add(T("All", "Alle"), null);
        }
        return menu;

        void Add(string text, int[]? ids)
        {
            // In a text block, because a header takes an underscore for a shortcut.
            var item = new MenuItem { Header = new TextBlock { Text = text, MaxWidth = 420, TextTrimming = TextTrimming.CharacterEllipsis } };
            item.Click += (_, _) => _ = BringBackAsync(directory, ids);
            menu.Items.Add(item);
        }
    }

    private async Task BringBackAsync(string directory, int[]? ids)
    {
        bringBack.IsEnabled = false;
        try { await runtime.BringBackPrivateTalkAsync(directory, ids); }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Ui.ShowError(this, T("Couldn’t bring it back", "Zurückholen hat nicht geklappt"), exception.Message);
        }
        await ReloadAsync();
    }

    private void DecidePrivateTalk(Action<string> decide)
    {
        if (Selected is not { } row) return;
        try { decide(row.Item.Directory); }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Ui.ShowError(this, T("Couldn’t do that now", "Das geht gerade nicht"), exception.Message);
        }
        _ = ReloadAsync();
    }

    /// <summary>
    /// "Remove private talk" in the right-click menu, for a meeting that was never
    /// checked. Not there while nothing is switched on that could look for it.
    /// </summary>
    private void AddRemovePrivateTalk(ContextMenu menu, Row? single)
    {
        if (!runtime.CanLookForPrivateTalk) return;
        var item = new MenuItem
        {
            Header = T("Remove private talk", "Privates entfernen"),
            IsEnabled = single is { Item: { Transcript: ProcessingStep.Done, PrivateTalk: null or { State: PrivateTalkState.NoService } } } && !IsBusy(single),
        };
        item.Click += (_, _) => DecidePrivateTalk(runtime.RemovePrivateTalk);
        menu.Items.Add(item);
    }
}
