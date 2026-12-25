# Trial of the kritzel-Bot

24 and 25 December 2026. Until version 1.4 the bot was called "the visible guest", and this page still says "guest" where it reports what was done then. Windows 11, WebView2 runtime 159.0.4402.78, NuGet package 1.0.4443.33, page language en-US.

## Verdict

| Platform | Verdict | Why |
|---|---|---|
| Zoom | **Unproven** | The guest got into Zoom's public test meeting once and stayed about 2 minutes. No lobby, no removal, no meeting with a second person |
| Google Meet | **Unproven** | The page loads in WebView2 and offers "Continue as guest". Nobody has joined |
| Teams | **Works in a private account's meeting** | Joined four times on 25 December, see below. No company's meeting was tried |

The bar was three meetings out of three with joined, lobby and removed told apart. No platform meets it, because a removal by the organiser was not tried anywhere.

**Decision:** kritzel gets the guest all the same, switched off by default and called a trial in the settings, so that people can try it in their own meetings. In return kritzel claims no more than was seen here. In Zoom and Meet it clicks nothing and fills in nothing. In Teams it has joined by itself since 25 December.

## How it was tried

The trial was run by a program, with nobody at the computer. That limits it: Zoom and Meet both check during joining whether a bot is at work, and the trial was not allowed to pass such checks.

- **Zoom:** the name page says it is protected by reCAPTCHA. No puzzle appeared, and the automated click on "Join" went through. The guest was taken out after two minutes, so nothing is known about longer calls. The join shows that WebView2 can run the Zoom client. It does not show how Zoom treats a person's click.
- **Meet:** the first page says "System info will be sent to confirm you're not a bot". The trial stopped there.

The window had a private profile, was muted before the first page, refused every permission, cancelled links to desktop apps, new windows and downloads, and logged every 2 seconds which signs were on the page.

## Zoom, public test meeting

| Step | Result |
|---|---|
| Page loads | Yes. A cookie banner came first and was declined |
| Desktop app link | `zoommtg:` was cancelled. The page stayed and offered "Join from browser" |
| Microphone and camera | The page asks twice, first for both, then for the microphone. "Continue without microphone and camera" both times |
| Name field | Yes, and it is required: "Join" stays disabled while it is empty. The name `kritzel (Notizen für …)` was accepted and shown |
| Captcha | reCAPTCHA in the background, no puzzle |
| Terms | The page says that clicking "Join" accepts Zoom's terms of service |
| Lobby | None in the test meeting |
| In the call | Yes, a few seconds after "Join", without microphone and camera |
| Permissions asked for | Notifications, refused |
| Memory | 1402 MB at most, 1139 MB after two minutes (private memory of all WebView2 processes) |
| Processor | About 7 % of one core on average, measured from 20 seconds after joining |
| 15 minutes | Not done, about 2 minutes only |
| Removed, ended for everyone, network lost | Not done |

Address forms, in this order:

```
https://zoom.us/j/<id>?pwd=...
https://zoom.us/wc/join/<id>?...
https://app.zoom.us/wc/join/<id>?...
https://app.zoom.us/wc/<id>/join?...
```

Signs. The whole client sits in an iframe with an `app.zoom.us` address inside the page. A script that reads only the outer page finds nothing.

| State | Sign | Seen |
|---|---|---|
| Name page | `#input-for-name` visible | Yes |
| Joined | `button[aria-label^='Leave' i]` visible, or `.footer__leave-btn-container button` visible | Yes. Present in every reading after joining, in none before |
| Lobby | none known | |
| Removed | none known | |

Not usable as a sign: anything with "captcha" in it. Those elements are also there when no puzzle is shown, and stay in the page during the call.

## Google Meet, own empty meeting

The meeting was started in a browser with a private account and ended for everyone afterwards. Nobody was invited.

| Step | Result |
|---|---|
| Page loads | Yes, no sign-in required |
| Buttons | "Continue as guest" (`button[aria-label='Continue as guest']`) next to "Sign in with Google" |
| Microphone and camera | One question, "Continue without microphone and camera" |
| Name field | Not visible on the first page. A hidden one is there for a few seconds while the page loads |
| Bot check | Announced on the page, see above. Stopped here |
| Terms | The page says that joining accepts Google's terms of service |
| Memory | 370 to 474 MB before joining |
| Lobby | Not reached. Meet told the organiser that people with the link need permission to join |
| Everything after that | Not done |

Address form: `https://meet.google.com/<code>`. No signs for joined, lobby or removed were observed.

## Teams, own meeting, 25 December 2026

The organiser had a meeting open in the Teams app with a private account, let the guest in by hand and knew about the trial. kritzel took every other step.

| Step | Result |
|---|---|
| Finding the link | Read from the meeting information of the running call, with the window minimised, in 5 to 7 seconds. No calendar, no clipboard |
| Page | "Continue on this browser", then the page before the call. `ms-teams:` was cancelled |
| Name | Letters, digits, spaces and `- ' . _ @` only. `kritzel (Notizen für …)` was refused, `kritzel - Notizen für …` accepted |
| Bot check | None seen |
| Sound | "Don't use audio" |
| Picture | Guests get initials. The page is given a drawing of the logo as its camera, and the guest's own page and the organiser's app both showed a picture |
| Lobby | Yes, about 20 seconds after the click. Somebody has to let the guest in |
| In the call | 7 seconds after that at the earliest |
| Left | "Rejoin the call" |
| Removed, network lost, 15 minutes | Not tried |

Signs, none of which depends on the language of the organiser's Teams:

| State | Sign |
|---|---|
| Lobby | `[data-tid=prejoin-join-button]` disabled after it was pressed |
| Joined | `#hangup-button` visible |
| Left | `[data-tid=anon-meeting-end-screen-rejoin-button]` visible |

**A call in a browser:** Teams' web page has the same meeting information behind the same ids. Finding it was tested in Edge and Chrome with a copy of that page, not in a real call there. The tab has to be in view. Zoom and Meet calls are known by the address of their tab.

## Who is speaking, 25 December 2026

The bot tells speakers apart in Teams. **No call with several people has been held with it yet.** What stands here comes from the scripts Teams' web page delivers to everybody (build 2026.42.01) and from a media server of our own that sent the same kind of signals.

**What Teams does.** It sends one mixed sound and writes on every packet whose voices are in it: the contributing sources of RTP, a part of the internet standard (RFC 3550). The page asks the browser for them once a second (`getContributingSources`) and lights the speaker's frame accordingly. Whose number it is stands in the list of participants.

**What kritzel reads,** in this order, so that no single change in Teams ends it:

1. **When:** the same numbers, four times a second, from the browser and not from the page. A new design changes nothing about them.
2. **Who:** the list of participants, recognised by its shape (a name that owns something with a source number), wherever the page got it from.
3. **The lit frame,** only for what the first two leave open. If a number has no name, it gets the one on the frame after both were seen together, alone, at least four times and in 80 % of the cases. If there are no numbers at all, the frames alone are followed.

If all three fail, the transcript says "them" as before. A segment gets a name only if one person clearly had it alone. `speaking.jsonl` in the meeting's folder holds the turns, no words. `speaking-diagnostic.json` says in numbers which of the ways worked.

| Question | Result |
|---|---|
| Are speakers told apart? | Yes, on our own server: two people taking turns, talking at once, and one word of 0.6 seconds. Names right, start about 0.1 s off, end up to 0.4 s late |
| Also with the window minimised, the page hidden and the memory reduced? | Yes, same result |
| The bot joins with "Don't use audio", and then the page plays nothing. Are there still numbers? | Not by themselves: the browser gives them only for sound that somebody plays. kritzel therefore plays it in a muted player of its own. With that, yes |
| Does the real Teams page still work with the script in it? | Up to the page before the call, yes: name field and "Join now" appear as without it. It was not joined for this |
| Numbers in a real call, names in a real list of participants | Not tried |

**What it costs.** Measured on Teams' real page before the call, twice each, all processes of the bot's browser together. What Teams needs during a call was not measured. Zoom took over 1 GB there.

| | Private memory | Memory in use | Processor, one core |
|---|---|---|---|
| Window open | 385 to 400 MB | 658 to 670 MB | 3.4 % |
| In the background, as after joining | 319 MB | 197 MB | 1.4 % |

After joining, the page is hidden, the browser gives back memory, and Windows runs it in efficiency mode. The others' cameras are switched off with Teams' own "Turn off incoming video"; that button is known from the scripts and was not tried in a call. The logo is sent as a small picture once a second.

## Sound, microphone and network

Measured on a local page that plays a tone received over WebRTC, the technique meeting pages use, and asks for microphone and camera.

| Question | Result |
|---|---|
| Is a guest silent that was muted before the first page? | Yes. While muted, its peak was 0 and the loopback recording of the speakers was 0. Control: with mute off, the guest peaked at 0.02 and the loopback at 0.22 |
| Does Windows list it as playing sound? | Not while it has been muted from the start: no audio session at all. After unmuting and muting again, an inactive session with peak 0 remains |
| Is it silent in the Zoom call? | No audio session appeared there. Whether anyone else in that call made a sound is unknown, so this alone proves nothing |
| `IsDocumentPlayingAudio` | Turns true although the guest is muted, on the local page and in Zoom |
| Does Windows report microphone use? | No. No capture session and no entry in the privacy settings, on the local page after a refused request, on the Meet page, and in the Zoom call |
| Links to the Teams app | `msteams:` was cancelled |
| Connection lost | Stopping only the guest's own network process for 14 seconds cut off the page and left the other programs alone. The page recovered afterwards. What the meeting pages show in that case was not tried |

kritzel recognises calls by active capture sessions, so the guest should not start a recording by itself. This was derived from the readings above. kritzel was not running during the trial.

Two early runs of the sound test gave 0 even with mute off, because the page was not allowed to start its tone without a click. They were discarded.

## What the bot's window took from this

1. **In Zoom and Meet every step is a person's.** Zoom took five: "Join from browser", twice "Continue without microphone and camera", the name, "Join". kritzel offers the name for copying. In Teams kritzel takes the steps, presses "Join now" once and never comes back by itself. A page it does not know is left to the person.
2. **It reads frames too,** those of the same origin, and counts only what can be seen.
3. **A stopped app link is no failed page,** although the browser reports `ConnectionAborted`.
4. **It stays with the meeting.** For Zoom that is `zoom.us` with its subdomains, and in frames also `www.google.com` (reCAPTCHA). For Teams and Meet the page itself stays on their hosts. Their frames may load anything over https, because nobody has seen yet what they embed.
5. **One sign each, for Zoom and Teams.** If it is missing for 10 seconds, the state is unclear and the recording pauses. In Zoom it counts only at addresses that begin with `/wc/`.
6. **No sign for Meet.** A person says with a button that the guest is in the call. That counts until the window closes, the page goes elsewhere or crashes, the computer slept, or the person says the guest is gone. The window says that a removal is not noticed there. The same button is there for Zoom and Teams, in case their pages change.
7. **Neither `IsDocumentPlayingAudio` nor captcha elements** say anything about the state.
8. **The settings say** that the bot is on trial.

Found while building, on local pages: refusing a navigation does not keep the browser from sending the request ahead, and the page then stands still until the other side answers. The window therefore answers refused addresses itself. A bare connection may still be opened.

## What a person still has to try

In an own meeting with a private account, three times on each platform:

1. Switch on "kritzel-Bot" in the settings under General and start a recording. Press "Add bot" on the bar (the person with a plus). In Zoom and Meet, enter the name and join.
2. Leave it in the lobby for a minute, then let it in.
3. Remove it. Bring it in again and end the meeting for everyone. Bring it in again and switch the network off for 20 seconds. Each time, note what the page shows and what kritzel says.
4. Once per platform, leave the guest in for 60 minutes while the organiser's own app is in the same call and somebody speaks. Listen for echo or interruptions.
5. Once, record with `system_audio` on `app` and on `all` while the guest is in, and listen to the recording.
6. Join one meeting organised by another company, with everybody there informed.
7. In Teams, let two others talk in turn and at once, then compare the names in the transcript and look into `speaking-diagnostic.json`.

Not tried at all: whether the guest disturbs the organiser's session on the same computer, how long it stays in, what happens when the lid is closed, and any meeting of another company.
