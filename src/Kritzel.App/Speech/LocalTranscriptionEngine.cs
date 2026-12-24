using System.IO;
using Kritzel.Core.Audio;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App.Speech;

/// <summary>
/// The transcript of a finished recording, made on this computer. It goes on
/// from what was done during the call, see <see cref="CallTranscriber"/> and
/// <see cref="CallVoices"/>.
/// </summary>
internal sealed class LocalTranscriptionEngine(ISpeechService speech, IVoiceService? voices = null) : ITranscriptionEngine
{
    /// <summary>How long one recording may work before another one's turn, in seconds.</summary>
    private const double Turn = 20;

    public string Name => SpeechModels.Parakeet;

    /// <summary>Where the seconds of sound behind it are reported, over both tracks.</summary>
    public ProcessingProgress? Progress { get; set; }

    /// <summary>What a second of sound is guessed to take before anything has been measured.</summary>
    public double SecondsPerUnitGuess { get; set; } = 0.4;

    /// <summary>Called when the words are done and the voices come next, with the seconds of sound there are.</summary>
    public Action<double>? TellingVoicesApart { get; set; }

    public async Task<TranscriptDocument> TranscribeAsync(SessionAudio audio, CancellationToken cancellationToken)
    {
        var converted = new List<string>();
        try
        {
            IReadOnlyList<string> Files(string? path)
            {
                if (path is null) return [];
                if (WaveTrack.Open(path) is not null) return [path];
                var wave = Path.Combine(audio.Directory, $".{Path.GetFileNameWithoutExtension(path)}-16k.wav");
                converted.Add(wave);
                AudioPreprocessor.ConvertToMono16k(path, wave);
                return [wave];
            }
            SpeechJob job;
            // Reading a long file in another format takes a while and must not hold up a window.
            try
            {
                job = await Task.Run(() => new SpeechJob(Files(audio.Microphone), Files(audio.System ?? (audio.Microphone is null ? audio.Single : null)),
                    Path.Combine(audio.Directory, CallTranscriber.NotesFile), Finished: true, Turn), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or FormatException or System.Runtime.InteropServices.COMException)
            {
                throw new ProcessingFailure(FailureKind.Recording, T("The sound can’t be read: ", "Der Ton ist nicht lesbar: ") + exception.Message, exception);
            }
            SpeechOutcome outcome;
            var planned = false;
            do
            {
                try
                {
                    outcome = await speech.RunAsync(job, (done, total) =>
                    {
                        if (!planned) Progress?.Plan(total, SecondsPerUnitGuess);
                        planned = true;
                        Progress?.Finished(done);
                        Progress?.Piece(done, Math.Min(24, total - done));
                    }, null, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or System.ComponentModel.Win32Exception)
                {
                    throw new ProcessingFailure(FailureKind.Recording, T("Local transcription failed: ", "Lokale Transkription fehlgeschlagen: ") + exception.Message, exception);
                }
            }
            while (outcome.More);

            var (heard, told) = await VoicesAsync(audio.Directory, job, outcome, cancellationToken).ConfigureAwait(false);
            var callSide = audio.System is null && audio.Single is not null ? "" : SpeakerLabels.Them;
            return new TranscriptDocument(Name, Name, DateTimeOffset.UtcNow, VoicedTranscript.Build(
                new SideWords(SpeakerLabels.Me, outcome.Microphone, heard?.Microphone, audio.MicrophoneOffsetMs),
                new SideWords(callSide, outcome.Call, heard?.Call, callSide.Length == 0 ? 0 : audio.SystemOffsetMs), VoiceRules.Default))
            {
                VoicesTold = told,
            };
        }
        finally
        {
            foreach (var path in converted) File.Delete(path);
        }
    }

    /// <summary>
    /// Who spoke when, and whether that worked; both null when nobody asked for
    /// it. Without voices there is still a transcript, so nothing is tried twice.
    /// </summary>
    private async Task<(VoicesOutcome? Heard, bool? Told)> VoicesAsync(string directory, SpeechJob words, SpeechOutcome found, CancellationToken cancellationToken)
    {
        Task Note(string text) => File.AppendAllTextAsync(Path.Combine(directory, "transcribe.log"),
            $"{DateTimeOffset.UtcNow:O} voices: {text.ReplaceLineEndings(" ")}{Environment.NewLine}", cancellationToken);
        if (voices is not { Ready: true })
        {
            if (voices is not { GivenUp: true }) return (null, null);
            await Note("Broke down more than once, off until kritzel starts again.").ConfigureAwait(false);
            return (null, false);
        }
        if (found.Microphone.Count + found.Call.Count == 0) return (null, null);
        TellingVoicesApart?.Invoke(found.Total);
        var job = words with { Notes = Path.Combine(directory, CallVoices.NotesFile) };
        try
        {
            VoicesOutcome outcome;
            do outcome = await voices.RunAsync(job, cancellationToken).ConfigureAwait(false);
            while (outcome.More);
            return (outcome, true);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            await Note(exception.Message).ConfigureAwait(false);
            return (null, false);
        }
    }
}
