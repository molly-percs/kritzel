namespace Kritzel.App.Guest;

/// <summary>
/// What the bot's own page is asked about who is speaking, and how it is kept
/// from receiving what nobody looks at.
/// </summary>
/// <remarks>
/// <para>
/// Teams sends a meeting's sound as one mix and writes on every packet whose
/// voices are in it: the contributing sources of RTP, which every browser hands
/// out through <c>getContributingSources</c>. The frame that lights up around a
/// speaker is drawn from exactly that (seen in the web client of 25 December
/// 2026, see docs/bot-trial.md). So this reads the cause and not the drawing,
/// and a new design of the page changes nothing about it.
/// </para>
/// <para>
/// Whose number it is stands in the list of participants. That list is known by
/// its shape, somebody with a name who owns something with a source number, and
/// not by the address it came from or the way it was packed. The lit frame is
/// read only for what the other two leave open.
/// </para>
/// </remarks>
internal static class SpeakerScripts
{
    /// <summary>
    /// Goes into the page before its own scripts. It changes no answer the page
    /// gets, sends nothing anywhere, and any trouble in it stays in it.
    /// </summary>
    public const string Listen = """
        (() => {
          if (window.kritzelSpeakers || !window.RTCPeerConnection) return;
          const calls = new Set(), names = new Map(), last = new Map(), ears = new Map();
          let fresh = new Set(), dominant = 0;

          const connect = RTCPeerConnection.prototype.setRemoteDescription;
          RTCPeerConnection.prototype.setRemoteDescription = function (...given) {
            calls.add(this);
            return connect.apply(this, given);
          };

          const text = value => typeof value === 'string' && value.trim() ? value.trim() : null;
          const learn = root => {
            let left = 20000;
            const walk = (node, person, sure, depth) => {
              if (!node || typeof node !== 'object' || depth > 14 || --left < 0) return;
              const detailed = text(node.details?.displayName);
              if (detailed) [person, sure] = [detailed, true];
              else if (!sure) person = text(node.displayName) ?? person;
              const source = Number(node.sourceId);
              if (person && source > 0 && Number.isInteger(source) && names.get(source) !== person) {
                names.set(source, person);
                fresh.add(source);
              }
              for (const key in node) walk(node[key], person, sure, depth + 1);
            };
            walk(root, null, false, 0);
          };
          const order = root => {
            for (const item of Array.isArray(root) ? root : [root])
              if (item?.type === 'dsh' && Array.isArray(item.history)) dominant = Number(item.history[0]) || 0;
          };
          const parse = JSON.parse;
          JSON.parse = function (words, ...rest) {
            const value = parse.call(this, words, ...rest);
            try {
              if (value && typeof words === 'string') {
                if (words.includes('"sourceId"') && words.includes('"displayName"')) learn(value);
                else if (words.includes('"dsh"')) order(value);
              }
            } catch { }
            return value;
          };
          const json = Response.prototype.json;
          Response.prototype.json = async function () {
            const value = await json.call(this);
            try { learn(value); } catch { }
            return value;
          };

          const lit = () => {
            const tiles = [];
            for (const frame of document.querySelectorAll('[data-is-speaking=true], [data-tid=voice-level-stream-outline].vdi-frame-occlusion:not([data-is-speaking])')) {
              const words = [];
              for (let up = frame.parentElement, steps = 0; up && steps < 14 && words.length < 6; up = up.parentElement, steps++) {
                if (up.dataset.streamType === undefined) continue;
                for (const said of [up.dataset.tid, up.getAttribute('aria-label')]) if (text(said)) words.push(said.trim());
              }
              if (words.length) tiles.push(words);
            }
            return tiles;
          };

          // The browser reads the sources only from sound somebody listens to, and the
          // bot joined without sound. So it listens itself, to a player that is mute.
          const hear = track => {
            if (track.muted || ears.has(track)) return;
            const ear = Object.assign(new Audio(), { muted: true, srcObject: new MediaStream([track]) });
            ears.set(track, ear);
            ear.play().catch(() => ears.delete(track));
          };

          window.kritzelSpeakers = tiles => {
            for (const track of ears.keys()) if (track.readyState !== 'live') ears.delete(track);
            const active = new Set();
            let sound = 0, video = 0;
            for (const call of calls) {
              if (call.connectionState === 'closed') { calls.delete(call); continue; }
              for (const receiver of call.getReceivers()) {
                const track = receiver.track;
                if (track?.readyState !== 'live') continue;
                if (track.kind === 'video') { if (!track.muted) video++; continue; }
                sound++;
                hear(track);
                for (const { source, timestamp } of receiver.getContributingSources()) {
                  if (last.get(source) === timestamp) continue;
                  last.set(source, timestamp);
                  active.add(source);
                }
              }
            }
            const answer = { active: [...active], dominant, sound, video };
            if (fresh.size) {
              answer.names = [...fresh].map(source => ({ source, name: names.get(source) }));
              fresh = new Set();
            }
            if (tiles) answer.tiles = lit();
            return answer;
          };
        })()
        """;

    /// <summary>One look: who was heard since the last one. Null on a page that has no call.</summary>
    /// <param name="tiles">Whether the lit frames are wanted too, which costs a search through the page.</param>
    public static string Look(bool tiles) => $"window.kritzelSpeakers?.({(tiles ? "true" : "false")}) ?? null";

    /// <summary>
    /// One step towards Teams' own "turn off incoming video", which spares this
    /// computer and its connection the pictures nobody sees. Asked again until it
    /// answers <c>done</c>; the caller asks only while pictures are coming in, so
    /// that the switch cannot turn them on.
    /// </summary>
    public const string NoVideoStep = """
        (() => {
          const at = id => document.getElementById(id);
          const press = id => { const button = at(id); if (!button || button.disabled) return false; button.click(); return true; };
          if (press('toggle-incoming-video-button')) return 'done';
          if (at('custom-view-button')?.getAttribute('aria-expanded') !== 'true' && press('custom-view-button')) return 'open';
          if (at('callingButtons-showMoreBtn')?.getAttribute('aria-expanded') !== 'true' && press('callingButtons-showMoreBtn')) return 'open';
          return 'none';
        })()
        """;

    /// <summary>Closes a menu that was opened for nothing.</summary>
    public const string CloseMenu = """
        (document.activeElement ?? document.body).dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', keyCode: 27, bubbles: true }))
        """;
}
