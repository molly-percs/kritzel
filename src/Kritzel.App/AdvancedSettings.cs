using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using TextBox = System.Windows.Controls.TextBox;

namespace Kritzel.App;

/// <summary>
/// What a page adds to one section of the list: <paramref name="Head"/> in place
/// of its plain heading, and <paramref name="Tail"/> as more rows on its card.
/// </summary>
internal sealed record SectionAddition(UIElement? Head = null, IReadOnlyList<UIElement>? Tail = null);

/// <summary>
/// Settings drawn from <see cref="SettingsSchema"/> rather than by hand: the
/// window holds no list of its own, so the two cannot drift. Each section is a
/// heading over a card, as everywhere else in kritzel, and each row a label, its
/// control, and one line saying what it does; an empty field shows in grey what
/// happens when nothing is set.
/// </summary>
/// <remarks>
/// A value equal to its default is cleared rather than written, and an emptied
/// field means "unset": config.json then reads as the list of the person's own
/// decisions, and a default that improves in a later version still reaches them.
/// </remarks>
internal sealed class AdvancedSettings
{
    private readonly KritzelRuntime runtime;
    private readonly List<Action> refreshers = [];
    private readonly List<StackPanel> cards = [];
    private bool refreshing;

    public StackPanel View { get; } = new();

    public AdvancedSettings(KritzelRuntime runtime, IReadOnlyList<SettingSection> sections,
        IReadOnlyDictionary<string, SectionAddition>? additions = null)
    {
        this.runtime = runtime;
        foreach (var section in sections)
        {
            var addition = additions?.GetValueOrDefault(section.Id);
            var rows = new StackPanel();
            foreach (var entry in section.Entries) rows.Children.Add(Lined(Row(entry)));
            foreach (var extra in addition?.Tail ?? []) rows.Children.Add(Lined(extra));
            cards.Add(rows);
            var card = new GlassCard { Child = rows };
            card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, Ui.SectionGap) };
            stack.Children.Add(addition?.Head ?? Ui.Heading(section.Title));
            stack.Children.Add(card);
            View.Children.Add(stack);
        }
        // The last section ends the view; its gap would only push what follows away.
        if (View.Children.Count > 0) ((FrameworkElement)View.Children[^1]).Margin = new Thickness(0);
        runtime.SettingsChanged += OnSettingsChanged;
        runtime.ModelCatalog.Changed += OnSettingsChanged;
        Refresh();
    }

    /// <summary>A row with the hairline above it that a card draws between rows.</summary>
    private static StackPanel Lined(UIElement row)
    {
        var line = new StackPanel();
        line.Children.Add(new Border { Height = 1, Margin = new Thickness(16, 0, 0, 0) }.Brush(Border.BackgroundProperty, Brand.Divider));
        line.Children.Add(row);
        return line;
    }

    /// <summary>Only hairlines between visible rows, never one along the top edge of a card.</summary>
    private void Divide()
    {
        foreach (var rows in cards)
        {
            var first = true;
            foreach (StackPanel line in rows.Children)
            {
                var row = (FrameworkElement)line.Children[1];
                line.Visibility = row.Visibility;
                if (row.Visibility != Visibility.Visible) continue;
                line.Children[0].Visibility = first ? Visibility.Collapsed : Visibility.Visible;
                first = false;
            }
        }
    }

    public void Detach()
    {
        runtime.SettingsChanged -= OnSettingsChanged;
        runtime.ModelCatalog.Changed -= OnSettingsChanged;
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => View.Dispatcher.InvokeAsync(Refresh);

    /// <summary>The service whose model settings show, worked out once per refresh rather than once per row.</summary>
    private string summaryService = "auto";

    private void Refresh()
    {
        summaryService = runtime.SummaryService();
        refreshing = true;
        try { foreach (var refresh in refreshers) refresh(); }
        finally { refreshing = false; }
        // A row the summary service hides takes its hairline with it.
        Divide();
    }

    /// <summary>
    /// A row in the shape of this list, for a control a page builds itself: the
    /// label on the left, the control beside it, the help under both and anything
    /// more below that. Rows a page adds to a section then line up with the rest.
    /// </summary>
    internal static Grid Shaped(string label, FrameworkElement control, string help, UIElement? below = null) =>
        Shaped(Ui.Title(label), control, help, below);

    private static Grid Shaped(FrameworkElement label, FrameworkElement control, string help, UIElement? below = null)
    {
        var grid = new Grid { Margin = new Thickness(16, 12, 16, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition());

        label.Margin = new Thickness(0, 4, 16, 0);
        label.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(label);

        Grid.SetColumn(control, 1);
        grid.Children.Add(control);

        var words = Ui.Detail(help);
        words.MaxWidth = 600;
        words.HorizontalAlignment = HorizontalAlignment.Left;
        words.Margin = new Thickness(0, 4, 0, 0);
        Grid.SetRow(words, 1);
        Grid.SetColumnSpan(words, 2);
        grid.Children.Add(words);

        if (below is not null)
        {
            Grid.SetRow(below, 2);
            Grid.SetColumnSpan(below, 2);
            grid.Children.Add(below);
        }
        return grid;
    }

    private Grid Row(SettingEntry entry)
    {
        var label = Ui.Labelled(Ui.Title(entry.Label), entry.Details);
        var control = Control(entry);
        var model = SummaryOptions.ModelPaths.Contains(entry.Path);
        if (!model && (entry.Kind == SettingKind.Toggle || entry.Presets is not null)) control.HorizontalAlignment = HorizontalAlignment.Left;
        else if (control.MaxWidth < double.PositiveInfinity)
        {
            // A capped field centres itself in a wider column and stood out of
            // line with the dropdowns. A capped grid column keeps it at the left
            // edge and still lets it shrink with a narrow window.
            var cap = control.MaxWidth;
            control.MaxWidth = double.PositiveInfinity;
            var lane = new Grid();
            lane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = cap });
            lane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) });
            lane.Children.Add(control);
            control = lane;
        }
        var grid = Shaped(label, control, entry.NeedsRestart
            ? entry.Help + " " + T("from the next launch", "ab dem nächsten Start")
            : entry.Help);
        if (SettingsSchema.Governor(entry.Path) is { } governor)
        {
            // Greyed and locked while its switch is off, so it is plain which
            // settings that switch turns on.
            refreshers.Add(() =>
            {
                var on = runtime.GetValue(governor) is not JsonValue value || !value.TryGetValue<bool>(out var flag) || flag;
                grid.IsEnabled = on;
                grid.Opacity = on ? 1 : 0.45;
            });
        }
        if (entry.Path.StartsWith("summary.", StringComparison.Ordinal))
        {
            // Only the settings of the service that writes the notes, so nobody
            // sets an Ollama model and wonders why Claude's notes did not change.
            refreshers.Add(() =>
            {
                var shown = SummaryOptions.Visible(entry.Path, summaryService, runtime.Settings.Summary.UsesCompatibleOpenAi)
                            && (entry.Path != SummaryOptions.Effort || runtime.EffortApplies());
                grid.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            });
        }
        return grid;
    }

    // A setting with a sensible set of values is a dropdown, whatever it stores:
    // a blank box for "seconds" or a model ID left people guessing what to type.
    private FrameworkElement Control(SettingEntry entry) => entry.Kind switch
    {
        SettingKind.Toggle => Toggle(entry),
        SettingKind.List when entry.Path is ContextFilesPath or ContextFoldersPath => ContextSources(entry),
        SettingKind.List => Programs(entry),
        _ when SummaryOptions.ModelPaths.Contains(entry.Path) => ModelChoice(entry),
        _ when entry.Presets is not null => Choice(entry),
        _ => Text(entry),
    };

    private FrameworkElement Toggle(SettingEntry entry)
    {
        var toggle = Ui.Switch(entry.Label);
        refreshers.Add(() => toggle.IsChecked = runtime.GetValue(entry.Path)?.GetValue<bool>() == true);
        toggle.Click += (_, _) => Commit(entry, JsonValue.Create(toggle.IsChecked == true));
        return toggle;
    }

    private FrameworkElement Choice(SettingEntry entry)
    {
        var combo = new ComboBox { MinWidth = 240, MaxWidth = 420, DisplayMemberPath = nameof(SettingMenuItem.Label) };
        System.Windows.Automation.AutomationProperties.SetName(combo, entry.Label);
        // Rebuilt on each refresh: the line for an own value from the file comes
        // and goes with that value, and the labels follow the default.
        refreshers.Add(() =>
        {
            var (items, selected) = runtime.Menu(entry);
            combo.ItemsSource = items;
            combo.SelectedIndex = selected;
        });
        combo.SelectionChanged += (_, _) =>
        {
            if (refreshing || combo.SelectedItem is not SettingMenuItem item) return;
            if (runtime.Menu(entry).Selected == combo.SelectedIndex) return;
            Commit(entry, item.Store);
        };
        return combo;
    }

    /// <summary>
    /// A model picked from what the provider offers now, and from nothing else:
    /// a free-text field invited typos that only showed up as a failed summary
    /// after the next meeting. An id from config.json that the list lacks still
    /// appears as its own line, so nothing set by hand is lost. A line below says
    /// where the list came from.
    /// </summary>
    private FrameworkElement ModelChoice(SettingEntry entry)
    {
        var combo = new ComboBox
        {
            IsEditable = false,
            DisplayMemberPath = nameof(SettingMenuItem.Label),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        TextSearch.SetTextPath(combo, nameof(SettingMenuItem.Label));
        System.Windows.Automation.AutomationProperties.SetName(combo, entry.Label);
        var source = Ui.Detail("");
        source.Margin = new Thickness(0, 4, 0, 0);
        var stack = new StackPanel { MaxWidth = 420 };
        stack.Children.Add(combo);
        stack.Children.Add(source);
        var defaultId = entry.Path switch
        {
            SummaryOptions.ClaudeModel => SummarySettings.DefaultAnthropicModel,
            SummaryOptions.OpenAiModel => new SummarySettings().OpenAiModel,
            _ => new SummarySettings().OllamaModel,
        };
        refreshers.Add(() =>
        {
            // A hidden service's list is left unasked, so choosing Claude never
            // has kritzel knock on an Ollama or OpenAI server in the background.
            if (!SummaryOptions.Visible(entry.Path, summaryService, runtime.Settings.Summary.UsesCompatibleOpenAi)) return;
            var (items, selected, words) = runtime.ModelMenu(entry);
            source.Text = words;
            // An open list is left alone: one that arrives while the person looks
            // through it would move the line under the pointer.
            if (combo.IsDropDownOpen) return;
            combo.ItemsSource = items;
            combo.SelectedIndex = selected;
        });
        combo.SelectionChanged += (_, _) =>
        {
            if (refreshing || combo.SelectedItem is not SettingMenuItem item) return;
            if (JsonNode.DeepEquals(item.Store, SummaryOptions.Typed(Display(entry, runtime.GetValue(entry.Path)), defaultId))) return;
            Commit(entry, item.Store);
        };
        return stack;
    }

    private FrameworkElement Text(SettingEntry entry)
    {
        var multiline = entry.Kind is SettingKind.MultilineText or SettingKind.List;
        var narrow = entry.Kind is SettingKind.Number or SettingKind.Fraction;
        var (view, box) = Ui.Field(Placeholder(entry), narrow ? 140 : double.NaN, multiline);
        // Wide enough for a path or a URL, never wider than the column: a fixed
        // width ran past the window's right edge at 150% scaling.
        if (!narrow) view.MaxWidth = multiline ? 520 : 420;
        if (entry.Kind == SettingKind.List) box.MinHeight = 90;
        System.Windows.Automation.AutomationProperties.SetName(box, entry.Label);
        refreshers.Add(() =>
        {
            if (box.IsKeyboardFocusWithin) return;
            var value = runtime.GetValue(entry.Path);
            box.Text = Display(entry, value);
        });
        void Leave()
        {
            if (refreshing) return;
            var stored = Display(entry, runtime.GetValue(entry.Path));
            if (box.Text == stored) return;
            switch (Resolve(entry, box.Text))
            {
                case (true, JsonValue { } server) when KeyRouting.ServerSettings.Contains(entry.Path)
                                                     && !KeyRouting.AcceptableServer(server.ToString()):
                    SetupForm.RefuseServer(Ui.OwnerOf(View));
                    box.Text = stored;
                    break;
                case (true, var value):
                    Commit(entry, value);
                    break;
                default:
                    box.Text = stored;
                    break;
            }
        }
        box.LostKeyboardFocus += (_, _) => Leave();
        if (!multiline) box.KeyDown += (_, args) => { if (args.Key == Key.Enter) Leave(); };
        return view;
    }

    /// <summary>
    /// A list of programs, folded into one line that names the first few, which
    /// opens to the whole list with a button to take each one off. Below it, set
    /// apart, the button that opens Explorer to add one: the list ran to twenty
    /// chips at the level of the buttons, and nothing told the two apart. Nobody
    /// knows that Teams runs as ms-teams.exe; picking the program finds its name
    /// for them. The list shows what is in force, the built-in one included, so
    /// adding Webex to the call apps adds it to Zoom and Teams rather than
    /// replacing them.
    /// </summary>
    private FrameworkElement Programs(SettingEntry entry)
    {
        var icons = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        var summary = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        summary.SetResourceReference(TextBlock.ForegroundProperty, Ui.Primary);
        var chevron = new TextBlock { Text = "\uE70D", FontFamily = icons, FontSize = 10, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, Ui.Primary);
        var head = new DockPanel();
        DockPanel.SetDock(chevron, Dock.Right);
        head.Children.Add(chevron);
        head.Children.Add(summary);
        var toggle = new Button { Content = head, HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch };
        toggle.SetResourceReference(FrameworkElement.StyleProperty, "Brand.Button");
        toggle.Padding = new Thickness(12, 6, 12, 7);

        var rows = new StackPanel();
        var list = new Border { Child = new ScrollViewer { Content = rows, MaxHeight = 240, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(4), Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
        list.SetResourceReference(Border.BackgroundProperty, Brand.ControlFill);
        list.SetResourceReference(Border.BorderBrushProperty, Brand.ControlStroke);

        var add = Ui.Button(T("Add program…", "Programm hinzufügen…"), () => { }, accent: true, small: true);
        add.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new TextBlock { Text = "\uE710", FontFamily = icons, FontSize = 11, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = T("Add program…", "Programm hinzufügen…"), VerticalAlignment = VerticalAlignment.Center },
            },
        };
        var reset = Ui.Button(T("Standard list", "Standardliste"), () => { }, small: true);
        reset.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(add);
        buttons.Children.Add(reset);
        var empty = Ui.Detail(T("No programs yet", "Noch keine Programme"));
        var stack = new StackPanel { MaxWidth = 520 };
        stack.Children.Add(toggle);
        stack.Children.Add(list);
        stack.Children.Add(empty);
        stack.Children.Add(buttons);
        toggle.Click += (_, _) =>
        {
            var open = list.Visibility != Visibility.Visible;
            list.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = open ? "\uE70E" : "\uE70D";
        };

        List<string> Defaults() => (runtime.DefaultFor(entry.Path) as JsonArray)?.Select(item => item!.ToString()).ToList() ?? [];
        List<string> Current() => runtime.GetValue(entry.Path) is JsonArray stored && stored.Count > 0
            ? stored.Select(item => item!.ToString()).ToList()
            : Defaults();

        void Save(List<string> programs)
        {
            var standard = Defaults();
            var same = programs.Count == standard.Count && programs.Zip(standard).All(pair => string.Equals(pair.First, pair.Second, StringComparison.OrdinalIgnoreCase));
            Commit(entry, same || programs.Count == 0 ? null : new JsonArray([.. programs.Select(name => (JsonNode)JsonValue.Create(name)!)]));
        }

        void Show()
        {
            var programs = Current();
            var names = programs.Select(name => Path.GetFileNameWithoutExtension(name)).ToList();
            summary.Text = names.Count <= 3
                ? string.Join(", ", names)
                : T($"{string.Join(", ", names.Take(3))} and {names.Count - 3} more", $"{string.Join(", ", names.Take(3))} und {names.Count - 3} weitere");
            rows.Children.Clear();
            foreach (var name in programs)
            {
                var label = new TextBlock { Text = Path.GetFileNameWithoutExtension(name), VerticalAlignment = VerticalAlignment.Center, FontSize = 13, ToolTip = name };
                label.SetResourceReference(TextBlock.ForegroundProperty, Ui.Primary);
                var remove = new Button
                {
                    Content = new TextBlock { Text = "\uE711", FontFamily = icons, FontSize = 9 },
                    Background = System.Windows.Media.Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(6),
                    MinWidth = 0,
                    MinHeight = 0,
                    Cursor = Cursors.Hand,
                    ToolTip = T($"Remove {name}", $"{name} entfernen"),
                };
                System.Windows.Automation.AutomationProperties.SetName(remove, T($"Remove {name}", $"{name} entfernen"));
                remove.Click += (_, _) => Save(Current().Where(item => !string.Equals(item, name, StringComparison.OrdinalIgnoreCase)).ToList());
                var line = new DockPanel { Margin = new Thickness(8, 1, 2, 1) };
                DockPanel.SetDock(remove, Dock.Right);
                line.Children.Add(remove);
                line.Children.Add(label);
                rows.Children.Add(line);
            }
            toggle.Visibility = programs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (programs.Count == 0) list.Visibility = Visibility.Collapsed;
            empty.Visibility = programs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var standard = Defaults();
            reset.Visibility = standard.Count > 0 && runtime.GetValue(entry.Path) is JsonArray { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        }

        add.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = T("Choose a program", "Programm auswählen"),
                Filter = T("Programs", "Programme") + " (*.exe)|*.exe",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Multiselect = true,
            };
            if (dialog.ShowDialog(Ui.OwnerOf(View)) != true) return;
            var programs = Current();
            foreach (var file in dialog.FileNames)
            {
                var name = Path.GetFileName(file);
                if (!programs.Contains(name, StringComparer.OrdinalIgnoreCase)) programs.Add(name);
            }
            Save(programs);
        };
        reset.Click += (_, _) => Commit(entry, null);
        refreshers.Add(Show);
        return stack;
    }

    private const string ContextFilesPath = "summary.context_files";
    private const string ContextFoldersPath = "summary.context_folders";

    /// <summary>
    /// Background for the summary, as files copied into kritzel's data folder or
    /// as folders read at summary time, each shown as a chip with a button to
    /// take it off. A copied file is deleted with its chip: it is kritzel's own
    /// copy, and the original stays where it was.
    /// </summary>
    private FrameworkElement ContextSources(SettingEntry entry)
    {
        var folders = entry.Path == ContextFoldersPath;
        var chips = new WrapPanel();
        var add = Ui.Button(folders ? T("Add folders…", "Ordner hinzufügen…") : T("Add files…", "Dateien hinzufügen…"), () => { }, small: true);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 6, 0, 0);
        var empty = Ui.Detail(folders ? T("No folders yet", "Noch keine Ordner") : T("No files yet", "Noch keine Dateien"));
        var stack = new StackPanel { MaxWidth = 520 };
        stack.Children.Add(chips);
        stack.Children.Add(empty);
        stack.Children.Add(add);
        var store = Path.Combine(runtime.DataDirectory, "Kontext");

        List<string> Current() => runtime.GetValue(entry.Path) is JsonArray list
            ? list.Select(item => item?.ToString() ?? "").Where(item => item.Length > 0).ToList()
            : [];
        void Save(List<string> paths) =>
            Commit(entry, paths.Count == 0 ? null : new JsonArray([.. paths.Select(path => (JsonNode)JsonValue.Create(path)!)]));

        void Remove(string path)
        {
            Save(Current().Where(item => !string.Equals(item, path, StringComparison.OrdinalIgnoreCase)).ToList());
            if (folders || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(store), StringComparison.OrdinalIgnoreCase)) return;
            try { File.Delete(path); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }

        void Show()
        {
            var paths = Current();
            chips.Children.Clear();
            foreach (var path in paths)
            {
                var name = folders ? Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } leaf ? leaf : path : Path.GetFileName(path);
                chips.Children.Add(Chip(name, path, () => Remove(path)));
            }
            empty.Visibility = paths.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        add.Click += (_, _) =>
        {
            var owner = Ui.OwnerOf(View);
            var paths = Current();
            if (folders)
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = Ui.Caption(T("Context folders", "Kontextordner")),
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    Multiselect = true,
                };
                if (dialog.ShowDialog(owner) != true) return;
                foreach (var folder in dialog.FolderNames)
                    if (!paths.Contains(folder, StringComparer.OrdinalIgnoreCase)) paths.Add(folder);
            }
            else
            {
                var patterns = string.Join(";", SummaryContext.Extensions.Select(extension => "*" + extension));
                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = Ui.Caption(T("Context files", "Kontextdateien")),
                    Filter = T("Text and Word files", "Text- und Word-Dateien") + $" ({patterns})|{patterns}",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    Multiselect = true,
                };
                if (dialog.ShowDialog(owner) != true) return;
                try
                {
                    Directory.CreateDirectory(store);
                    foreach (var file in dialog.FileNames.Where(SummaryContext.Supported))
                    {
                        // A file added again under the same name replaces the
                        // older copy, which is how somebody updates a glossary.
                        var copy = Path.Combine(store, Path.GetFileName(file));
                        if (!string.Equals(Path.GetFullPath(file), Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
                            File.Copy(file, copy, overwrite: true);
                        if (!paths.Contains(copy, StringComparer.OrdinalIgnoreCase)) paths.Add(copy);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Ui.ShowError(owner, T("The file wasn’t added", "Die Datei wurde nicht hinzugefügt"), exception.Message);
                }
            }
            Save(paths);
        };
        refreshers.Add(Show);
        return stack;
    }

    /// <summary>A rounded label with a small cross that takes it off, the full path in its tooltip.</summary>
    private static Border Chip(string text, string tooltip, Action remove)
    {
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 };
        label.SetResourceReference(TextBlock.ForegroundProperty, Ui.Primary);
        var button = new Button
        {
            Content = new TextBlock { Text = "", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9 },
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4),
            Margin = new Thickness(4, 0, -2, 0),
            MinWidth = 0,
            MinHeight = 0,
            Cursor = Cursors.Hand,
            ToolTip = T($"Remove {text}", $"{text} entfernen"),
        };
        System.Windows.Automation.AutomationProperties.SetName(button, T($"Remove {text}", $"{text} entfernen"));
        button.Click += (_, _) => remove();
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(label);
        line.Children.Add(button);
        var chip = new Border { Child = line, Padding = new Thickness(10, 3, 6, 3), Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), ToolTip = tooltip };
        chip.SetResourceReference(Border.BackgroundProperty, Brand.ControlFill);
        chip.SetResourceReference(Border.BorderBrushProperty, Brand.ControlStroke);
        return chip;
    }

    private string Placeholder(SettingEntry entry) => runtime.DescribeDefault(entry);

    /// <summary>What the field shows: nothing when the value is the default, so the grey default can be read.</summary>
    private string Display(SettingEntry entry, JsonNode? value)
    {
        var fallback = runtime.DefaultFor(entry.Path);
        if (value is null || JsonNode.DeepEquals(value, fallback)) return "";
        return entry.Kind == SettingKind.List && value is JsonArray list
            ? string.Join(Environment.NewLine, list.Select(item => item?.ToString()))
            : value.ToString();
    }

    /// <summary>
    /// A control's contents in the schema's terms: a value to write, null to clear,
    /// or unusable — letters in a number field — which changes nothing.
    /// </summary>
    private static (bool Usable, JsonNode? Value) Resolve(SettingEntry entry, string raw)
    {
        var text = raw.Trim();
        switch (entry.Kind)
        {
            case SettingKind.Number:
                if (text.Length == 0) return (true, null);
                return int.TryParse(text, out var number) && number >= 0 ? (true, JsonValue.Create(number)) : (false, null);
            case SettingKind.Fraction:
                if (text.Length == 0) return (true, null);
                // A German keyboard types 0,3 as readily as 0.3; both mean the same share.
                return double.TryParse(text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var share)
                       && share is >= 0 and <= 1 ? (true, JsonValue.Create(share)) : (false, null);
            case SettingKind.List:
                var items = Lines(raw);
                return (true, items.Count == 0 ? null : new JsonArray([.. items.Select(item => (JsonNode)JsonValue.Create(item)!)]));
            default:
                return (true, text.Length == 0 ? null : JsonValue.Create(text));
        }
    }

    private static List<string> Lines(string text) =>
        text.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private void Commit(SettingEntry entry, JsonNode? value)
    {
        if (!Ui.TryUpdate(Ui.OwnerOf(View), () => runtime.SetValue(entry.Path, value))) Refresh();
    }
}
