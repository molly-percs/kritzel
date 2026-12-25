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

1. Download [kritzel-Setup.exe](https://github.com/palatine-dev/kritzel/releases/latest/download/kritzel-Setup.exe) and run it.
   It looks at the processor in your computer and fetches the version made for it.
2. The installer is not signed, so Windows shows a blue warning. Click *More
   info*, then *Run anyway*.
3. kritzel opens a setup window. Click *Download speech model* (775 MB, once)
   and choose what should happen when a call starts.

You need Windows 11. There is one version for Intel and AMD processors and one
for ARM processors such as Snapdragon. There is none for the Mac.

GitHub builds the installers from the code in this repository and signs a record
of it. If you have the [GitHub CLI](https://cli.github.com), you can check that
your download is one of them:

```powershell
gh attestation verify kritzel-Setup.exe --repo palatine-dev/kritzel
```

## What it does

kritzel recognises calls in Teams, Zoom, Webex, Slack, WhatsApp, Discord and the
common browsers by their use of the microphone. It records you and the others as
separate tracks and stops when the call ends. If you use loudspeakers, it takes
the others' voices back out of your microphone track, so their sentences do not
show up as yours.

It transcribes while you are still talking and only when the computer has time
to spare. After the call there is little left to do. In a call with several
people it tells the voices apart and calls them "them A", "them B" and so on, up
to eight. That happens on your computer as well, and no voice print is kept.

The speech model is NVIDIA's Parakeet v3, which knows 25 European languages,
among them English, German, French, Spanish and Polish. For other languages you
can use AssemblyAI, OpenAI or ElevenLabs with your own key, or your own server if
it speaks OpenAI's transcription interface.

You can write in the transcript itself. If you change a name or term kritzel got
wrong, it learns the word for the whole call and for every transcript to come. Older
transcripts stay as they are. kritzel says so below the transcript, where one click
keeps the change to that place. If the wrong word is a real one, such as "Cloud" for
"Claude", kritzel asks first. Other changes stay where you make them.

What it learned is in the dictionary, where you can add, change and remove words. A
word alone, such as "Horváth", also takes the place of what sounds almost like it and
is no word. A whole list goes in at once: paste it, or choose an Excel, CSV or text
file. A misspelling and its word are written `Cloud Code = Claude Code`. The dictionary is on your computer and needs no AI account.

If you have classic Outlook, kritzel names the recording after the appointment
and knows who was invited. Who said what in a Teams call it learns from the
kritzel-Bot, if you bring it in.

Summaries are off until you choose a model: Claude or ChatGPT with your
subscription or an API key, Gemini with an API key, or your own OpenAI-compatible
server (including Ollama on your computer). The model picker shows provider
logos, search, favorites and effort levels per model. What they are told to write
is the *Standard template* in the settings, which you can change and reset. You
can give kritzel a folder with background knowledge, and it will spell the names
and terms in there correctly.

Every meeting is a folder with Markdown files. With *Export* in the settings,
kritzel puts copies into another folder, such as one in OneDrive or Obsidian, or
creates a page in OneNote, or both.

The interface is in English or German.

## What you can switch on

These are off until you want them:

- **Remember button.** A star on the bar marks the moment you click it. The mark is
  in the transcript, and the summary covers it.
- **Summary by type of meeting.** Client meetings, interviews and weeklies each get
  a structure of their own. You can change them in kritzel or add yours, in your own
  words.
- **Remove private talk.** A language model looks for small talk, private matters
  and gossip, and kritzel takes them out of the transcript, the summary and the kept
  sound. It misses some, so read a transcript before you pass it on. You can bring
  passages back until midnight.
- **kritzel-Bot, on trial.** One click brings it into the Teams call you have open, in
  the app or in a browser. It joins in the background, without a window, and the bar tells
  you when to let it in from the lobby. The others see *kritzel-Bot* with your name and
  kritzel's logo. While it is in, it notes who
  is speaking and when, so that the transcript shows names. It records no sound and no
  words. In Zoom and Google Meet you join with it yourself, and it tells no speakers
  apart there. So far it has been in private Teams calls and one Zoom meeting, in no
  company's and in none on Meet, and telling speakers apart has not been tried in a real
  call ([what was tried](docs/bot-trial.md)).

The summary by type and the removal of private talk need the service that writes
your summaries.

## Speed

Measured with four minutes of German speech, loading the model included:

| Runs on | Time for four minutes |
|---|---|
| Processor of a laptop with an Intel Core Ultra 7 155U | 1:19 |
| NPU of the same laptop | 0:20 |
| Processor of a Surface Pro with a Snapdragon X Plus, 8 cores | 0:07 |
| NPU of the same Surface Pro | 0:03 |

The first two are a recorded person and were measured with version 1.0. The
other two are a Windows voice reading a text (`scripts/Test-Speech.ps1`).
Loading takes one of the three seconds, so longer recordings do better still: 22
minutes took 12 seconds on the NPU of the Surface.

Pauses in a call are skipped and take no time. The NPU is the part of newer
processors that is made for AI. kritzel can use the one in Intel's Core Ultra and
the one in Snapdragon X, X Plus and X Elite. If you have one of them, the settings
offer a second download of 1.2 or 1.3 GB for it. kritzel has been tested on the
two in the table and on no other. Should yours not work, the processor does the
job.

The NPU of the Surface hears as well as its processor. In 52 minutes of read
books in German, English, French and Polish, both got about 7 in 100 words wrong.

## Privacy

Recordings and transcripts stay in a folder on your computer. The sound is
deleted once the transcript is written, unless you choose to keep it. Something
leaves the computer only if you pick a cloud service for transcripts or
summaries, and neither is picked for you. If you let kritzel remove private talk,
the service for the summaries reads that part as well; with Ollama it stays on your
computer. There are no usage statistics. kritzel asks GitHub for new versions, which
you can turn off.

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
./scripts/Test-Speech.ps1           # reads a text aloud into a file and checks the transcript, needs PowerShell 7
./scripts/Build-Release.ps1         # the installers, needs PowerShell 7
```

| Folder | Contents |
|---|---|
| `src/Kritzel.Core` | Everything that needs no window: recording rules, echo removal, transcripts, settings |
| `src/Kritzel.App` | The app: sound, speech recognition, bar, windows, Outlook, Teams and OneNote |
| `src/Kritzel.Setup` | The small download that picks the right installer |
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
