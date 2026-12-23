using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using static Kritzel.Core.Localization.Localized;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace Kritzel.App;

/// <summary>
/// Settings in three tabs: General for recording, transcription and display with
/// the rarely needed rest folded under it, Notes for everything about the
/// summary, and Storage for where files go. Problems with config.json are said
/// once below all three.
/// </summary>
internal sealed class SettingsWindow : Window
{
    private readonly KritzelRuntime runtime;
    private readonly SetupForm general;
    private readonly SetupForm notes;
    private readonly StorageSettings storage;
    private readonly TextBlock problems = Ui.Status("", Ui.Caution);
    private readonly TabControl tabs = new() { Margin = new Thickness(12, 8, 12, 0) };

    public SettingsWindow(KritzelRuntime runtime)
    {
        this.runtime = runtime;
        // The same English word in both languages, as asked for: the window is
        // found by it in the taskbar and Alt+Tab whatever the interface speaks.
        Title = "kritzel - Settings";
        MinWidth = 700;
        MinHeight = 480;
        Ui.FitToWorkArea(this, 860, 820);
        Icon = App.WindowIcon;
        Glass.Apply(this);

        general = new SetupForm(runtime, FormScope.General);
        notes = new SetupForm(runtime, FormScope.Notes);
        storage = new StorageSettings(runtime);
        tabs.Items.Add(new TabItem { Header = T("General", "Allgemein"), Content = Ui.Scroll(general.View) });
        tabs.Items.Add(new TabItem { Header = T("Notes", "Notizen"), Content = Ui.Scroll(notes.View) });
        tabs.Items.Add(new TabItem { Header = T("Storage", "Ablage"), Content = Ui.Scroll(storage.View) });

        // The footer is there only while something is wrong with the file: the
        // file itself is named under General › Advanced, where it is looked for.
        problems.Margin = new Thickness(Ui.Gutter, 10, Ui.Gutter, 14);

        var root = new DockPanel();
        DockPanel.SetDock(problems, Dock.Bottom);
        root.Children.Add(problems);
        root.Children.Add(tabs);
        Content = root;

        runtime.SettingsChanged += OnSettingsChanged;
        Closed += (_, _) =>
        {
            runtime.SettingsChanged -= OnSettingsChanged;
            general.Detach();
            notes.Detach();
            storage.Detach();
        };
        ShowProblems();
        runtime.TrackSettingsOpened();
    }

    public void ShowTab(int index) => tabs.SelectedIndex = index;

    private void OnSettingsChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(ShowProblems);

    /// <summary>Said once, under all tabs, rather than at the top of one of them.</summary>
    private void ShowProblems()
    {
        var list = runtime.ConfigProblems;
        problems.Text = string.Join(Environment.NewLine, list.Select(problem => problem.Explanation));
        problems.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Explorer with config.json selected, or its folder while there is no file yet.</summary>
    internal static void RevealConfig(KritzelRuntime runtime)
    {
        if (System.IO.File.Exists(runtime.ConfigPath))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{runtime.ConfigPath}\"") { UseShellExecute = true });
        else
            KritzelRuntime.Open(System.IO.Path.GetDirectoryName(runtime.ConfigPath)!);
    }
}

/// <summary>
/// First run: the form's first-run page, with a footer that says what is still missing and a
/// way to leave it for later.
/// </summary>
internal sealed class SetupWindow : Window
{
    private readonly SetupForm form;
    private readonly TextBlock remaining = Ui.Status();

    public SetupWindow(KritzelRuntime runtime)
    {
        Title = T("kritzel - Setup", "kritzel - Einrichtung");
        MinWidth = 700;
        MinHeight = 480;
        Ui.FitToWorkArea(this, 860, 820);
        Icon = App.WindowIcon;
        Glass.Apply(this);

        form = new SetupForm(runtime, FormScope.FirstRun);
        var footer = new DockPanel { Margin = new Thickness(Ui.Gutter, 12, Ui.Gutter, 14) };
        var done = Ui.Button(T("Done", "Fertig"), async () =>
        {
            await runtime.CompleteSetupAsync();
            Close();
        }, accent: true);
        var later = Ui.Button(T("Later", "Später"), Close);
        later.Margin = new Thickness(8, 0, 0, 0);
        done.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(done, Dock.Right);
        DockPanel.SetDock(later, Dock.Right);
        footer.Children.Add(done);
        footer.Children.Add(later);
        footer.Children.Add(remaining);

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(Ui.Scroll(form.View));
        Content = root;

        form.StateChanged += (_, _) => ShowRemaining();
        Closed += (_, _) => form.Detach();
        ShowRemaining();
    }

    private void ShowRemaining()
    {
        var left = form.Outstanding();
        remaining.Text = left.Count == 0
            ? T("Everything is ready and stays changeable in Settings", "Alles ist bereit und bleibt in den Einstellungen änderbar")
            : T("To finish, set up ", "Zum Abschluss fehlt noch ") + string.Join(", ", left);
    }
}

/// <summary>The version, and where kritzel comes from: Amanu, whose MIT licence asks for the credit.</summary>
internal sealed class AboutWindow : Window
{
    public AboutWindow()
    {
        Title = T("kritzel - About", "kritzel - Info");
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = App.WindowIcon;
        Glass.Apply(this);
        var stack = new StackPanel { Margin = new Thickness(32, 24, 32, 24), MaxWidth = 380 };
        stack.Children.Add(new System.Windows.Controls.Image { Source = App.WindowIcon, Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Left });
        var name = Ui.Title("kritzel");
        name.FontSize = 20;
        name.FontWeight = FontWeights.SemiBold;
        name.Margin = new Thickness(0, 12, 0, 0);
        stack.Children.Add(name);
        stack.Children.Add(Ui.Detail($"Version {KritzelRuntime.AppVersion}"));
        var about = Ui.Detail(T("kritzel records your meetings and turns them into transcripts and summaries on this computer",
            "kritzel nimmt deine Meetings auf und macht daraus Transkripte und Zusammenfassungen auf diesem Rechner"));
        about.Margin = new Thickness(0, 12, 0, 0);
        stack.Children.Add(about);
        var origin = Ui.Detail(T("Based on Amanu by Samat Galimov and Andrew Jones under the MIT licence included with kritzel",
            "Basiert auf Amanu von Samat Galimov und Andrew Jones unter der MIT-Lizenz, die kritzel beiliegt"));
        origin.Margin = new Thickness(0, 12, 0, 0);
        stack.Children.Add(origin);
        var links = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        links.Children.Add(Ui.Link("Amanu", "https://github.com/gsamat/amanu"));
        stack.Children.Add(links);
        Content = stack;
    }
}
