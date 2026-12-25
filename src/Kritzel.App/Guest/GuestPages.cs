using System.Text.Json;
using Kritzel.Core.Recording;

namespace Kritzel.App.Guest;

/// <summary>What is known about one platform's pages.</summary>
/// <param name="JoinedSelectors">Elements that are visible while the guest is in the call and at no other time. Empty: none has been observed.</param>
/// <param name="CallPath">What the address starts with where those elements count.</param>
/// <param name="FrameHosts">Hosts its pages embed besides their own. Null: nobody has looked, so any https frame may load.</param>
/// <param name="JoinsItself">Whether kritzel knows the way into the call and takes it. Elsewhere a person does.</param>
internal sealed record GuestPage(MeetingPlatform Platform, IReadOnlyList<string> JoinedSelectors, string CallPath, IReadOnlyList<string>? FrameHosts, bool JoinsItself = false)
{
    public bool CanTell => JoinedSelectors.Count > 0;
}

/// <summary>How far the guest is on a page kritzel joins by itself.</summary>
internal enum GuestProgress
{
    /// <summary>On its way, or the page shows nothing known.</summary>
    Underway,
    /// <summary>It asked to be let in.</summary>
    Lobby,
    Joined,
    /// <summary>The page says that the call is over for the guest.</summary>
    Over,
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
/// Only what was seen in the trials of 24 and 25 December 2026 stands here
/// (docs/bot-trial.md). For Zoom that is one sign for "in the call", with a
/// second way to find the same button. For Teams it is the whole way in, for Meet
/// nothing. A guessed sign would let kritzel record while claiming a guest that is
/// not there, so none is guessed.
/// </remarks>
internal static class GuestPages
{
    private static readonly GuestPage Zoom = new(MeetingPlatform.Zoom,
        ["button[aria-label^='Leave' i]", ".footer__leave-btn-container button"], "/wc/",
        // The check against robots, and the notes panel the web client opens by itself.
        ["www.google.com", "mynotes.zoom.us"]);
    private static readonly GuestPage Teams = new(MeetingPlatform.Teams, ["#hangup-button"], "/", null, JoinsItself: true);
    private static readonly GuestPage Meet = new(MeetingPlatform.Meet, [], "/", null);

    public static GuestPage For(MeetingPlatform platform) => platform switch
    {
        MeetingPlatform.Zoom => Zoom,
        MeetingPlatform.Teams => Teams,
        _ => Meet,
    };

    /// <summary>
    /// One step into a Teams call: on in the browser, the name, no sound, join. It
    /// answers how far the guest is and nothing else. "Join now" is pressed once
    /// for each page, so a guest that was turned away or taken out does not
    /// knock again by itself.
    /// </summary>
    /// <param name="act">False: only look. So it is once the guest was in the call, whatever the page does then.</param>
    /// <remarks>
    /// A page that asks for anything else, such as a sign-in or a check against
    /// robots, matches none of the steps and stays as it is, for the person.
    /// </remarks>
    public static string JoinScript(string name, bool act) => $$"""
        ((name, act) => {
          const find = selector => [...document.querySelectorAll(selector)].find(element => {
            const box = element.getBoundingClientRect();
            return box.width > 0 && box.height > 0 && element.checkVisibility({ visibilityProperty: true });
          });
          if (find('#hangup-button')) return 'Joined';
          if (find('[data-tid=anon-meeting-end-screen-rejoin-button]')) return 'Over';
          if (!act) return 'Underway';
          const next = find('[data-tid=joinOnWeb]') ?? find('[data-focus-target=gum-continue]');
          if (next) { next.click(); return 'Underway'; }
          const join = find('[data-tid=prejoin-join-button]');
          if (!join) return 'Underway';
          if (window.kritzelJoined) return join.disabled ? 'Lobby' : 'Underway';
          const field = find('[data-tid=prejoin-display-name-input]');
          if (!field) return 'Underway';
          if (field.value !== name) {
            Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(field, name);
            field.dispatchEvent(new Event('input', { bubbles: true }));
            return 'Underway';
          }
          const silent = [...document.querySelectorAll('input[type=radio]')].find(radio => /don.t use audio/i.test(radio.getAttribute('aria-label') ?? ''));
          if (silent && !silent.checked) { silent.click(); return 'Underway'; }
          if (join.disabled) return 'Underway';
          window.kritzelJoined = true;
          join.click();
          return 'Underway';
        })({{JsonSerializer.Serialize(name)}}, {{(act ? "true" : "false")}})
        """;

    /// <summary>
    /// Shows kritzel's logo where the others would see the guest's camera. Teams
    /// gives a guest without an account no picture, only initials. The page gets a
    /// drawing in place of a camera; the real one stays refused, as does every
    /// microphone.
    /// </summary>
    public static string LogoScript(string pictureBase64) => $$"""
        (() => {
          if (!window.MediaDevices || !navigator.mediaDevices) return;
          const canvas = Object.assign(document.createElement('canvas'), { width: 640, height: 360 });
          const pen = canvas.getContext('2d');
          const logo = new Image();
          const draw = () => {
            pen.fillStyle = '#ffffff';
            pen.fillRect(0, 0, 640, 360);
            if (logo.complete && logo.naturalWidth) pen.drawImage(logo, 220, 65, 200, 200);
          };
          logo.onload = draw;
          logo.src = 'data:image/png;base64,{{pictureBase64}}';
          const about = { deviceId: 'kritzel', groupId: 'kritzel', kind: 'videoinput', label: 'kritzel' };
          MediaDevices.prototype.enumerateDevices = async () => [{ ...about, toJSON: () => about }];
          MediaDevices.prototype.getUserMedia = async wanted => {
            if (!wanted?.video || wanted.audio) throw new DOMException('Permission denied', 'NotAllowedError');
            draw();
            const stream = canvas.captureStream(1);
            const [track] = stream.getVideoTracks();
            const known = track.getSettings.bind(track);
            track.getSettings = () => ({ ...known(), deviceId: 'kritzel', groupId: 'kritzel', width: 640, height: 360, frameRate: 1 });
            // A picture that never changes is never sent, so it is drawn again and again, as seldom as will do.
            const beat = setInterval(() => track.readyState === 'ended' ? clearInterval(beat) : draw(), 1000);
            return stream;
          };
          const query = navigator.permissions.query.bind(navigator.permissions);
          navigator.permissions.query = async what => what?.name === 'camera'
            ? { state: 'granted', name: 'camera', onchange: null, addEventListener() { }, removeEventListener() { } }
            : query(what);
        })()
        """;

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
