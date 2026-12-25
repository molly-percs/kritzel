using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Kritzel.Core.Captions;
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
/// In Teams it takes the known steps into the call (<see cref="GuestPages.JoinScript"/>).
/// Everywhere else it only looks, and a check against robots is a person's on
/// every page.
/// </para>
/// </remarks>
internal sealed class GuestBrowser : IDisposable
{
    private readonly GuestPage page;
    private readonly string profile;
    private readonly string name;
    private readonly WebView2 view = new();
    /// <summary>Navigations that end as failures because kritzel stopped them. The page they started from is still there and fine.</summary>
    private readonly HashSet<ulong> stopped = [];
    /// <summary>Addresses refused as the whole page, which a frame might be allowed.</summary>
    private readonly HashSet<string> refused = [];
    private readonly TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CoreWebView2Environment? environment;
    private string? address;
    private bool looking;
    private bool listening;
    private bool quiet;
    private bool disposed;
    /// <summary>What is left of the tries to turn the others' pictures off.</summary>
    private int pictureSteps = 8;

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

    public GuestBrowser(GuestPage page, string profile, string name)
    {
        this.name = name;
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
        environment.ProcessInfosChanged += (_, _) => { if (quiet) SavePower(true); };
        if (page.JoinsItself) await core.AddScriptToExecuteOnDocumentCreatedAsync(SpeakerScripts.Listen);
        if (disposed) return;
        if (page.JoinsItself && Logo() is { } logo) await core.AddScriptToExecuteOnDocumentCreatedAsync(GuestPages.LogoScript(logo));
        if (disposed) return;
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

    /// <summary>Takes the next step into the call and says how far the guest is. A page that does not answer is underway; null while the step before is still being taken.</summary>
    public async Task<GuestProgress?> StepAsync(bool act)
    {
        if (looking) return null;
        if (disposed || view.CoreWebView2 is not { } core) return GuestProgress.Underway;
        looking = true;
        try
        {
            var answer = await core.ExecuteScriptAsync(GuestPages.JoinScript(name, act));
            return Enum.TryParse<GuestProgress>(answer.Trim('"'), out var progress) ? progress : GuestProgress.Underway;
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ObjectDisposedException)
        {
            return GuestProgress.Underway;
        }
        finally
        {
            looking = false;
        }
    }

    /// <summary>Who was heard since the last look. Null when the page does not say, or is still busy with the look before.</summary>
    /// <param name="tiles">Whether to read the lit frames as well.</param>
    public async Task<SpeakingLook?> ListenAsync(bool tiles)
    {
        if (listening || disposed || view.CoreWebView2 is not { } core) return null;
        listening = true;
        try
        {
            var look = JsonSerializer.Deserialize<SpeakingLook>(await core.ExecuteScriptAsync(SpeakerScripts.Look(tiles)), JsonSerializerOptions.Web);
            if (look is { Video: > 0 } && pictureSteps > 0 && !disposed) await StopPicturesAsync(core);
            return look;
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ObjectDisposedException or JsonException)
        {
            return null;
        }
        finally
        {
            listening = false;
        }
    }

    /// <summary>
    /// The others' cameras are the dearest part of a call, and nobody watches them
    /// here. Teams has a switch for that; where it is not found, the call goes on
    /// with the pictures.
    /// </summary>
    private async Task StopPicturesAsync(CoreWebView2 core)
    {
        pictureSteps--;
        var answer = await core.ExecuteScriptAsync(SpeakerScripts.NoVideoStep);
        if (answer == "\"done\"") pictureSteps = 0;
        else if (pictureSteps == 0) await core.ExecuteScriptAsync(SpeakerScripts.CloseMenu);
    }

    /// <summary>
    /// As small as a call can be while nobody looks: nothing is drawn, the browser
    /// gives back the memory it can do without, and Windows runs it on the cores
    /// that need little power. The call goes on, and so does the listening.
    /// </summary>
    public void BeQuiet(bool wanted)
    {
        if (quiet == wanted || disposed) return;
        quiet = wanted;
        try
        {
            view.Visibility = wanted ? Visibility.Hidden : Visibility.Visible;
            if (view.CoreWebView2 is { } core)
                core.MemoryUsageTargetLevel = wanted ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        // A browser that crashed has nothing left to spare.
        catch (Exception exception) when (exception is COMException or InvalidOperationException or NotImplementedException) { }
        SavePower(wanted);
    }

    private void SavePower(bool save)
    {
        try
        {
            foreach (var part in environment!.GetProcessInfos())
            {
                using var process = Process.GetProcessById(part.ProcessId);
                BackgroundProcess.SavePower(process, save);
            }
        }
        // A part that has just ended needs no saving.
        catch (Exception exception) when (exception is ArgumentException or COMException or InvalidOperationException) { }
    }

    /// <summary>The largest picture in kritzel's icon, as PNG.</summary>
    private static string? Logo()
    {
        try
        {
            using var icon = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/kritzel;component/Assets/kritzel.ico"))?.Stream;
            if (icon is null) return null;
            var frame = System.Windows.Media.Imaging.BitmapDecoder.Create(icon, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames.MaxBy(frame => frame.PixelWidth)!;
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { frame } };
            using var picture = new MemoryStream();
            png.Save(picture);
            return Convert.ToBase64String(picture.ToArray());
        }
        catch (Exception exception) when (exception is IOException or NotSupportedException or FileFormatException)
        {
            // Then Teams shows initials, as for any other guest.
            return null;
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
