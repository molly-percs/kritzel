using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Kritzel.Core.Recording;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Kritzel.App.Guest;

/// <summary>This computer has no Edge WebView2 to show a page with.</summary>
internal sealed class GuestBrowserMissingException(Exception inner) : Exception(inner.Message, inner);

/// <summary>
/// One meeting page in a browser of its own: muted, without microphone, camera or
/// screen, and with nowhere to go but the meeting.
/// </summary>
/// <remarks>
/// <para>
/// The only class that names a type of WebView2. Nothing of it is loaded until a
/// page is opened, so kritzel is no bigger for whoever has no guest.
/// </para>
/// <para>
/// It looks at the page and never touches it: no click, no key, no text. A person
/// takes every step there, a check against robots included.
/// </para>
/// </remarks>
internal sealed class GuestBrowser : IDisposable
{
    private readonly GuestPage page;
    private readonly string profile;
    private readonly WebView2 view = new();
    /// <summary>Navigations that end as failures because kritzel stopped them. The page they started from is still there and fine.</summary>
    private readonly HashSet<ulong> stopped = [];
    /// <summary>Addresses refused as the whole page, which a frame might be allowed.</summary>
    private readonly HashSet<string> refused = [];
    private readonly TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CoreWebView2Environment? environment;
    private string? address;
    private bool looking;
    private bool disposed;

    /// <summary>For the tests: extra arguments for the browser, and a look at it before its first page.</summary>
    internal static string? TestArguments;
    internal static Action<CoreWebView2>? TestPrepare;

    /// <summary>The page began anew or went to another address, so a call it was in is over.</summary>
    public event Action? Moved;
    public event Action? Died;
    public event Action? LoadFailed;
    public event Action? AppLinkStopped;
    /// <summary>An address outside the meeting was refused; the argument is its host.</summary>
    public event Action<string>? Refused;

    public UIElement View => view;

    public GuestBrowser(GuestPage page, string profile)
    {
        this.page = page;
        this.profile = profile;
    }

    /// <summary>Opens the page. <see cref="View"/> has to be in a window by then.</summary>
    public async Task OpenAsync(Uri meeting)
    {
        try
        {
            // English, so that the words the sign is found by are the ones that were observed.
            var options = new CoreWebView2EnvironmentOptions { Language = "en-US", AdditionalBrowserArguments = TestArguments };
            environment = await CoreWebView2Environment.CreateAsync(null, profile, options);
        }
        catch (Exception exception) when (exception is WebView2RuntimeNotFoundException or DllNotFoundException)
        {
            throw new GuestBrowserMissingException(exception);
        }
        if (disposed) return;
        environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
        await view.EnsureCoreWebView2Async(environment);
        if (disposed) return;
        var core = view.CoreWebView2;
        // Before the first page, not after: from here on Windows never hears of the guest as something that plays.
        core.IsMuted = true;
        core.IsMutedChanged += (_, _) => { if (!core.IsMuted) core.IsMuted = true; };

        var settings = core.Settings;
        settings.AreDevToolsEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;

        core.PermissionRequested += (_, args) =>
        {
            args.State = CoreWebView2PermissionState.Deny;
            args.SavesInProfile = false;
            args.Handled = true;
        };
        core.ScreenCaptureStarting += (_, args) => args.Cancel = true;
        core.DownloadStarting += (_, args) => args.Cancel = true;
        core.LaunchingExternalUriScheme += (_, args) =>
        {
            args.Cancel = true;
            AppLinkStopped?.Invoke();
        };
        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            if (args.IsUserInitiated) Refused?.Invoke(HostOf(args.Uri));
        };
        core.NavigationStarting += (_, args) =>
        {
            switch (GuestPages.Decide(page, args.Uri, inFrame: false))
            {
                case GuestStep.AppLink:
                    // Stopped by LaunchingExternalUriScheme, which leaves the page as it is.
                    stopped.Add(args.NavigationId);
                    break;
                case GuestStep.Refuse:
                    stopped.Add(args.NavigationId);
                    refused.Add(args.Uri);
                    args.Cancel = true;
                    Refused?.Invoke(HostOf(args.Uri));
                    break;
            }
        };
        core.FrameNavigationStarting += (_, args) =>
        {
            if (GuestPages.Decide(page, args.Uri, inFrame: true) == GuestStep.Refuse) args.Cancel = true;
        };
        // A refused navigation is asked for all the same: the browser sends the
        // request ahead, and the page stands still until the other side answers.
        // An answer from here keeps the request on this computer; all that may
        // still go out is a bare connection opened in advance.
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document);
        core.WebResourceRequested += (_, args) =>
        {
            if (args.ResourceContext == CoreWebView2WebResourceContext.Document
                && (refused.Remove(args.Request.Uri) || GuestPages.Decide(page, args.Request.Uri, inFrame: true) == GuestStep.Refuse))
                args.Response = environment.CreateWebResourceResponse(null, 403, "Refused", "");
        };
        core.NavigationCompleted += (_, args) =>
        {
            var ours = stopped.Remove(args.NavigationId);
            if (!args.IsSuccess && !ours && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled) LoadFailed?.Invoke();
        };
        core.ContentLoading += (_, _) =>
        {
            address = PlaceOf(core.Source);
            Moved?.Invoke();
        };
        core.SourceChanged += (_, _) =>
        {
            // Pages rewrite what follows the ? and the # as they please.
            if (PlaceOf(core.Source) is var place && place == address) return;
            address = place;
            Moved?.Invoke();
        };
        core.ProcessFailed += (_, args) =>
        {
            // The others are started again by the browser itself, with the page still there.
            if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                Died?.Invoke();
        };
        TestPrepare?.Invoke(core);
        core.Navigate(meeting.AbsoluteUri);
    }

    /// <summary>Whether the page shows the sign for "in the call". A page that does not answer, or not yet, shows none.</summary>
    public async Task<bool> SeesSignAsync()
    {
        if (!page.CanTell || looking || disposed || view.CoreWebView2 is not { } core) return false;
        looking = true;
        try
        {
            if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var uri) || !uri.AbsolutePath.StartsWith(page.CallPath, StringComparison.OrdinalIgnoreCase)) return false;
            return await core.ExecuteScriptAsync(GuestPages.LookScript(page)) == "true";
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
        finally
        {
            looking = false;
        }
    }

    private static string PlaceOf(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Path) : source;

    private static string HostOf(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : "?";

    /// <summary>Takes the guest out of the call and its profile, cookies included, off the disk.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        view.Dispose();
        _ = DeleteProfileAsync();
    }

    private async Task DeleteProfileAsync()
    {
        // The browser lets go of its files when its last process ends, a moment after the window.
        if (environment is not null) await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false);
        await GuestProfile.DeleteAsync(profile).ConfigureAwait(false);
    }
}
