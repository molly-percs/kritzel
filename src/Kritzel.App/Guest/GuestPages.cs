using System.Text.Json;
using Kritzel.Core.Recording;

namespace Kritzel.App.Guest;

/// <summary>What is known about one platform's pages.</summary>
/// <param name="JoinedSelectors">Elements that are visible while the guest is in the call and at no other time. Empty: none has been observed.</param>
/// <param name="CallPath">What the address starts with where those elements count.</param>
/// <param name="FrameHosts">Hosts its pages embed besides their own. Null: nobody has looked, so any https frame may load.</param>
internal sealed record GuestPage(MeetingPlatform Platform, IReadOnlyList<string> JoinedSelectors, string CallPath, IReadOnlyList<string>? FrameHosts)
{
    public bool CanTell => JoinedSelectors.Count > 0;
}

/// <summary>What happens to an address the page wants to go to.</summary>
internal enum GuestStep
{
    Open,
    /// <summary>A link that would start the platform's desktop app.</summary>
    AppLink,
    Refuse,
}

/// <summary>
/// The signs and addresses of the three platforms, as data.
/// </summary>
/// <remarks>
/// Only what was seen in the trial of 24 December 2026 stands here
/// (docs/guest-trial.md). For Zoom that is one sign for "in the call", with a
/// second way to find the same button. For Teams and Meet it is nothing, and for
/// a lobby or a removal it is nothing anywhere. A guessed sign would let kritzel
/// record while claiming a guest that is not there, so none is guessed.
/// </remarks>
internal static class GuestPages
{
    private static readonly GuestPage Zoom = new(MeetingPlatform.Zoom,
        ["button[aria-label^='Leave' i]", ".footer__leave-btn-container button"], "/wc/",
        // The check against robots, and the notes panel the web client opens by itself.
        ["www.google.com", "mynotes.zoom.us"]);
    private static readonly GuestPage Teams = new(MeetingPlatform.Teams, [], "/", null);
    private static readonly GuestPage Meet = new(MeetingPlatform.Meet, [], "/", null);

    public static GuestPage For(MeetingPlatform platform) => platform switch
    {
        MeetingPlatform.Zoom => Zoom,
        MeetingPlatform.Teams => Teams,
        _ => Meet,
    };

    /// <summary>The window stays with the meeting: its own hosts only, and in frames also the hosts known to be embedded.</summary>
    public static GuestStep Decide(GuestPage page, string address, bool inFrame)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return GuestStep.Refuse;
        if (uri.Scheme is "about" or "blob" or "data")
            // Frames are written this way by their own page; as the whole page only the empty one is harmless.
            return inFrame || address == "about:blank" ? GuestStep.Open : GuestStep.Refuse;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return GuestStep.AppLink;
        if (GuestLink.PlatformOf(uri) == page.Platform) return GuestStep.Open;
        if (!inFrame || uri.Scheme != Uri.UriSchemeHttps) return GuestStep.Refuse;
        return page.FrameHosts is null || page.FrameHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase) ? GuestStep.Open : GuestStep.Refuse;
    }

    /// <summary>
    /// The script that looks for the sign. It answers true or false and nothing
    /// else, so no word of the meeting leaves the page. Zoom's client sits in a
    /// frame of the same origin, so it looks into those, and it counts only what
    /// can be seen: pages keep buttons in reserve.
    /// </summary>
    public static string LookScript(GuestPage page) => $$"""
        (selectors => {
          const seen = element => {
            const box = element.getBoundingClientRect();
            return box.width > 0 && box.height > 0 && element.checkVisibility({ visibilityProperty: true });
          };
          const pages = [document];
          for (let index = 0; index < pages.length; index++)
            for (const frame of pages[index].querySelectorAll('iframe')) {
              try { if (frame.contentDocument && seen(frame)) pages.push(frame.contentDocument); } catch { }
            }
          return pages.some(page => selectors.some(selector => [...page.querySelectorAll(selector)].some(seen)));
        })({{JsonSerializer.Serialize(page.JoinedSelectors)}})
        """;
}
