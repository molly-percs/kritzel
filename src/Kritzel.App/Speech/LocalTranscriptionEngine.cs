using System.IO;
using Kritzel.Core.Audio;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App.Speech;

/// <summary>
/// The transcript of a finished recording, made on this computer. It goes on
/// from what was done during the call, see <see cref="CallTranscriber"/>.
/// </summary>
internal sealed class LocalTranscriptionEngine(ISpeechService speech) : ITranscriptionEngine
{
    /// <summary>How long one recording may work before another one's turn, in seconds.</summary>
    private const double Turn = 20;

    public string Name => SpeechModels.Parakeet;

    /// <summary>Where the seconds of sound behind it are reported, over both tracks.</summary>
    public ProcessingProgress? Progress { get; set; }

    /// <summary>What a second of sound is guessed to take before anything has been measured.</summary>
    public double SecondsPerUnitGuess { get; set; } = 0.4;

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

            var callSide = audio.System is null && audio.Single is not null ? "" : SpeakerLabels.Them;
            var segments = Segments(outcome.Microphone, SpeakerLabels.Me, audio.MicrophoneOffsetMs)
                .Concat(Segments(outcome.Call, callSide, callSide.Length == 0 ? 0 : audio.SystemOffsetMs));
            return new TranscriptDocument(Name, Name, DateTimeOffset.UtcNow,
                SpeakerLabels.Assign(segments.OrderBy(segment => segment.StartMs).ToArray()));
        }
        finally
        {
            foreach (var path in converted) File.Delete(path);
        }
    }

    private static IEnumerable<TranscriptSegment> Segments(IReadOnlyList<TimedWord> words, string side, int offsetMs) =>
        TimedWords.Segments(words).Select(segment => segment with
        {
            StartMs = segment.StartMs + offsetMs,
            EndMs = segment.EndMs + offsetMs,
            Speaker = SpeakerLabels.Raw(side, ""),
        });
}
