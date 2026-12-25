using System.IO;
using System.Windows;
using System.Windows.Controls;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;
using Button = System.Windows.Controls.Button;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Kritzel.App;

/// <summary>
/// Many entries for the dictionary at once, pasted or from a file. A file only
/// fills the field, which so shows what will be saved and can still be changed.
/// </summary>
internal sealed class WordImportDialog : Window
{
    private const double FieldWidth = 480;

    private readonly KritzelRuntime runtime;
    private readonly TextBox box;
    private readonly TextBlock state = Ui.Status();
    private readonly Button choose;
    private readonly Button add;
    private WordListPlan plan = new([], 0, 0, false);

    public WordImportDialog(Window? owner, KritzelRuntime runtime)
    {
        this.runtime = runtime;
        var title = T("Dictionary import", "Wörterbuch-Import");
        Title = Ui.Caption(title);
        Owner = owner;
        Icon = App.WindowIcon;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Glass.Apply(this);

        (var view, box) = Ui.Field(T("One entry per line or separated by comma / semicolon\nCorrection: Cloud Code = Claude Code",
            "Ein Eintrag pro Zeile oder getrennt mit Komma / Semikolon\nKorrektur: Cloud Code = Claude Code"), FieldWidth, multiline: true);
        box.Height = 260;
        box.MaxLength = WordList.LongestText;
        System.Windows.Automation.AutomationProperties.SetName(box, title);
        box.TextChanged += (_, _) => Count();

        choose = Ui.Button(T("Choose file…", "Datei auswählen…"), ChooseFile);
        DockPanel.SetDock(choose, Dock.Left);
        state.Margin = new Thickness(12, 0, 0, 0);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(state, System.Windows.Automation.AutomationLiveSetting.Polite);
        // As wide as the field, so that a long message wraps beside the button and moves nothing.
        var file = new DockPanel { Width = FieldWidth, Margin = new Thickness(0, 12, 0, 0) };
        file.Children.Add(choose);
        file.Children.Add(state);

        var reach = Ui.Detail(WordDialog.Reach(fromTranscript: false));
        reach.Margin = new Thickness(0, 14, 0, 0);

        add = Ui.Button("", Save, accent: true);
        var cancel = Ui.Button(T("Cancel", "Abbrechen"), Close);
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(add);
        buttons.Children.Add(cancel);

        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(view);
        content.Children.Add(file);
        content.Children.Add(reach);
        content.Children.Add(buttons);
        Content = content;
        Count();

        // Before the field, which takes dropped text and turns files away.
        AllowDrop = true;
        PreviewDragOver += OnDragOver;
        PreviewDrop += OnDrop;
        Loaded += (_, _) => box.Focus();
    }

    private static string Number(int count) => count.ToString("N0", Culture);

    private void Count()
    {
        var transcription = runtime.Settings.Transcription;
        plan = WordList.Plan(WordList.Read(box.Text), transcription.Corrections, transcription.Words);
        var count = plan.New.Count;
        add.Content = count switch
        {
            0 => T("Add entries", "Einträge hinzufügen"),
            1 => T("Add 1 entry", "1 Eintrag hinzufügen"),
            _ => T($"Add {Number(count)} entries", $"{Number(count)} Einträge hinzufügen"),
        };
        add.IsEnabled = count > 0;
        if (plan.TooMany)
        {
            Say(TooMany, Ui.Caution);
            return;
        }
        var parts = new List<string>();
        if (count + plan.Known + plan.Skipped > 0) parts.Add(T($"{Number(count)} new", $"{Number(count)} neu"));
        if (plan.Known > 0) parts.Add(T($"{Number(plan.Known)} already saved", $"{Number(plan.Known)} schon vorhanden"));
        if (plan.Skipped > 0) parts.Add(T($"{Number(plan.Skipped)} skipped", $"{Number(plan.Skipped)} übersprungen"));
        Say(string.Join(" / ", parts), Ui.Secondary);
    }

    private static string TooMany => T("Limit: 1,000 entries per import", "Maximal 1.000 Einträge pro Import");

    private void Say(string words, string color)
    {
        state.Text = words;
        state.SetResourceReference(TextBlock.ForegroundProperty, color);
    }

    private void Save()
    {
        if (Ui.TryUpdate(this, () => runtime.AddWords(plan.New))) Close();
    }

    // MARK: files

    private void ChooseFile()
    {
        // An old .xls is offered too: chosen, it says what to do with it.
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = Title, Filter = "Excel / CSV / TXT|*.xlsx;*.xls;*.csv;*.txt" };
        if (dialog.ShowDialog(this) == true) _ = LoadAsync(dialog.FileName);
    }

    /// <summary>Fills the field with what is in a file, or says why there is nothing to be had from it.</summary>
    internal async Task LoadAsync(string path)
    {
        choose.IsEnabled = false;
        try
        {
            var (text, whole) = await Task.Run(() => Fitting(WordList.ReadFile(path, Read(path))));
            // Not by Text, which would take away the way back to what stood there.
            box.SelectAll();
            box.SelectedText = text;
            box.CaretIndex = 0;
            box.ScrollToHome();
            if (!whole) Say(TooMany, Ui.Caution);
        }
        catch (WordListException exception) { Say(Explain(exception.Problem), Ui.Caution); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            Say(T("Can't open file: close it in other apps or check access", "Datei lässt sich nicht öffnen: erst schließen oder Zugriff prüfen"), Ui.Caution);
        }
        finally { choose.IsEnabled = true; }
    }

    /// <summary>The entries as text, and whether all of them fit into the field.</summary>
    private static (string Text, bool Whole) Fitting(IReadOnlyList<WordChange> entries)
    {
        var text = WordList.Write(entries);
        if (text.Length <= WordList.LongestText) return (text, true);
        var end = text.LastIndexOf('\n', WordList.LongestText);
        return (text[..Math.Max(end, 0)].TrimEnd(), false);
    }

    /// <summary>Also a file that is open in Excel, which lets others read as long as they do not lock it.</summary>
    private static byte[] Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > WordList.MostBytes) throw new WordListException(WordListProblem.TooLarge);
        var contents = new byte[file.Length];
        file.ReadExactly(contents);
        return contents;
    }

    private static string Explain(WordListProblem problem) => problem switch
    {
        WordListProblem.TooLarge => T("File is over 3 MB: split the list", "Datei ist größer als 3 MB: Liste aufteilen"),
        WordListProblem.WrongType => T("Unsupported file type: choose .xlsx / .csv / .txt", "Falsches Dateiformat: .xlsx / .csv / .txt wählen"),
        WordListProblem.OldExcel => T("Old Excel format: save as .xlsx in Excel", "Altes Excel-Format: in Excel als .xlsx speichern"),
        WordListProblem.Protected => T("File is password-protected: remove the password in Excel", "Datei ist passwortgeschützt: Passwort in Excel entfernen"),
        WordListProblem.Empty => T("No entries found: check the file or first sheet", "Keine Einträge gefunden: Inhalt oder erstes Tabellenblatt prüfen"),
        _ => T("File is damaged or unreadable: save again or choose another", "Datei beschädigt oder unlesbar: neu speichern oder andere wählen"),
    };

    private void OnDragOver(object sender, DragEventArgs args)
    {
        if (!args.Data.GetDataPresent(DataFormats.FileDrop)) return;
        args.Effects = DragDropEffects.Copy;
        args.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs args)
    {
        if (args.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        args.Handled = true;
        if (choose.IsEnabled) _ = LoadAsync(files[0]);
    }
}
