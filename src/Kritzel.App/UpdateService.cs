using System.Net.Http;
using System.Reflection;
using Velopack;
using Velopack.Sources;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

/// <summary>
/// Keeps kritzel up to date from the releases of its GitHub repository: a newer
/// version is downloaded in the background and installed the next time kritzel
/// ends, never in the middle of a meeting.
/// </summary>
/// <remarks>
/// The request names nothing but the repository, and the switch under Advanced
/// ends it.
/// </remarks>
internal sealed class UpdateService : IDisposable
{
    private static readonly TimeSpan FirstLook = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Every = TimeSpan.FromHours(6);

    private readonly KritzelRuntime runtime;
    private readonly CancellationTokenSource stopping = new();
    private UpdateManager? manager;
    private VelopackAsset? ready;

    public UpdateService(KritzelRuntime runtime) => this.runtime = runtime;

    /// <summary>The repository this copy was built from, set once in Directory.Build.props. Empty in a build that has none.</summary>
    public static string Repository { get; } =
        typeof(UpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(data => data.Key == "RepositoryUrl")?.Value ?? "";

    public void Start()
    {
        if (Repository.Length > 0) _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        try
        {
            await Task.Delay(FirstLook, stopping.Token).ConfigureAwait(false);
            while (ready is null)
            {
                if (runtime.Settings.Updates.Enabled) await CheckAsync().ConfigureAwait(false);
                await Task.Delay(Every, stopping.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task CheckAsync()
    {
        try
        {
            var updates = new UpdateManager(new GithubSource(Repository, accessToken: null, prerelease: false));
            // A copy run from a build folder is no installation and has nothing to update.
            if (!updates.IsInstalled) return;
            var info = await updates.CheckForUpdatesAsync().ConfigureAwait(false);
            if (info is null) return;
            await updates.DownloadUpdatesAsync(info, cancelToken: stopping.Token).ConfigureAwait(false);
            manager = updates;
            ready = info.TargetFullRelease;
            var version = info.TargetFullRelease.Version;
            runtime.Notify("kritzel",
                T($"Version {version} is ready and installs the next time kritzel ends",
                  $"Version {version} ist bereit und wird beim nächsten Beenden von kritzel installiert"),
                NotificationKind.Information);
        }
        catch (OperationCanceledException) { }
        // Without a network there is no update and no fault either: the next look tries again.
        catch (HttpRequestException) { }
        catch (Exception exception)
        {
            App.WriteCrashLog(exception);
        }
    }

    /// <summary>Installs a downloaded version once this process has ended, without a window and without starting kritzel again.</summary>
    public void ApplyOnExit()
    {
        if (manager is null || ready is not { } asset) return;
        // Once only: quitting and the end of the process both come through here.
        ready = null;
        try { manager.WaitExitThenApplyUpdates(asset, silent: true, restart: false); }
        catch (Exception exception) { App.WriteCrashLog(exception); }
    }

    public void Dispose()
    {
        stopping.Cancel();
        stopping.Dispose();
    }
}
