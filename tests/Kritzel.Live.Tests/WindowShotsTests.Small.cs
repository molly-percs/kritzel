using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Kritzel.App;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>The small window in every state, and the windows for many words at once and for the types of meetings.</summary>
public sealed partial class WindowShotsTests
{
    private static void Press(DependencyObject root, params string[] words)
    {
        var button = Visible<Button>(root).First(button => words.Contains(Words(button)));
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    private static void Picture(List<string> failures, Window window, string name, bool dark, double scale = 1.5)
    {
        Settle(window);
        var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        Fits(failures, name, root);
        if (Environment.GetEnvironmentVariable("KRITZEL_SHOTS") is { Length: > 0 } shots) Save(root, Path.Combine(shots, $"{name}.png"), Brand.Backdrop(dark), scale);
    }

    [Fact]
    public void The_small_window_lays_out_in_every_state()
    {
        var failures = new List<string>();
        WindowThread.Run(() => WithRuntime(runtime => InEveryLook((language, dark) =>
        {
            var look = In(language, dark);
            var window = (StatusWindow)Themed(new StatusWindow(runtime), dark);
            window.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/kritzel;component/Assets/kritzel.ico"));
            window.Show();
            // What is set by hand below would be put right again every second.
            StatusField<DispatcherTimer>(window, "clock").Stop();
            Picture(failures, window, $"small-idle-{look}", dark);
            Picture(failures, window, $"small-idle-{look}-large", dark, scale: 4);

            // The pointer cannot be sent there, so the parts are given what it gives them.
            void Under(Control part, object fill)
            {
                var face = (Border)part.Template.FindName("Face", part);
                if (fill is string key) face.SetResourceReference(Border.BackgroundProperty, key);
                else face.Background = (Brush)fill;
            }
            var rows = StatusField<StackPanel>(window, "places").Children.OfType<Button>().ToArray();
            Under(rows[0], Brand.InsetHover);
            Under(rows[^1], Brand.InsetHover);
            Under((Button)window.Template.FindName("Close", window), new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)));
            Picture(failures, window, $"small-hover-{look}", dark, scale: 4);

            // As it stands while a call is recorded, with its text.
            StatusField<FrameworkElement>(window, "dot").Visibility = Visibility.Collapsed;
            StatusField<FrameworkElement>(window, "bars").Visibility = Visibility.Visible;
            StatusField<TextBlock>(window, "state").Text = T(language, "Recording", "Aufnahme läuft");
            StatusField<TextBlock>(window, "decision").Text = "12:34 · Call in Teams";
            StatusField<Button>(window, "record").Content = T(language, "Stop recording", "Aufnahme beenden");
            StatusField<Button>(window, "pause").Visibility = Visibility.Visible;
            StatusField<TextBlock>(window, "liveReveal").Visibility = Visibility.Visible;
            Picture(failures, window, $"small-recording-{look}", dark);
            StatusField<Grid>(window, "livePanel").Visibility = Visibility.Visible;
            StatusField<RichTextBox>(window, "liveText").Document.Blocks.Add(new Paragraph(new Run("Der neue Webshop geht am 12. Januar online, wenn die Texte bis dahin stehen.")));
            Picture(failures, window, $"small-live-{look}", dark);
            window.AllowClose();
            window.Close();
        })));
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        static string T(InterfaceLanguage language, string english, string german) => language == InterfaceLanguage.German ? german : english;
    }

    [Fact]
    public void Many_words_are_imported_at_once_and_none_is_overwritten()
    {
        var failures = new List<string>();
        WindowThread.Run(() => InEveryLook((language, dark) => WithRuntime(runtime =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var look = In(language, dark);
            var german = language == InterfaceLanguage.German;
            string Say(string english, string inGerman) => german ? inGerman : english;
            runtime.SetWord(null, new WordChange("Volt eris", "Voltaeris"));
            runtime.SetWord(null, new WordChange("", "Tarabela"));

            var list = Themed(new DictionaryWindow(runtime, null), dark);
            list.Show();
            Picture(failures, list, $"import-0-list-{look}", dark);
            var dialog = (WordImportDialog)Themed(new WordImportDialog(null, runtime), dark);
            dialog.Show();
            Settle(dialog);
            var box = Field<TextBox>(dialog, "box");
            var state = Field<TextBlock>(dialog, "state");
            var add = Field<Button>(dialog, "add");
            Assert.True(box.AcceptsReturn);
            Assert.False(add.IsEnabled);
            Assert.False(add.IsDefault);
            Assert.Equal("", state.Text);
            Picture(failures, dialog, $"import-1-empty-{look}", dark);
            var size = (dialog.ActualWidth, dialog.ActualHeight);

            // Pasted: two new ones, one of them twice, two known ones and a line that is none.
            box.SelectedText = "Lindqvist\r\nCloud Code = Claude Code\r\nLindqvist\r\nVolt eris=Something else\r\nTarabela\r\n→ ???";
            Settle(dialog);
            Assert.Equal(Say("2 new / 2 already saved / 1 skipped", "2 neu / 2 schon vorhanden / 1 übersprungen"), state.Text);
            Assert.Equal(Say("Add 2 entries", "2 Einträge hinzufügen"), add.Content);
            Assert.Equal((1, 1), (runtime.Settings.Transcription.Corrections.Count, runtime.Settings.Transcription.Words.Count));

            // A file fills the field and nothing else, also one that another program has open.
            var path = Path.Combine(runtime.DataDirectory, "words.csv");
            File.WriteAllText(path, "Falsch;Richtig\r\nCloud Code;Claude Code\r\nVolt eris;Something else\r\n;Lindqvist\r\n" + string.Concat(Enumerable.Range(1, 1000).Select(number => $"mis heard {number};Word{number}\r\n")));
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                var limit = dialog.LoadAsync(path);
                Until(dialog, () => limit.IsCompleted);
                Assert.StartsWith("Cloud Code = Claude Code", box.Text);
                Assert.Equal(Say("Limit: 1,000 entries per import", "Maximal 1.000 Einträge pro Import"), state.Text);
            }
            Picture(failures, dialog, $"import-3-limit-{look}", dark);
            File.WriteAllText(path, "Falsch;Richtig\r\nCloud Code;Claude Code\r\nVolt eris;Something else\r\n;Lindqvist\r\n" + string.Concat(Enumerable.Range(1, 40).Select(number => $"mis heard {number};Word{number}\r\n")));
            var load = dialog.LoadAsync(path);
            Until(dialog, () => load.IsCompleted);
            Assert.Equal(Say("42 new / 1 already saved", "42 neu / 1 schon vorhanden"), state.Text);
            Assert.Equal((1, 1), (runtime.Settings.Transcription.Corrections.Count, runtime.Settings.Transcription.Words.Count));
            Picture(failures, dialog, $"import-2-filled-{look}", dark);

            // What cannot be read says why, and leaves the field alone.
            var kept = box.Text;
            void Refused(string name, string text, string reason)
            {
                var file = Path.Combine(runtime.DataDirectory, name);
                if (text.Length > 0) File.WriteAllText(file, text);
                var refused = dialog.LoadAsync(file);
                Until(dialog, () => refused.IsCompleted);
                Assert.Equal(reason, state.Text);
                Assert.Equal(kept, box.Text);
                Settle(dialog);
                Assert.Equal(size, (dialog.ActualWidth, dialog.ActualHeight));
            }
            Refused("missing.csv", "", Say("Can't open file: close it in other apps or check access", "Datei lässt sich nicht öffnen: erst schließen oder Zugriff prüfen"));
            Refused("empty.txt", "\r\n", Say("No entries found: check the file or first sheet", "Keine Einträge gefunden: Inhalt oder erstes Tabellenblatt prüfen"));
            Refused("words.pdf", "%PDF", Say("Unsupported file type: choose .xlsx / .csv / .txt", "Falsches Dateiformat: .xlsx / .csv / .txt wählen"));
            Refused("words.xlsx", "no zip", Say("File is damaged or unreadable: save again or choose another", "Datei beschädigt oder unlesbar: neu speichern oder andere wählen"));
            Picture(failures, dialog, $"import-4-refused-{look}", dark);
            Assert.True(add.IsEnabled);

            var saved = 0;
            runtime.SettingsChanged += (_, _) => saved++;
            Press(dialog, Say("Add 42 entries", "42 Einträge hinzufügen"));
            Assert.False(dialog.IsVisible);
            Assert.Equal(1, saved);
            var transcription = runtime.Settings.Transcription;
            Assert.Equal("Voltaeris", transcription.Corrections["Volt eris"]);
            Assert.Equal("Claude Code", transcription.Corrections["Cloud Code"]);
            Assert.Equal((42, 2), (transcription.Corrections.Count, transcription.Words.Count));
            Until(list, () => Visible<TextBlock>(list).Any(text => text.Text == "Cloud Code = Claude Code"));
            list.Close();
        })));
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void The_types_of_meetings_are_written_in_a_window_of_their_own()
    {
        var failures = new List<string>();
        WindowThread.Run(() => InEveryLook((language, dark) => WithRuntime(runtime =>
        {
            var look = In(language, dark);
            var german = language == InterfaceLanguage.German;
            string Say(string english, string inGerman) => german ? inGerman : english;
            string[] edit = ["Edit", "Bearbeiten"], reset = ["Reset", "Zurücksetzen"], remove = ["Remove", "Entfernen"], save = ["Save", "Speichern"];
            var window = (MeetingTypesWindow)Themed(new MeetingTypesWindow(runtime, null), dark);
            window.Show();
            Settle(window);
            int Count(string[] words) => Visible<Button>(window).Count(button => words.Contains(Words(button)));
            Assert.Equal((4, 0), (Count(edit), Count(remove)));
            // Looking writes nothing.
            Assert.False(Directory.Exists(runtime.TemplatesFolder));
            // Nobody has to know that there are files.
            Assert.DoesNotContain(Visible<TextBlock>(window), text => text.Text.Contains("Markdown", StringComparison.OrdinalIgnoreCase) || text.Text.Contains(".md", StringComparison.Ordinal) || text.Text.Contains('\\'));
            Picture(failures, window, $"types-1-list-{look}", dark);

            MeetingTypeDialog Open(string? id)
            {
                var type = id is null ? null : runtime.MeetingTypes().Single(type => type.Id == id);
                var dialog = (MeetingTypeDialog)Themed(new MeetingTypeDialog(null, runtime, type), dark);
                dialog.Show();
                Settle(dialog);
                return dialog;
            }

            // A built-in type opened and saved as it was stays without a file.
            var dialog = Open(MeetingTypes.Client);
            var text = Field<TextBox>(dialog, "text");
            Assert.DoesNotContain("Meetingtitel", text.Text);
            Assert.Null(typeof(MeetingTypeDialog).GetField("name", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(dialog));
            Assert.False(Visible<Button>(dialog).Single(button => reset.Contains(Words(button))).IsEnabled);
            Picture(failures, dialog, $"types-2-edit-{look}", dark);
            Press(dialog, save);
            Assert.False(dialog.IsVisible);
            Assert.False(Directory.Exists(runtime.TemplatesFolder));

            // Changed, it is used from now on, and can be reset.
            dialog = Open(MeetingTypes.Client);
            Field<TextBox>(dialog, "text").Text = "Nur die Zusagen an den Kunden.\r\n\r\n**Zusagen**\r\n- Zusage und Frist";
            Press(dialog, save);
            Assert.Contains("Nur die Zusagen", runtime.MeetingTypes().Single(type => type.Id == MeetingTypes.Client).Template);
            Show(window);
            Assert.Equal((4, 0), (Count(edit), Count(remove)));

            // The way back is in the same window. It fills the field, and counts once it is saved.
            dialog = Open(MeetingTypes.Client);
            text = Field<TextBox>(dialog, "text");
            Assert.StartsWith("Nur die Zusagen", text.Text);
            Press(dialog, reset);
            Assert.True(MeetingTypeTexts.Same(MeetingTypeTexts.Shown(MeetingTypes.BuiltIn(MeetingTypes.Client)), text.Text));
            Settle(dialog);
            Assert.False(Visible<Button>(dialog).Single(button => reset.Contains(Words(button))).IsEnabled);
            Assert.True(File.Exists(Path.Combine(runtime.TemplatesFolder, "client.md")));
            Press(dialog, save);
            Assert.False(File.Exists(Path.Combine(runtime.TemplatesFolder, "client.md")));

            // One of one's own, which starts with an example and needs a name.
            dialog = Open(null);
            var name = Field<TextBox>(dialog, "name");
            var problem = Field<TextBlock>(dialog, "problem");
            var keep = Field<Button>(dialog, "save");
            var height = dialog.ActualHeight;
            Assert.False(keep.IsEnabled);
            Assert.DoesNotContain(Visible<Button>(dialog), button => reset.Contains(Words(button)));
            Assert.Equal("", problem.Text);
            Assert.Contains("**", Field<TextBox>(dialog, "text").Text);
            Picture(failures, dialog, $"types-3-new-{look}", dark);
            foreach (var (typed, reason) in new[]
            {
                ("Q&A / Demo", Say("Don't use \\ / : * ? \" < > | or a dot at the start or end", "Keine Zeichen \\ / : * ? \" < > | und kein Punkt am Anfang oder Ende")),
                ("con", Say("Reserved by Windows: choose another name", "Von Windows reserviert: anderen Namen wählen")),
                ("Interview", Say("Name already in use: choose another", "Name schon vergeben: anderen wählen")),
            })
            {
                name.Text = typed;
                Settle(dialog);
                Assert.Equal(reason, problem.Text);
                Assert.False(keep.IsEnabled);
                Assert.Equal(height, dialog.ActualHeight);
            }
            Picture(failures, dialog, $"types-4-name-{look}", dark);
            name.Text = "Workshop";
            Press(dialog, save);
            Assert.True(File.Exists(Path.Combine(runtime.TemplatesFolder, "Workshop.md")));
            Show(window);
            Assert.Equal((5, 1), (Count(edit), Count(remove)));
            // The same action stands in the same place in every row, and the one that takes away is left of it.
            Assert.Equal([1, 5], ButtonColumns((FrameworkElement)VisualTreeHelper.GetChild(window, 0)).Select(column => column.Count()).Order());
            Assert.Single(Visible<Button>(window).Where(button => edit.Contains(Words(button))).Select(button => (button.TranslatePoint(default, window).X, button.ActualWidth)).Distinct());
            Assert.True(Visible<Button>(window).Single(button => remove.Contains(Words(button))).TranslatePoint(default, window).X < Visible<Button>(window).First(button => edit.Contains(Words(button))).TranslatePoint(default, window).X);
            Picture(failures, window, $"types-5-changed-{look}", dark);

            // Changed elsewhere while it was open: asked, and left alone when the answer is no.
            dialog = Open("Workshop");
            var asked = new List<string>();
            var answer = false;
            dialog.Confirm = (message, _) => { asked.Add(message); return answer; };
            Field<TextBox>(dialog, "text").Text = "Mine\r\n**Mine**";
            File.WriteAllText(Path.Combine(runtime.TemplatesFolder, "Workshop.md"), "Theirs");
            Press(dialog, save);
            Assert.Equal(Say("“Workshop” was changed elsewhere. Replace it with this text?", "„Workshop“ wurde inzwischen an anderer Stelle geändert. Durch diesen Text ersetzen?"), Assert.Single(asked));
            Assert.True(dialog.IsVisible);
            Assert.Equal("Theirs", File.ReadAllText(Path.Combine(runtime.TemplatesFolder, "Workshop.md")));
            answer = true;
            Press(dialog, save);
            Assert.False(dialog.IsVisible);
            Assert.Contains("Mine", File.ReadAllText(Path.Combine(runtime.TemplatesFolder, "Workshop.md")));

            // Taking one away is asked about first.
            Show(window);
            asked.Clear();
            window.Confirm = (message, _) => { asked.Add(message); return answer; };
            answer = false;
            Press(window, remove);
            Assert.Single(asked);
            Assert.Equal((5, 1), (Count(edit), Count(remove)));
            answer = true;
            Press(window, remove);
            Settle(window);
            Assert.Equal((4, 0), (Count(edit), Count(remove)));
            Assert.Empty(Directory.GetFiles(runtime.TemplatesFolder));

            // The standard one is a setting and not a file.
            dialog = Open(MeetingTypes.Standard);
            Picture(failures, dialog, $"types-6-standard-{look}", dark);
            Field<TextBox>(dialog, "text").Text += "\r\n**Extra**\r\n- Noch etwas";
            Picture(failures, dialog, $"types-7-standard-changed-{look}", dark);
            Press(dialog, save);
            Assert.Contains("**Extra**", runtime.Settings.Summary.Template);
            Assert.Empty(Directory.GetFiles(runtime.TemplatesFolder));
            dialog = Open(MeetingTypes.Standard);
            Press(dialog, reset);
            Assert.NotNull(runtime.Settings.Summary.Template);
            Press(dialog, save);
            Assert.Null(runtime.Settings.Summary.Template);
            window.Close();

            // As when somebody comes back to the window.
            static void Show(MeetingTypesWindow window)
            {
                typeof(MeetingTypesWindow).GetMethod("ShowList", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null);
                Settle(window);
            }
        })));
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>Real widths and edges: of every page of the settings, in both languages, and after the language is changed in the open window.</summary>
    [Fact]
    public void Buttons_one_under_another_are_as_wide_as_the_widest_of_them()
    {
        var failures = new List<string>();
        WindowThread.Run(() => WithRuntime(runtime =>
        {
            runtime.Update(settings =>
            {
                settings.Summary.Enabled = true;
                settings.Summary.Backend = "ollama";
                settings.Export.Folder = @"C:\Copies";
            });
            Button[] One(FrameworkElement root, string name)
            {
                Fits(failures, name, root);
                var buttons = Assert.Single(ButtonColumns(root)).ToArray();
                Assert.True(buttons.Select(Words).Distinct().Count() > 1, name);
                double Wanted(Button button)
                {
                    var alone = Ui.Button(Words(button), () => { });
                    alone.Style = button.Style;
                    alone.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    return alone.DesiredSize.Width;
                }
                Assert.Equal(buttons.Max(Wanted), buttons[0].ActualWidth, 1.0);
                return buttons;
            }
            InEveryLook((language, dark) =>
            {
                foreach (var page in new[] { SettingsPage.General, SettingsPage.Notes })
                {
                    var form = new SettingsForm(runtime, page);
                    var host = new Border { Width = 860 - 24 - 18, Child = form.View };
                    var window = Themed(new Window { Width = 860, Height = 600, Content = new Canvas { Children = { host } } }, dark);
                    window.Show();
                    Settle(window);
                    One(host, $"{page} {In(language, dark)}");
                    window.Content = null;
                    window.Close();
                    form.Detach();
                }
            });
            var before = Localized.Current;
            try
            {
                Localized.Current = InterfaceLanguage.German;
                var window = Themed(new SettingsWindow(runtime), dark: false);
                window.Show();
                Settle(window);
                var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
                Assert.Contains("Verwalten…", One(root, "open, German").Select(Words));
                runtime.Update(settings => settings.InterfaceLanguage = "en");
                Localized.Current = InterfaceLanguage.English;
                Until(window, () => Visible<Button>(root).Any(button => Words(button) == "Manage…"));
                Settle(window);
                Assert.Contains("Manage…", One(root, "open, English").Select(Words));
                window.Close();
            }
            finally { Localized.Current = before; }

            runtime.SetWord(null, new WordChange("Volt eris", "Voltaeris"));
            runtime.SetWord(null, new WordChange("", "Tarabela"));
            var list = Themed(new DictionaryWindow(runtime, null), dark: false);
            list.Show();
            Settle(list);
            var lines = (FrameworkElement)VisualTreeHelper.GetChild(list, 0);
            Fits(failures, "dictionary", lines);
            Assert.Equal([2, 2], ButtonColumns(lines).Select(column => column.Count()));
            Assert.All(ButtonColumns(lines), column => Assert.Single(column.Select(Words).Distinct()));
            list.Close();
        }));
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void The_export_lays_out_in_every_choice()
    {
        var failures = new List<string>();
        WindowThread.Run(() => WithRuntime(runtime => InEveryLook((language, dark) =>
        {
            foreach (var choice in Enum.GetValues<Kritzel.Core.Configuration.ExportChoice>())
            {
                runtime.Update(settings =>
                {
                    settings.UserName = "Sam Example";
                    settings.Export.Folder = @"C:\Users\Sam\OneDrive\Meetings";
                    settings.Export.OneNoteSection = "Arbeit > Meetings";
                    Kritzel.Core.Configuration.Export.ApplyTo(choice, settings);
                });
                var form = new SettingsForm(runtime, SettingsPage.General, new SettingsForm.Surroundings
                {
                    OneNoteInstalled = () => true, OneNoteSections = () => Task.FromResult<IReadOnlyList<string>>(["Arbeit > Meetings"]),
                });
                var host = new Border { Width = 860 - 24 - 18, Child = form.View };
                var window = Themed(new Window { Width = 860, Height = 600, Content = new Canvas { Children = { host } } }, dark);
                window.Show();
                Settle(window);
                Fits(failures, $"{choice} {In(language, dark)}", host);
                if (Environment.GetEnvironmentVariable("KRITZEL_SHOTS") is { Length: > 0 } shots)
                    Save(host, Path.Combine(shots, $"export-{choice.ToString().ToLowerInvariant()}-{In(language, dark)}.png"), Brand.Backdrop(dark), scale: 1);
                window.Content = null;
                window.Close();
                form.Detach();
            }
        })));
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
