# kritzel

A meeting recorder for Windows that sits at the edge of your screen. It notices
a call, records both sides, transcribes them on your own computer and, if you
want, writes the notes.

No bot joins the meeting, and recording and transcription need no account.

<p>
  <img src="docs/call-question.png" width="300" alt="The bar asks whether to take notes for a call that just started">
  <img src="docs/window.png" width="260" alt="The kritzel window with a meeting being transcribed and two waiting">
</p>

## What it does

- **Notices calls** in Teams, Zoom, Webex, Slack, WhatsApp, browsers and other
  apps, asks briefly, and stops by itself when the call ends
- **Records both sides**, your microphone and the call's sound, as separate
  tracks. If the call app's own track stays silent, the speakers' sound is used
- **Transcribes locally** with NVIDIA Parakeet or Whisper, one meeting after
  another, with a real progress bar
- **Names people** from the Outlook invitation and from Teams live captions
- **Writes the notes** with the service you choose: Claude, Codex, an
  OpenAI-compatible server, or Ollama on your own machine. Context files teach
  it your names and terms
- **Files the results** as Markdown in any folder, or as a page in OneNote
- **Stays out of the way**: a thin bar on the left, right or bottom edge, hidden
  from screen sharing

The interface is available in English and German.

## Requirements

- Windows 11, version 24H2 or later, x64
- About 740 MB for the speech model, downloaded once during setup
- Optional: classic Outlook for meeting names and participants, OneNote for pages

## Privacy

- Audio and transcripts stay in a folder on your computer
- A transcript leaves it only if you choose a cloud service for the notes or for
  the transcription
- There are no usage statistics
- kritzel looks for new versions on this repository's releases. The switch
  *Automatic updates* turns that off

**Ask before you record.** In many countries recording a conversation without
the consent of everyone in it is illegal, in Germany it is a criminal offence
(§ 201 StGB). kritzel does not tell the others that it is recording. That is up
to you.

## Build it yourself

You need the .NET 10 SDK. The installer also needs PowerShell 7, CMake and the
Visual Studio 2022 C++ build tools.

```powershell
dotnet build Kritzel.slnx -c Release
dotnet test tests/Kritzel.Core.Tests -c Release
dotnet test tests/Kritzel.Live.Tests -c Release   # opens windows off the screen

./scripts/Build-Release.ps1                       # installer in artifacts/release
```

The installer is not signed, so Windows asks once before running it.

| Folder | Contents |
|---|---|
| `src/Kritzel.Core` | Logic without a window: recording rules, queue, transcripts, prompts, settings |
| `src/Kritzel.App` | The Windows app: audio capture, the bar, windows, Outlook, OneNote |
| `scripts` | Installer and the native speech runtimes, built from pinned sources |
| `tests` | Unit tests, and live tests that lay out the real windows |

[LIVE_TRANSCRIPTION.md](LIVE_TRANSCRIPTION.md) explains the live transcript.

## Where it comes from

kritzel is built on [Amanu](https://github.com/gsamat/amanu) by Samat Galimov
and Andrew Jones. It keeps Amanu's recording and transcription core and adds the
bar, the queue, Outlook and Teams names, the exports, context for the notes and
its own design.

## Licence

[MIT](LICENSE). The components it uses are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). kritzel is not affiliated with
Microsoft, NVIDIA, Anthropic or OpenAI.
