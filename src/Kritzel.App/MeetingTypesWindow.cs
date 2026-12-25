using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Kritzel.App;

/// <summary>
/// One type of meeting: what its summary holds, in somebody's own words. What all
/// types have in common is neither shown nor asked for; it is added on saving. The
/// standard one is also what every summary is written after while there are no types.
/// </summary>
internal sealed class MeetingTypeDialog : Window
{
    private const double FieldWidth = 560;

    private readonly KritzelRuntime runtime;
    /// <summary>As it was when the window opened, or null for a new one.</summary>
    private readonly MeetingType? type;
    private readonly string shown;
    private readonly TextBox? name;
    private readonly TextBlock problem = Ui.Status(color: Ui.Caution);
    private readonly TextBox text;
    private readonly Button save;
    /// <summary>What a type that comes with kritzel says by itself, and the way back to it.</summary>
    private readonly string? original;
    private readonly Button? reset;

    /// <summary>Asks before something is lost. A test answers it.</summary>
    internal Func<string, string, bool> Confirm { get; set; }

    public MeetingTypeDialog(Window? owner, KritzelRuntime runtime, MeetingType? type)
    {
        this.runtime = runtime;
        this.type = type;
        Title = Ui.Caption(type is null ? T("New meeting type", "Neuer Meeting-Typ")
            : type.Id == MeetingTypes.Standard ? SettingsSchema.Find("summary.template")!.Label!
            : $"{T("Meeting type", "Meeting-Typ")}: {type.Name}");
        Owner = owner;
        Icon = App.WindowIcon;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Glass.Apply(this);
        Confirm = (message, caption) => MeetingTypesWindow.Ask(this, message, caption);

        var content = new StackPanel { Margin = new Thickness(20) };
        void Add(string label, FrameworkElement view, TextBox box, double above = 0)
        {
            var heading = Ui.Title(label);
            heading.Margin = new Thickness(0, above, 0, 6);
            System.Windows.Automation.AutomationProperties.SetName(box, label);
            content.Children.Add(heading);
            content.Children.Add(view);
        }
        if (type is not null && MeetingTypes.IsBuiltIn(type.Id)) original = MeetingTypeTexts.Shown(MeetingTypes.BuiltIn(type.Id));
        else
        {
            (var view, name) = Ui.Field("", FieldWidth);
            name.MaxLength = MeetingTypeTexts.LongestName;
            name.Text = type?.Name ?? "";
            Add(T("Name", "Name"), view, name);
            // Its line is there from the start, so nothing moves when it says something.
            problem.Margin = new Thickness(0, 4, 0, 0);
            problem.MinHeight = 16;
            System.Windows.Automation.AutomationProperties.SetLiveSetting(problem, System.Windows.Automation.AutomationLiveSetting.Polite);
            content.Children.Add(problem);
        }

        (var textView, text) = Ui.Field("", FieldWidth, multiline: true);
        text.Height = 320;
        text.MaxLength = MeetingTypeTexts.LongestText;
        shown = type is null ? Example : MeetingTypeTexts.Shown(type.Template);
        text.Text = shown;
        Add(T("Summary content", "Inhalt der Zusammenfassung"), textView, text, above: name is null ? 0 : 8);

        var headings = Ui.Detail(T("Put headings between double asterisks: **Tasks**", "Überschriften zwischen doppelte Sternchen setzen: **Aufgaben**"));
        headings.Margin = new Thickness(0, 10, 0, 0);
        content.Children.Add(headings);
        content.Children.Add(Ui.Detail(T("kritzel adds title / date / language and sticks to what was said", "kritzel ergänzt Titel / Datum / Sprache und bleibt beim Gesagten")));

        save = Ui.Button(T("Save", "Speichern"), Save, accent: true);
        var cancel = Ui.Button(T("Cancel", "Abbrechen"), Close);
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(8, 0, 0, 0);
        var decide = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        decide.Children.Add(save);
        decide.Children.Add(cancel);
        var buttons = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        if (original is not null)
        {
            // Only into the field, where it can be undone and is not saved yet.
            reset = Ui.Button(T("Reset", "Zurücksetzen"), () =>
            {
                text.SelectAll();
                text.SelectedText = original;
                text.CaretIndex = 0;
                text.ScrollToHome();
                text.Focus();
            });
            DockPanel.SetDock(reset, Dock.Left);
            buttons.Children.Add(reset);
        }
        buttons.Children.Add(decide);
        content.Children.Add(buttons);
        Content = content;

        if (name is not null) name.TextChanged += (_, _) => Check();
        text.TextChanged += (_, _) => Check();
        Check();
        Loaded += (_, _) => (type is null ? name! : text).Focus();
    }

    /// <summary>What a new type begins with, to be written over.</summary>
    private static string Example => T(
        """
        Summarize the workshop briefly, starting with the key results.

        **Results**
        - Each result in one sentence
        **Open questions**
        - Question and who will follow up
        **Tasks**
        - Task, owner, deadline
        """,
        """
        Den Workshop kurz zusammenfassen und die wichtigsten Ergebnisse zuerst nennen.

        **Ergebnisse**
        - Jedes Ergebnis in einem Satz
        **Offene Fragen**
        - Frage und wer sie klärt
        **Aufgaben**
        - Aufgabe, zuständige Person, Frist
        """);

    private bool Check()
    {
        var wrong = name is null ? null : MeetingTypeTexts.Check(name.Text, runtime.TemplatesFolder, type?.Id);
        problem.Text = wrong switch
        {
            TypeNameProblem.Characters => T("Don't use \\ / : * ? \" < > | or a dot at the start or end", "Keine Zeichen \\ / : * ? \" < > | und kein Punkt am Anfang oder Ende"),
            TypeNameProblem.Reserved => T("Reserved by Windows: choose another name", "Von Windows reserviert: anderen Namen wählen"),
            TypeNameProblem.Taken => T("Name already in use: choose another", "Name schon vergeben: anderen wählen"),
            _ => "",
        };
        if (reset is not null) reset.IsEnabled = !MeetingTypeTexts.Same(text.Text, original!);
        return save.IsEnabled = wrong is null && text.Text.Any(char.IsLetterOrDigit);
    }

    private void Save()
    {
        if (!Check()) return; // The name may have been taken since it was typed.
        var called = name?.Text.Trim() ?? type!.Id;
        if (type is not null)
        {
            var same = MeetingTypeTexts.Same(text.Text, shown);
            if (same && called == type.Id)
            {
                Close();
                return;
            }
            // Written elsewhere in the meantime: in a file, or by hand in the settings.
            var known = type.Id == MeetingTypes.Standard ? SettingsSchema.Find("summary.template")!.Label! : type.Name;
            if (runtime.MeetingTypes().FirstOrDefault(other => other.Id == type.Id) is { } now && !MeetingTypeTexts.Same(now, type)
                && !Confirm(T($"“{known}” was changed elsewhere. Replace it with this text?", $"„{known}“ wurde inzwischen an anderer Stelle geändert. Durch diesen Text ersetzen?"),
                    T("Type changed", "Typ geändert"))) return;
        }
        // Whole already, because only this window knows which language the template was in.
        var whole = MeetingTypeTexts.Whole(text.Text, type?.Template);
        if (Ui.TryUpdate(this, () => runtime.SaveMeetingType(type?.Id, called, whole))) Close();
    }
}

/// <summary>Every type of meeting there is, with how they work said once above them.</summary>
internal sealed class MeetingTypesWindow : Window
{
    private static MeetingTypesWindow? open;

    private readonly KritzelRuntime runtime;
    private readonly ContentControl list = new() { Focusable = false, VerticalAlignment = VerticalAlignment.Top };
    private IReadOnlyList<MeetingType> shown = [];

    public static string Label => T("Meeting types", "Meeting-Typen");

    /// <summary>Asks before something is lost. A test answers it.</summary>
    internal Func<string, string, bool> Confirm { get; set; }

    /// <summary>The one window for them, opened or brought to the front.</summary>
    public static void Open(KritzelRuntime runtime, Window? owner = null)
    {
        if (open is null)
        {
            open = new MeetingTypesWindow(runtime, owner);
            open.Closed += (_, _) => open = null;
            open.Show();
        }
        open.Activate();
    }

    public MeetingTypesWindow(KritzelRuntime runtime, Window? owner)
    {
        this.runtime = runtime;
        Title = Ui.Caption(Label);
        Owner = owner;
        Icon = App.WindowIcon;
        Width = 580;
        Height = 540;
        MinWidth = 480;
        MinHeight = 400;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Glass.Apply(this);
        Confirm = (message, caption) => Ask(this, message, caption);

        var how = new StackPanel { Margin = new Thickness(Ui.Gutter, 20, Ui.Gutter, 4) };
        string[] steps =
        [
            T("1. Each type sets what goes into the summary", "1. Ein Typ bestimmt den Inhalt der Zusammenfassung"),
            T("2. Describe what you want in your own words", "2. Gewünschten Inhalt in eigenen Worten beschreiben"),
            T("3. kritzel suggests a matching type after the call and you can change it", "3. kritzel schlägt nach dem Call den passenden Typ vor (änderbar)"),
        ];
        foreach (var step in steps) how.Children.Add(Ui.Title(step));

        var add = Ui.Button(T("Add…", "Hinzufügen…"), () => Edit(null));
        var close = Ui.Button(T("Close", "Schließen"), Close);
        close.IsCancel = true;
        close.Margin = new Thickness(8, 0, 0, 0);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(Ui.Gutter, 12, Ui.Gutter, 14) };
        footer.Children.Add(add);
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
        // The files behind the types can be changed outside of kritzel too.
        Activated += (_, _) => ShowList();
        ShowList();
    }

    internal static bool Ask(Window window, string message, string caption) => System.Windows.MessageBox.Show(window, message, Ui.Caption(caption),
        MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    private void OnSettingsChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(ShowList, DispatcherPriority.Normal);

    /// <summary>The type as it is by now, which may no longer be what the row was built from.</summary>
    private void Edit(string? id)
    {
        var type = id is null ? null : runtime.MeetingTypes().FirstOrDefault(type => type.Id == id);
        if (id is null || type is not null) new MeetingTypeDialog(this, runtime, type).ShowDialog();
        ShowList();
    }

    private void Remove(MeetingType type)
    {
        if (Confirm(T($"Remove “{type.Name}”?", $"„{type.Name}“ entfernen?"), T("Remove type", "Typ entfernen"))) Ui.TryUpdate(this, () => runtime.RemoveMeetingType(type.Id));
        ShowList();
    }

    private void ShowList()
    {
        var types = runtime.MeetingTypes();
        // Left alone while nothing changed, so the keyboard stays where it is.
        if (types.SequenceEqual(shown)) return;
        shown = types;
        list.Content = Ui.Box([.. types.Select(Row)]);
    }

    private Grid Row(MeetingType type)
    {
        var edit = Ui.Button(T("Edit", "Bearbeiten"), () => Edit(type.Id), small: true);
        return Ui.Row(null, Ui.Title(type.Name), null, MeetingTypes.IsBuiltIn(type.Id) ? [edit]
            : [Ui.Button(T("Remove", "Entfernen"), () => Remove(type), small: true), edit]);
    }
}
