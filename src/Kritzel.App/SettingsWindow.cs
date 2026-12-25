using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using static Kritzel.Core.Localization.Localized;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace Kritzel.App;

/// <summary>Settings in two tabs, with problems in config.json said once below both.</summary>
internal sealed class SettingsWindow : Window
{
    private readonly KritzelRuntime runtime;
    private SettingsForm general = null!;
    private SettingsForm notes = null!;
    private string spoken = "";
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

        BuildTabs();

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
        };
        ShowProblems();
    }

    public void ShowTab(int index) => tabs.SelectedIndex = index;

    /// <summary>Both tabs in the language of the moment, and scrolled to where they were.</summary>
    private void BuildTabs()
    {
        var (selected, scrolled) = (tabs.SelectedIndex, tabs.Items.OfType<TabItem>().Select(tab => ((ScrollViewer)tab.Content).VerticalOffset).ToArray());
        general?.Detach();
        notes?.Detach();
        tabs.Items.Clear();
        spoken = Code;
        general = new SettingsForm(runtime, SettingsPage.General);
        notes = new SettingsForm(runtime, SettingsPage.Notes);
        tabs.Items.Add(new TabItem { Header = T("General", "Allgemein"), Content = Ui.Scroll(general.View) });
        tabs.Items.Add(new TabItem { Header = T("Summary", "Zusammenfassung"), Content = Ui.Scroll(notes.View) });
        if (scrolled.Length == 0) return;
        tabs.SelectedIndex = selected;
        tabs.UpdateLayout();
        for (var index = 0; index < scrolled.Length; index++) ((ScrollViewer)((TabItem)tabs.Items[index]).Content).ScrollToVerticalOffset(scrolled[index]);
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        if (spoken != Code) BuildTabs();
        ShowProblems();
    });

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
    private readonly KritzelRuntime runtime;
    private SettingsForm form = null!;
    private TextBlock remaining = null!;
    private string spoken = "";

    public SetupWindow(KritzelRuntime runtime)
    {
        this.runtime = runtime;
        MinWidth = 700;
        MinHeight = 480;
        Ui.FitToWorkArea(this, 860, 820);
        Icon = App.WindowIcon;
        Glass.Apply(this);

        Build();
        runtime.SettingsChanged += OnSettingsChanged;
        Closed += (_, _) =>
        {
            runtime.SettingsChanged -= OnSettingsChanged;
            form.Detach();
        };
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        if (spoken != Code) Build();
    });

    private void Build()
    {
        form?.Detach();
        spoken = Code;
        Title = T("kritzel - Setup", "kritzel - Einrichtung");
        remaining = Ui.Status();
        form = new SettingsForm(runtime, SettingsPage.Setup);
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
        ShowRemaining();
    }

    private void ShowRemaining()
    {
        var left = form.Outstanding();
        remaining.Text = left.Count == 0
            ? T("Ready to use (changeable anytime in Settings)", "Einsatzbereit (jederzeit in den Einstellungen änderbar)")
            : T("Still required: ", "Noch erforderlich: ") + string.Join(" / ", left);
    }
}

/// <summary>The version, and where kritzel comes from: Amanu, whose MIT licence asks for the credit.</summary>
internal sealed class AboutWindow : Window
{
    public AboutWindow(KritzelRuntime runtime)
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
        var about = Ui.Detail(T("Local meeting recording with transcripts and summaries",
            "Lokale Meeting-Aufnahme mit Transkript und Zusammenfassung"));
        about.Margin = new Thickness(0, 12, 0, 0);
        stack.Children.Add(about);
        var origin = Ui.Detail(T("Based on Amanu by Samat Galimov and Andrew Jones (MIT license)",
            "Basiert auf Amanu von Samat Galimov und Andrew Jones (MIT-Lizenz)"));
        origin.Margin = new Thickness(0, 12, 0, 0);
        stack.Children.Add(origin);
        var links = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        links.Children.Add(Ui.Link("Amanu", "https://github.com/gsamat/amanu"));
        stack.Children.Add(links);
        var marks = Ui.Detail(T("Independent project, not affiliated with OpenAI, Anthropic or Google. Names and logos belong to their owners.",
            "Eigenständiges Projekt ohne Verbindung zu OpenAI, Anthropic oder Google. Namen und Logos gehören ihren Inhabern."));
        marks.Margin = new Thickness(0, 12, 0, 0);
        stack.Children.Add(marks);
        // The rare options no page shows: here rather than under the settings,
        // where nobody who only wants a setting has a use for a file.
        var config = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(T("Expert options (config.json)", "Expertenoptionen (config.json)")));
        config.Click += (_, _) => SettingsWindow.RevealConfig(runtime);
        stack.Children.Add(new TextBlock(config) { FontSize = 12, Margin = new Thickness(0, 12, 0, 0), ToolTip = runtime.ConfigPath });
        Content = stack;
    }
}
