# kritzel

kritzel records your calls on Windows and writes down what was said. It sits as
a thin bar at the edge of the screen, notices when a call starts, and asks
whether to take notes. The transcript is made on your own computer, so no bot
joins the meeting and you do not need an account.

<p>
  <img src="docs/call-question.png" width="300" alt="The bar asks whether to take notes for a call that just started">
  <img src="docs/window.png" width="260" alt="The kritzel window with one meeting being transcribed and two waiting">
</p>

## Install

1. Download [kritzel-win-Setup.exe](https://github.com/molly-percs/kritzel/releases/latest/download/kritzel-win-Setup.exe) and run it.
2. The installer is not signed, so Windows shows a blue warning. Click *More
   info*, then *Run anyway*.
3. kritzel opens a setup window. Click *Download speech model* (671 MB, once)
   and choose what should happen when a call starts.

You need Windows 11 on a 64-bit Intel or AMD processor.

## What it does

kritzel recognises calls in Teams, Zoom, Webex, Slack, WhatsApp, Discord and the
common browsers by their use of the microphone. It records you and the others as
separate tracks and stops when the call ends. If you use loudspeakers, it takes
the others' voices back out of your microphone track, so their sentences do not
show up as yours.

It transcribes while you are still talking and only when the computer has time
to spare. After the call there is little left to do. The speech model is
NVIDIA's Parakeet v3, which knows 25 European languages, among them English,
German, French, Spanish and Polish. For other languages you can use AssemblyAI
or OpenAI with your own key.

If you have classic Outlook, kritzel names the recording after the appointment
and knows who was invited. In Teams it reads the live captions, if you have them
on, to tell who said what.

Summaries are optional. They can come from Claude or ChatGPT with your
subscription or an API key, from your own OpenAI-compatible server, or from
Ollama on your computer. You can give kritzel a folder with background
knowledge, and it will spell the names and terms in there correctly.

Every meeting is a folder with Markdown files. kritzel can put copies into
another folder or create a page in OneNote.

The interface is in English or German.

## Speed

Measured with four minutes of German speech on a laptop with an Intel Core Ultra
7 155U, loading the model included:

| Runs on | Time for 4:09 of speech |
|---|---|
| Processor | 1:19 |
| NPU | 0:20 |

Pauses in a call are skipped and take no time. The NPU is the part of newer
Intel processors that is made for AI. If yours has one, the settings offer a
second download of 1.2 GB for it. kritzel has been tested on the NPU of the
laptop above and on no other. Should yours not work, the processor does the job.

## Privacy

Recordings and transcripts stay in a folder on your computer. The sound is
deleted once the transcript is written, unless you choose to keep it. Something
leaves the computer only if you pick a cloud service for transcripts or
summaries. There are no usage statistics. kritzel asks GitHub for new versions,
which you can turn off.

**Ask before you record.** In many countries it is illegal to record a
conversation unless everybody agrees. In Germany it is a criminal offence
(§ 201 StGB). kritzel does not tell the others that it is recording, so you have
to. The bar is hidden from screen sharing.

By default the recording also starts if you do not answer the question at the
beginning of a call. Setup and settings let you change that.

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet run --project src/Kritzel.App
dotnet test Kritzel.slnx            # some tests open windows for a few minutes
./scripts/Build-Release.ps1         # the installer, needs PowerShell 7
```

| Folder | Contents |
|---|---|
| `src/Kritzel.Core` | Everything that needs no window: recording rules, echo removal, transcripts, settings |
| `src/Kritzel.App` | The app: sound, speech recognition, bar, windows, Outlook, Teams and OneNote |
| `tests` | Unit tests, tests with real windows, and a tool to measure speech recognition |

The settings that are not in the window are listed in
[docs/settings.md](docs/settings.md).

## Origin and licence

kritzel started as a copy of [Amanu](https://github.com/gsamat/amanu) by Samat
Galimov and Andrew Jones. It is free under the [MIT licence](LICENSE). The
libraries and models it uses are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). kritzel has no connection to
Microsoft, NVIDIA, Intel, Anthropic or OpenAI.

*Kritzeln* is German for scribbling.
