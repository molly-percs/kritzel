# Settings in config.json

The settings window shows what most people want to change. Everything else is in
`%LOCALAPPDATA%\kritzel-data\config.json`. The link at the bottom of the
settings window opens that folder.

The file holds only what differs from the defaults. kritzel reads it again when
it changes, and says so in the settings window if a line has a mistake.

```json
{
  "auto_record": { "silence_stop_minutes": 5 },
  "dock": { "hide_from_screen_share": false }
}
```

## Recording

| Key | Default | Meaning |
|---|---|---|
| `auto_record.start_delay_seconds` | `3` | How long a call must use the microphone before it counts as one |
| `auto_record.stop_delay_seconds` | `4` | How long the microphone must be free before the recording ends |
| `auto_record.min_duration_seconds` | `45` | Shorter automatic recordings are thrown away |
| `auto_record.silence_stop_minutes` | `10` | Silence on both sides that ends a recording |
| `auto_record.max_duration_minutes` | `300` | Longest recording |
| `auto_record.apps` | common call apps and browsers | Programs whose microphone use counts as a call, such as `"Zoom.exe"` |
| `system_audio` | `"app"` | `"app"` records the call app alone, `"all"` everything Windows plays |
| `guest.enabled` | `false` | On trial: a guest named kritzel, which you let into the call yourself, shows the others that notes are being taken and needs over 1 GB of memory. Its button on the bar opens the meeting's page, and the recording waits until the guest is in |
| `guest.name` | made from your name | Another name for that guest |

## Transcription

| Key | Default | Meaning |
|---|---|---|
| `transcription.enabled` | `true` | Off, recordings stay sound only |
| `transcription.cloud` | `"assemblyai"` | The cloud service `"engine": "auto"` uses, `"assemblyai"` or `"openai"` |
| `transcription.assemblyai.speech_model` | empty | A model of AssemblyAI other than its default |
| `transcription.openai.model` | `"gpt-4o-transcribe-diarize"` | The model of OpenAI |
| `live_transcription.enabled` | `true` | Transcribe while the call runs |
| `transcription.tell_voices_apart` | `true` | Give everybody on the call their own label. For transcripts made on this computer, once the model for it is there |

## Summary and names

| Key | Default | Meaning |
|---|---|---|
| `summary.effort` | `"medium"` | How hard Claude thinks: `low`, `medium`, `high`, `xhigh` or `max` |
| `summary.template` | built in | Your own instructions for the summary, as text |
| `summary.meeting_types` | `false` | A structure of its own for client meetings, interviews and weeklies |
| `summary.context_files` | none | Single files with background knowledge, besides the folder |
| `summary.ollama_base_url` | `"http://127.0.0.1:11434"` | Where Ollama runs |
| `speaker_names.enabled` | `true` | Put names in place of "them A" and "them B" |
| `speaker_names.backend` | `"summary"` | The service that finds them. `"summary"` is the one that writes the summary, `"none"` asks nobody |
| `speaker_names.model` | empty | A model for this step alone |
| `speaker_names.teams_captions` | `true` | Read who speaks from the live captions in Teams |
| `meeting_prompts.outlook_attendees` | `true` | Read the invited people from Outlook |
| `private_talk.enabled` | `false` | Take small talk, private matters and gossip out of the transcript, as far as the service finds them. It can miss some, so read the transcript before you pass it on |
| `private_talk.backend` | `"summary"` | The service that looks for them and reads the whole transcript to do so. `"summary"` is the one that writes the summary, `"ollama"` keeps this step with Ollama, `"none"` asks nobody |

## Bar and windows

| Key | Default | Meaning |
|---|---|---|
| `dock.hide_from_screen_share` | `true` | Keep the bar out of shared screens and screenshots |
| `dock.sound_start`, `dock.sound_stop`, `dock.sound_done` | `true` | Single sounds, while sounds are on |
| `dock.remember_button` | `false` | A button on the bar that marks a moment while recording |
| `tray_icon` | `true` | Icon by the clock |
| `taskbar_icon` | `true` | Icon in the taskbar |

## Files and commands

| Key | Default | Meaning |
|---|---|---|
| `export.summary_folder` | the transcript folder | Another folder for the copies of summaries |
| `on_stop` | none | A program to start when a meeting is finished: `{ "executable": "C:\\path\\tool.exe", "arguments": [] }`. `{session}` in an argument becomes the folder of the recording |
