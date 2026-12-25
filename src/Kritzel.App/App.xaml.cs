using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kritzel.App.Guest;
using Kritzel.App.Speech;
using Kritzel.Core.Localization;
using Velopack;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

public partial class App : System.Windows.Application
{
    private const string InstanceName = "Local\\kritzel.SingleInstance";
    private const string DoorbellName = "Local\\kritzel.ShowWindow";

    private static KritzelRuntime? runtime;
    private static StatusWindow? status;
    private static TrayIconService? tray;
    private static DockController? dock;
    private static GuestCoordinator? guest;
    private static RecordingsWindow? recordings;
    private static SettingsWindow? settings;
    private static SetupWindow? setup;
    private static UpdateService? updates;
    private Mutex? instance;
    private EventWaitHandle? doorbell;

    public static ImageSource? WindowIcon { get; private set; }

    [STAThread]
    private static void Main()
    {
        var arguments = Environment.GetCommandLineArgs()[1..];
        if ((SpeechWorker.Run(arguments) ?? VoicesWorker.Run(arguments)) is { } code)
        {
            Environment.ExitCode = code;
            return;
        }
        // An update replaces current\kritzel.exe under the same path, and Explorer
        // keys its icon cache on that path: without being told, the taskbar and
        // the shortcuts keep the icon of the version before.
        VelopackApp.Build()
            .OnAfterInstallFastCallback(_ => RefreshShellIcons())
            .OnAfterUpdateFastCallback(_ => RefreshShellIcons())
            .Run();
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // One kritzel per person. Opening it again — from Start, or the installer's
        // shortcut — rings the running one, which shows its window: with both
        // icons off, that is the only way back to it.
        var scope = "";
#if DEBUG
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KRITZEL_TEST_DATA"))) scope = ".LiveTest";
#endif
        instance = new Mutex(initiallyOwned: true, InstanceName + scope, out var first);
        doorbell = new EventWaitHandle(false, EventResetMode.AutoReset, DoorbellName + scope);
        if (!first)
        {
            // Opened from Start or Explorer, this process may bring a window to
            // the front; the running one, in the background, may not. Handing
            // the right over first is what lets its window come forward rather
            // than only flash on the taskbar.
            AllowSetForegroundWindow(-1);
            doorbell.Set();
            Shutdown();
            return;
        }

        // Whatever one click throws is said and survived: a recorder that dies on
        // a button in the Recordings window takes the meeting in progress with it.
        // What reaches this handler may as well come from work in the background,
        // a continuation after an export or a summary, as from a click; a modal
        // box in the middle of a meeting is not the place for either. Once the
        // runtime is there it goes to the notice at the screen edge and the log,
        // and only a failure during start, before there is a bar, still asks.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            if (runtime is { } current) current.Notify("kritzel", args.Exception.Message, NotificationKind.Error);
            else Ui.ShowError(null, "kritzel", args.Exception.Message);
            WriteCrashLog(args.Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            args.SetObserved();
            WriteCrashLog(args.Exception);
        };

#pragma warning disable WPF0001 // The Fluent theme is marked for evaluation in .NET 10; it is the Windows 11 look for WPF.
        ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001
        BrandTheme.Apply(this);
        SmoothScroll.Register();
        base.OnStartup(e);
        WindowIcon = LoadIcon();
        runtime = KritzelRuntime.Create();
        BrandTheme.Choose(runtime.Settings.Appearance);
        var spoken = Localized.Current;
        runtime.SettingsChanged += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (runtime is null) return;
            BrandTheme.Choose(runtime.Settings.Appearance);
            if (spoken == Localized.Current) return;
            spoken = Localized.Current;
            ReopenInNewLanguage();
        });
        var background = e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase);

        status = new StatusWindow(runtime);
        MainWindow = status;
        tray = new TrayIconService(runtime, status);
        guest = GuestFor(runtime);
        dock = new DockController(runtime, guest);
        ListenForDoorbell();

        // Started at sign-in, kritzel stays out of the way when its tray icon is
        // there to find it by; otherwise the window is the only way in.
        if (!runtime.IsSetupComplete && !background) ShowSetup();
        else if (!background || !runtime.Settings.TrayIcon) status.Reveal();
        if (runtime.RecoveredSessionCount > 0)
            runtime.Notify("kritzel", T($"{runtime.RecoveredSessionCount} interrupted recording(s) recovered",
                $"{runtime.RecoveredSessionCount} unterbrochene Aufnahme(n) wiederhergestellt"), NotificationKind.Information);
        _ = runtime.StartAsync();
        updates = new UpdateService(runtime);
        updates.Start();
    }

    /// <summary>What brings the kritzel-Bot in, once somebody has switched it on and presses its button.</summary>
    private static GuestCoordinator GuestFor(KritzelRuntime runtime)
    {
        var coordinator = new GuestCoordinator(runtime.RecordingForGuest(), () => runtime.Settings, runtime.DataDirectory, () => new OpenCallFinder().FindAsync);
        coordinator.Failed += (_, exception) => runtime.Notify(
            T("Bot sync error", "Bot-Synchronisierung fehlgeschlagen"), exception.Message, NotificationKind.Error);
        // What a crash left of a guest's browser; there is nothing to do where no guest ever was.
        _ = Task.Run(() => GuestProfile.ClearLeftovers(runtime.DataDirectory));
        return coordinator;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    // The same notice an installer sends after changing an icon: Explorer drops
    // the icons it holds and reads them again, the new one included.
    private static void RefreshShellIcons() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    internal static void WriteCrashLog(Exception exception)
    {
        try
        {
            var path = Path.Combine(KritzelRuntime.DefaultDataDirectory, "errors.log");
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception logging) when (logging is IOException or UnauthorizedAccessException) { }
    }

    private void ListenForDoorbell()
    {
        var bell = doorbell!;
        var thread = new Thread(() =>
        {
            try
            {
                while (bell.WaitOne())
                    Dispatcher.InvokeAsync(() => status?.Reveal());
            }
            catch (ObjectDisposedException) { }
        }) { IsBackground = true, Name = "kritzel doorbell" };
        thread.Start();
    }

    private static ImageSource? LoadIcon()
    {
        try
        {
            return BitmapFrame.Create(new Uri("pack://application:,,,/Assets/kritzel.ico"));
        }
        catch (Exception exception) when (exception is IOException or NotSupportedException or UriFormatException)
        {
            return null;
        }
    }

    public static void ShowRecordings()
    {
        if (runtime is null) return;
        if (recordings is null)
        {
            recordings = new RecordingsWindow(runtime);
            recordings.Closed += (_, _) => recordings = null;
        }
        Bring(recordings);
    }

    /// <summary>
    /// The windows that stay open read their words again themselves. The
    /// recordings are opened anew where they were, behind the settings.
    /// </summary>
    private static void ReopenInNewLanguage()
    {
        foreach (var about in Current.Windows.OfType<AboutWindow>().ToArray()) about.Close();
        if (recordings is not { } old) return;
        var (area, state, shown) = (old.RestoreBounds, old.WindowState, old.IsVisible);
        old.Close();
        if (!shown || runtime is null) return;
        recordings = new RecordingsWindow(runtime) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
        recordings.Closed += (_, _) => recordings = null;
        if (!area.IsEmpty) (recordings.Left, recordings.Top, recordings.Width, recordings.Height) = (area.Left, area.Top, area.Width, area.Height);
        recordings.WindowState = state;
        recordings.Show();
    }

    /// <summary>The kritzel window, from the quiet strip at the screen edge.</summary>
    public static void ShowMain() => status?.Reveal();

    /// <summary>
    /// A manual recording, started the way the tray menu and the kritzel window
    /// start one, so the live transcript and the errors behave the same. A
    /// recording already running is left alone: the strip that offers this is
    /// only there while nothing records, and a late click must not stop one.
    /// </summary>
    public static void StartRecording()
    {
        if (status is null || runtime is null || runtime.State.IsRecording) return;
        _ = status.ToggleRecordingAsync();
    }

    public static void ShowSettings(int tab)
    {
        if (runtime is null) return;
        if (settings is null)
        {
            settings = new SettingsWindow(runtime);
            settings.Closed += (_, _) => settings = null;
        }
        settings.ShowTab(tab);
        Bring(settings);
    }

    public static void ShowSetup()
    {
        if (runtime is null) return;
        if (setup is null)
        {
            setup = new SetupWindow(runtime);
            setup.Closed += (_, _) =>
            {
                setup = null;
                status?.Reveal();
            };
        }
        Bring(setup);
    }

    public static void ShowAbout()
    {
        if (runtime is not null) Bring(new AboutWindow(runtime));
    }

    private static void Bring(Window window)
    {
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    public static async Task ImportAsync(Window? owner)
    {
        if (runtime is null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = T("kritzel - Import", "kritzel - Import"),
            Filter = T("Audio and video", "Audio und Video") + "|*.wav;*.m4a;*.mp3;*.flac;*.ogg;*.aac;*.wma;*.mp4;*.mov;*.mkv;*.webm|"
                     + T("All files", "Alle Dateien") + "|*.*",
            Multiselect = true,
        };
        if (dialog.ShowDialog(owner) != true) return;
        foreach (var file in dialog.FileNames)
        {
            try { await runtime.ImportAsync(file); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Ui.ShowError(owner, T("Import failed", "Import fehlgeschlagen"), exception.Message);
                return;
            }
        }
        ShowRecordings();
    }

    /// <summary>
    /// Stops a recording cleanly — its meta.json written, its session queued —
    /// and takes everything down, child processes included, before the process
    /// exits. It is all awaited here: once Shutdown starts, the dispatcher no
    /// longer runs what an async OnExit would leave for later.
    /// </summary>
    public static async Task QuitAsync()
    {
        await TearDownAsync();
        // A version that came down while kritzel ran is put in place once it has ended.
        updates?.ApplyOnExit();
        status?.AllowClose();
        Current.Shutdown();
    }

    private static async Task TearDownAsync()
    {
        tray?.Dispose();
        tray = null;
        dock?.Dispose();
        dock = null;
        guest?.Dispose();
        guest = null;
        if (runtime is { } current)
        {
            runtime = null;
            try { await current.StopForExitAsync(); }
            catch (Exception exception) when (exception is IOException or InvalidOperationException)
            {
                Ui.ShowError(null, T("Recording stop failed", "Aufnahmestopp fehlgeschlagen"), exception.Message);
            }
            await current.DisposeAsync();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Reached without QuitAsync only when Windows ends the session.
        tray?.Dispose();
        tray = null;
        // Here, on the thread that owns its windows, not in the teardown below.
        dock?.Dispose();
        dock = null;
        guest?.Dispose();
        guest = null;
        if (runtime is not null) Task.Run(TearDownAsync).Wait(TimeSpan.FromSeconds(10));
        updates?.ApplyOnExit();
        updates?.Dispose();
        doorbell?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Signing out or shutting down: settle the recording while there is time.
        if (runtime is { } current) Task.Run(current.StopForExitAsync).Wait(TimeSpan.FromSeconds(10));
        base.OnSessionEnding(e);
    }
}
