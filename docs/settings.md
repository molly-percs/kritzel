# Settings in config.json

The settings window shows what most people want to change. Everything else is in
`%LOCALAPPDATA%\kritzel-data\config.json`. *Expert options* in the About window
opens that folder.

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
| `guest.enabled` | `false` | On trial: the kritzel-Bot joins your open Teams call at a click and in the background, visible to the others as a participant, and notes who is speaking. In Zoom and Meet its button opens the page and you join there. The recording waits until the bot is in |
| `guest.name` | made from your name | Another name for the bot |

## Transcription

| Key | Default | Meaning |
|---|---|---|
| `transcription.enabled` | `true` | Off, recordings stay sound only |
| `transcription.cloud` | `"assemblyai"` | The cloud service `"engine": "auto"` uses, `"assemblyai"` or `"openai"` |
| `transcription.assemblyai.speech_model` | empty | A model of AssemblyAI other than its default |
| `transcription.openai.model` | `"gpt-4o-transcribe-diarize"` | The model of OpenAI |
| `transcription.own_server.base_url` | empty | Address of your own transcription server, up to and with `/v1`. `https`, or `http` on this computer, for example through an SSH tunnel |
| `transcription.own_server.model` | empty | Its model. Empty takes the first speech model the server lists |
| `transcription.corrections` | none | The dictionary's misspellings with the right words, such as `{ "Cloud Code": "Claude Code" }`. Whole words only, in upper and lower case as written; terms of several words in any case. They count for new transcripts. Each transcript keeps the ones it used in its `transcript.json`, beside the words as recognised |
| `transcription.words` | none | The dictionary's words without a misspelling, such as `["Horváth"]`. In a new transcript one of them takes the place of what sounds almost like it and is no word in the spelling dictionaries of Windows |
| `transcription.learn_corrections` | `true` | Learns a name or term you change in a transcript, for that call and for new transcripts. Off: a change stays where you made it |
| `live_transcription.enabled` | `true` | Transcribe while the call runs |
| `transcription.tell_voices_apart` | `true` | Give everybody on the call their own label. For transcripts made on this computer, once the model for it is there |

## Summary and names

| Key | Default | Meaning |
|---|---|---|
| `summary.effort` | `"medium"` | How hard Claude thinks: `low`, `medium`, `high`, `xhigh` or `max` |
| `summary.codex_model`, `summary.codex_effort` | empty | Last chosen ChatGPT subscription (Codex) model and effort (`low` to `max`) |
| `summary.openai_model`, `summary.openai_effort` | empty | Last chosen OpenAI API model and effort |
| `summary.gemini_api_model`, `summary.gemini_api_effort` | empty | Last chosen Gemini API model and effort |
| `summary.server_model`, `summary.server` | empty | Last chosen model on a custom server (`"ollama"` when using Ollama) |
| `summary.access` | `{}` | Remembered access mode (`subscription` or `api-key`) per provider |
| `summary.favourites` | `[]` | Models pinned to the top of the picker as `"provider/model"` |
| `summary.template` | built in | Your own instructions for the summary, as text. In the settings window it is the *Standard template*, and among the meeting types the one called *Standard*. Without this line kritzel uses its own |
| `summary.meeting_types` | `false` | A structure of its own for client meetings, interviews, weeklies and the types you add. See [Meeting types](#meeting-types) |
| `summary.context_files` | none | Single files with background knowledge, besides the folder |
| `summary.ollama_base_url` | `"http://127.0.0.1:11434"` | Where Ollama runs |
| `speaker_names.enabled` | `true` | Put names in place of "them A" and "them B" |
| `speaker_names.backend` | `"summary"` | The service that finds them. `"summary"` is the one that writes the summary, `"none"` asks nobody |
| `speaker_names.model` | empty | A model for this step alone |
| `speaker_names.live_captions` | `false` | Read who speaks from the live captions in Teams, for calls without the kritzel-Bot |
| `meeting_prompts.outlook_attendees` | `true` | Read the invited people from Outlook |
| `private_talk.enabled` | `false` | Take small talk, private matters and gossip out of the transcript, as far as the service finds them. It can miss some, so read the transcript before you pass it on |
| `private_talk.backend` | `"summary"` | The service that looks for them and reads the whole transcript to do so. `"summary"` is the one that writes the summary, `"ollama"` keeps this step with Ollama, `"none"` asks nobody |

## Bar and windows

| Key | Default | Meaning |
|---|---|---|
| `dock.hide_from_screen_share` | `true` | Keep the bar out of shared screens and screenshots |
| `dock.sound_start`, `dock.sound_stop`, `dock.sound_done` | `true` | Single sounds, while sounds are on |
| `dock.remember_button` | `false` | A button on the bar that marks a moment while recording |
| `interface_language` | `"en"` | `"en"` or `"de"`, as in the settings window, or `"auto"` for the language Windows is in |
| `appearance` | `"system"` | `"light"`, `"dark"`, or `"system"` for the mode Windows is in |
| `tray_icon` | `true` | Icon by the clock |
| `taskbar_icon` | `true` | Icon in the taskbar |

## Files and commands

| Key | Default | Meaning |
|---|---|---|
| `keep_audio` | `false` | On, the sound stays as `audio.m4a` in the recording's folder until you delete it, however long that is. Off, it is deleted as soon as the transcript is ready. Without a transcript, for example after an error, it stays in both cases. Switching this off does not delete the sound of earlier recordings |
| `export.folder` | none | The folder that gets copies of transcripts and summaries |
| `export.to_folder` | `true` | Whether that folder is used. *Off* and *OneNote* in the settings window set this to `false` and keep the folder, so it is still there when you choose *Folder* again |
| `export.onenote` | `false` | A page with the transcript in OneNote for every meeting |
| `export.onenote_section` | none | The section for these pages |
| `export.summary_folder` | the transcript folder | Another folder for the copies of summaries |
| `on_stop` | none | A program to start when a meeting is finished: `{ "executable": "C:\\path\\tool.exe", "arguments": [] }`. `{session}` in an argument becomes the folder of the recording |

## Meeting types

You write the types in the settings window. Behind it, each type but *Standard* is a
text file in `%LOCALAPPDATA%\kritzel-data\templates`, named after the type: `client.md`,
`interview.md` and `weekly.md` for the built-in ones, and for example `Workshop.md` for
one of yours. A built-in type has a file only if you changed it. *Reset* and *Save* in its
window, or deleting the file, bring back the original.

You can edit the files too. kritzel uses such a file exactly as it is. What you save in
the window gets the title, the date and the general rules added if the text does not
have them. If you rename a type, older meetings that used it count as *Standard* when
their summary is written again.
