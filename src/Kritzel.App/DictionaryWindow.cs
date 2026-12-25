using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Kritzel.App;

/// <summary>One entry of the dictionary: a word, and what kritzel mishears it as if that is known.</summary>
internal sealed class WordDialog : Window
{
    private readonly TextBox word;
    private readonly TextBox heard;
    private readonly System.Windows.Controls.CheckBox replace;
    private readonly Button save;

    /// <param name="entry">What to begin with; null for a new entry.</param>
    /// <param name="fromTranscript">Opened for a word in a transcript, which is misheard by what it is there for.</param>
    public WordDialog(Window? owner, WordChange? entry, Action<WordChange> done, bool fromTranscript = false)
    {
        Title = Ui.Caption(T("Dictionary entry", "Wörterbucheintrag"));
        Owner = owner;
        Icon = App.WindowIcon;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Glass.Apply(this);

        (StackPanel View, TextBox Box) Field(string label, string text)
        {
            var (view, box) = Ui.Field("", 360);
            box.MaxLength = Corrections.Longest;
            box.Text = text;
            box.TextChanged += (_, _) => Check();
            System.Windows.Automation.AutomationProperties.SetName(box, label);
            var stack = new StackPanel();
            var name = Ui.Title(label);
            name.Margin = new Thickness(0, 0, 0, 6);
            stack.Children.Add(name);
            stack.Children.Add(view);
            return (stack, box);
        }
        (var wordView, word) = Field(T("Word or term", "Wort oder Begriff"), entry?.Meant ?? "");
        (var heardView, heard) = Field(T("Misheard as", "Falsch erkannt als"), entry?.Heard ?? "");
        heardView.Margin = new Thickness(0, 14, 0, 0);
        var label = T("Replace a misspelling", "Falsche Schreibweise ersetzen");
        replace = Ui.Switch(label);
        replace.IsChecked = fromTranscript || heard.Text.Length > 0;
        var toggle = Ui.Row(replace, Ui.Title(label));
        toggle.Margin = new Thickness(0, 14, 0, 0);
        toggle.Visibility = fromTranscript ? Visibility.Collapsed : Visibility.Visible;
        void ShowHeard()
        {
            heardView.Visibility = replace.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            Check();
        }
        replace.Click += (_, _) =>
        {
            ShowHeard();
            if (replace.IsChecked == true) heard.Focus();
        };

        save = Ui.Button(T("Save", "Speichern"), () =>
        {
            Close();
            done(new WordChange(replace.IsChecked == true ? heard.Text : "", word.Text));
        }, accent: true);
        save.IsDefault = true;
        var cancel = Ui.Button(T("Cancel", "Abbrechen"), Close);
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);

        var reach = Ui.Detail(Reach(fromTranscript));
        reach.Margin = new Thickness(0, 14, 0, 0);
        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(wordView);
        content.Children.Add(toggle);
        content.Children.Add(heardView);
        content.Children.Add(reach);
        content.Children.Add(buttons);
        Content = content;
        ShowHeard();
        Loaded += (_, _) =>
        {
            word.Focus();
            word.SelectAll();
        };
    }

    private void Check()
    {
        if (save is null) return; // The fields are filled while the window is built.
        var meant = Corrections.Tidy(word.Text);
        save.IsEnabled = meant.Any(char.IsLetterOrDigit)
            && (replace.IsChecked != true || Corrections.Tidy(heard.Text) is var misheard && misheard.Any(char.IsLetterOrDigit) && misheard != meant);
    }

    internal static string Reach(bool fromTranscript) => fromTranscript
        ? T("Applies to this call and future transcripts", "Gilt für diesen Call und künftige Transkripte")
        : T("Applies to future transcripts only", "Gilt nur für künftige Transkripte");
}

/// <summary>Every word kritzel knows to put right, learned or entered by hand, with how it works said once above it.</summary>
internal sealed class DictionaryWindow : Window
{
    /// <summary>From here on a list is easier searched than read.</summary>
    private const int Many = 8;

    private static DictionaryWindow? open;

    private readonly KritzelRuntime runtime;
    private readonly ContentControl list = new() { Focusable = false, VerticalAlignment = VerticalAlignment.Top };
    private readonly Grid searchView;
    private readonly TextBox search;

    public static string Label => T("Dictionary", "Wörterbuch");

    /// <summary>The one dictionary window, opened or brought to the front.</summary>
    public static void Open(KritzelRuntime runtime, Window? owner = null)
    {
        if (open is null)
        {
            open = new DictionaryWindow(runtime, owner);
            open.Closed += (_, _) => open = null;
            open.Show();
        }
        open.Activate();
    }

    public DictionaryWindow(KritzelRuntime runtime, Window? owner)
    {
        this.runtime = runtime;
        Title = Ui.Caption(Label);
        Owner = owner;
        Icon = App.WindowIcon;
        Width = 580;
        Height = 600;
        MinWidth = 480;
        MinHeight = 400;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Glass.Apply(this);

        var how = new StackPanel { Margin = new Thickness(Ui.Gutter, 20, Ui.Gutter, 4) };
        string[] steps =
        [
            T("1. Fix a misheard word in the transcript", "1. Falsches Wort im Transkript ändern"),
            T("2. kritzel learns the spelling", "2. kritzel lernt die Schreibweise"),
            T("3. Applies to the whole call and future transcripts", "3. Gilt für den ganzen Call und künftige Transkripte"),
        ];
        foreach (var step in steps) how.Children.Add(Ui.Title(step));
        var local = Ui.Detail(T("Runs on this PC without an AI account", "Läuft auf diesem PC ohne KI-Konto"));
        local.Margin = new Thickness(0, 8, 0, 0);
        how.Children.Add(local);

        var label = T("Automatic learning", "Automatisches Lernen");
        var learn = Ui.Switch(label);
        learn.IsChecked = runtime.Settings.Transcription.LearnCorrections;
        learn.Click += (_, _) =>
        {
            Ui.TryUpdate(this, () => runtime.Update(settings => settings.Transcription.LearnCorrections = learn.IsChecked == true));
            learn.IsChecked = runtime.Settings.Transcription.LearnCorrections;
        };
        var card = Ui.Box(Ui.Row(learn, Ui.Title(label)));
        card.Margin = new Thickness(0, 16, 0, 0);
        how.Children.Add(card);
        (searchView, search) = Ui.Field(T("Search", "Suchen"));
        System.Windows.Automation.AutomationProperties.SetName(search, T("Search", "Suchen"));
        searchView.Margin = new Thickness(0, 16, 0, 0);
        search.TextChanged += (_, _) => ShowList();
        how.Children.Add(searchView);

        var add = Ui.Button(T("Add…", "Hinzufügen…"), () => Edit(null));
        var import = Ui.Button(T("Import…", "Importieren…"), () => new WordImportDialog(this, runtime).ShowDialog());
        import.Margin = new Thickness(8, 0, 0, 0);
        var close = Ui.Button(T("Close", "Schließen"), Close);
        close.IsCancel = true;
        close.Margin = new Thickness(8, 0, 0, 0);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(Ui.Gutter, 12, Ui.Gutter, 14) };
        footer.Children.Add(add);
        footer.Children.Add(import);
        footer.Children.Add(close);

        // Room above and below for the card's shadow, which the scrolling area would cut.
        list.Margin = new Thickness(Ui.Gutter, 12, Ui.Gutter, 24);
        var root = new DockPanel();
        DockPanel.SetDock(how, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(how);
        root.Children.Add(footer);
        root.Children.Add(Ui.Scroll(list));
        Content = root;

        runtime.SettingsChanged += OnSettingsChanged;
        Closed += (_, _) => runtime.SettingsChanged -= OnSettingsChanged;
        ShowList();
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(ShowList, DispatcherPriority.Normal);

    private void Edit(WordChange? entry) =>
        new WordDialog(this, entry, changed => Ui.TryUpdate(this, () => runtime.SetWord(entry, changed))).ShowDialog();

    private void ShowList()
    {
        var transcription = runtime.Settings.Transcription;
        WordChange[] entries = [.. transcription.Corrections.Select(pair => new WordChange(pair.Key, pair.Value)), .. transcription.Words.Select(word => new WordChange("", word))];
        // Not taken away from somebody who is searching.
        searchView.Visibility = entries.Length >= Many || search.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (entries.Length == 0)
        {
            list.Content = Ui.Detail(T("No entries yet", "Noch keine Einträge"));
            return;
        }
        var wanted = search.Text.Trim();
        var shown = entries.Where(entry => entry.Heard.Contains(wanted, StringComparison.CurrentCultureIgnoreCase) || entry.Meant.Contains(wanted, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(entry => entry.Meant, StringComparer.CurrentCultureIgnoreCase).ThenBy(entry => entry.Heard, StringComparer.CurrentCultureIgnoreCase).ToArray();
        list.Content = shown.Length == 0 ? null : Ui.Box([.. shown.Select(entry => Ui.Row(null, Ui.Title(entry.Heard.Length == 0 ? entry.Meant : $"{entry.Heard} = {entry.Meant}"), null,
            Ui.Button(T("Remove", "Entfernen"), () => Ui.TryUpdate(this, () => runtime.RemoveWord(entry)), small: true),
            Ui.Button(T("Edit", "Bearbeiten"), () => Edit(entry), small: true)))]);
    }
}
