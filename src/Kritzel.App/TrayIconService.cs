using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Kritzel.Core.Recording;
using static Kritzel.Core.Localization.Localized;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using Separator = System.Windows.Controls.Separator;

namespace Kritzel.App;

/// <summary>
/// The icon by the clock and its menu. A left click opens the window, as it does for every tray
/// icon on Windows; the right click opens the menu, drawn by WPF so it wears the
/// same Windows 11 style as the windows rather than the old WinForms one.
/// </summary>
internal sealed class TrayIconService : IDisposable
{
    private readonly KritzelRuntime runtime;
    private readonly System.Windows.Forms.NotifyIcon icon;
    private readonly Icon idleIcon;
    private readonly Icon recordingIcon;
    private readonly Icon pausedIcon;
    private readonly MenuItem stateItem = new() { IsEnabled = false };
    private readonly MenuItem recordItem = new();
    private readonly MenuItem pauseItem = new();
    private readonly MenuItem autoRecordItem = new() { IsCheckable = true };
    /// <summary>The lines whose words change with the language alone.</summary>
    private readonly List<(MenuItem Item, Func<string> Words)> named = [];
    private readonly ContextMenu menu = new();
    /// <summary>
    /// Setup is offered only until it was finished once: afterwards Settings opens
    /// the same choices, and two entries for one window had people wondering which
    /// was the right one.
    /// </summary>
    private readonly MenuItem setupItem;
    private readonly System.Windows.Threading.DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };

    public TrayIconService(KritzelRuntime runtime, StatusWindow window)
    {
        this.runtime = runtime;
        idleIcon = LoadIcon();
        recordingIcon = Badge(idleIcon, Brand.ToDrawing(Brand.Magenta));
        pausedIcon = Badge(idleIcon, Brand.ToDrawing(Brand.Orange));

        recordItem.Click += async (_, _) => await window.ToggleRecordingAsync();
        pauseItem.Click += async (_, _) => await window.TogglePauseAsync();
        autoRecordItem.Click += (_, _) =>
        {
            if (!Ui.TryUpdate(null, () => runtime.SetAutoRecord(autoRecordItem.IsChecked))) Refresh();
        };
        named.Add((autoRecordItem, () => T("Automatic call recording", "Automatische Call-Aufnahme")));
        menu.Items.Add(stateItem);
        menu.Items.Add(recordItem);
        menu.Items.Add(pauseItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(autoRecordItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(() => T("Open kritzel", "kritzel öffnen"), window.Reveal));
        menu.Items.Add(Item(() => T("Recordings folder", "Aufnahmeordner"), () =>
        {
            KritzelRuntime.Open(runtime.Settings.RecordingsDirectory);
        }));
        menu.Items.Add(Item(() => T("Recordings…", "Aufnahmen…"), App.ShowRecordings));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(() => T("Settings…", "Einstellungen…"), () => App.ShowSettings(0)));
        setupItem = Item(() => T("Setup…", "Einrichtung…"), App.ShowSetup);
        menu.Items.Add(setupItem);
        menu.Items.Add(Item(() => T("About kritzel", "Über kritzel"), App.ShowAbout));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(() => T("Quit", "Beenden"), () => _ = App.QuitAsync()));

        icon = new System.Windows.Forms.NotifyIcon { Icon = idleIcon, Text = "kritzel", Visible = runtime.Settings.TrayIcon };
        icon.MouseUp += (_, args) =>
        {
            if (args.Button == System.Windows.Forms.MouseButtons.Left) window.Dispatcher.Invoke(window.Reveal);
            else if (args.Button == System.Windows.Forms.MouseButtons.Right) window.Dispatcher.Invoke(OpenMenu);
        };

        runtime.StateChanged += OnChanged;
        runtime.SettingsChanged += OnChanged;
        clock.Tick += (_, _) => { if (runtime.State.IsRecording) Refresh(); };
        clock.Start();
        Refresh();
    }

    private MenuItem Item(Func<string> words, Action action)
    {
        var item = new MenuItem();
        named.Add((item, words));
        item.Click += (_, _) => action();
        return item;
    }

    private void OnChanged(object? sender, RecordingState e) => OnChanged(sender, EventArgs.Empty);

    private void OnChanged(object? sender, EventArgs e) => System.Windows.Application.Current.Dispatcher.InvokeAsync(Refresh);

    private void OpenMenu()
    {
        Refresh();
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
        // Windows closes a popup on an outside click only when it is in the
        // foreground, and a menu opened from the tray is not until it is told.
        if (PresentationSource.FromVisual(menu) is HwndSource source) SetForegroundWindow(source.Handle);
    }

    private void Refresh()
    {
        var state = runtime.State;
        var elapsed = state.StartedAt is { } started ? DateTimeOffset.Now - started : TimeSpan.Zero;
        var display = RecordingDisplay.From(state, elapsed);
        var problem = runtime.ConfigProblems.FirstOrDefault()?.Headline;
        stateItem.Header = state.IsPaused ? $"❙❙ {display.Heading} · {display.Elapsed}"
            : state.IsRecording ? $"● {display.Heading} · {display.Elapsed}"
            : problem ?? display.Heading;
        foreach (var (item, words) in named) item.Header = words();
        recordItem.Header = display.RecordAction;
        pauseItem.Header = display.PauseAction;
        pauseItem.IsEnabled = display.CanPause;
        autoRecordItem.IsChecked = runtime.Settings.AutoRecord.Enabled;
        setupItem.Visibility = runtime.IsSetupComplete ? Visibility.Collapsed : Visibility.Visible;
        icon.Visible = runtime.Settings.TrayIcon;
        icon.Icon = state.IsPaused ? pausedIcon : state.IsRecording ? recordingIcon : idleIcon;
        var tooltip = state.IsRecording ? $"kritzel – {display.Heading} ({display.Elapsed})" : $"kritzel – {display.Heading}";
        icon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
    }

    public void Dispose()
    {
        clock.Stop();
        runtime.StateChanged -= OnChanged;
        runtime.SettingsChanged -= OnChanged;
        icon.Visible = false;
        icon.Dispose();
        idleIcon.Dispose();
        recordingIcon.Dispose();
        pausedIcon.Dispose();
    }

    private static Icon LoadIcon()
    {
        var extracted = Environment.ProcessPath is { } path ? Icon.ExtractAssociatedIcon(path) : null;
        var result = (Icon)(extracted ?? SystemIcons.Application).Clone();
        extracted?.Dispose();
        return result;
    }

    /// <summary>The icon with a dot in its corner — magenta while recording, orange while paused.</summary>
    private static Icon Badge(Icon source, Color color)
    {
        using var bitmap = source.ToBitmap();
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var diameter = Math.Max(7, bitmap.Width / 2);
            var left = bitmap.Width - diameter;
            var top = bitmap.Height - diameter;
            graphics.FillEllipse(Brushes.White, left - 1, top - 1, diameter + 2, diameter + 2);
            using var brush = new SolidBrush(color);
            graphics.FillEllipse(brush, left, top, diameter, diameter);
        }
        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint handle);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint handle);
}
