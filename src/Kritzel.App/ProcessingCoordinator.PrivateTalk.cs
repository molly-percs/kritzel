using System.IO;
using System.Text.Json;
using Kritzel.App.Speech;
using Kritzel.Core;
using Kritzel.Core.Calendar;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

/// <summary>
/// Private talk in the queue: looked for before a new transcript is written for
/// the first time, and in one that is there already when the check had to wait
/// or somebody asks for it.
/// </summary>
/// <remarks>
/// While it is not known whether a transcript may stay as it is, names, summary,
/// copies and the on_stop command wait. What a transcript waits for is written
/// down before the transcript is, so a crash never leaves an unchecked one that
/// looks like any other. With the switch off none of this leaves a trace.
/// </remarks>
public sealed partial class ProcessingCoordinator
{
    private static readonly string[] PrivateTalkMarkers =
        [PrivateTalkFiles.Requested, PrivateTalkFiles.Question, PrivateTalkFiles.Deferred, PrivateTalkFiles.Failed, PrivateTalkFiles.Off];

    /// <summary>Null in a queue that was given nowhere to keep what is taken out; nothing is looked for then.</summary>
    private readonly PrivateTalkService? privateTalk;

    /// <summary>For the tests, which stop it as a crash would.</summary>
    internal PrivateTalkService? PrivateTalk => privateTalk;

    /// <summary>Held by whoever reads a transcript and writes it back, so that no old one comes back over a cut one.</summary>
    private readonly SemaphoreSlim writing = new(1, 1);

    /// <summary>The words of this meeting have to go from wherever they were shown during the call.</summary>
    public event EventHandler<string>? LiveTextRemoved;

    private async Task<IDisposable> WritingAsync(CancellationToken cancellationToken)
    {
        await writing.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Written(writing);
    }

    private sealed class Written(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    // MARK: a new transcript

    /// <summary>Checks a transcript that was just made, writes it, cut or not, and settles its sound.</summary>
    /// <param name="store">Writes a transcript as the meeting's own.</param>
    /// <returns>Whether names, summary and copies may follow.</returns>
    private async Task<bool> StoreCheckedAsync(SessionAudio audio, string title, TranscriptDocument transcript, IReadOnlyDictionary<string, string> names, bool keep,
        Func<TranscriptDocument, CancellationToken, Task> store, CancellationToken cancellationToken)
    {
        var directory = audio.Directory;
        // They speak of an earlier transcript.
        foreach (var marker in PrivateTalkMarkers) File.Delete(Path.Combine(directory, marker));
        if (privateTalk is null || !settings().PrivateTalk.Enabled)
        {
            // "Nothing removed" was said of the transcript this one takes the place of.
            if (PrivateTalkFiles.Read(directory) is { Passages.Count: 0, Pending: null }) File.Delete(Path.Combine(directory, PrivateTalkFiles.Record));
            return await StoreUncutAsync().ConfigureAwait(false);
        }
        if (MeetingEgress.Route(EgressPurpose.PrivateTalk, settings()) is null)
        {
            await AtomicFiles.WriteTextAsync(Path.Combine(directory, PrivateTalkFiles.Off), PrivateTalkStatus.NoServiceReason, cancellationToken).ConfigureAwait(false);
            return await StoreUncutAsync().ConfigureAwait(false);
        }

        PrivateTalkPlan plan;
        try { plan = await FindPrivateTalkAsync(directory, title, transcript, names, cancellationToken).ConfigureAwait(false); }
        catch (ProcessingFailure failure)
        {
            await PrivateTalkFailedAsync(directory, failure, cancellationToken).ConfigureAwait(false);
            await store(transcript, cancellationToken).ConfigureAwait(false);
            await KeepTracksAsync().ConfigureAwait(false);
            return false;
        }
        if (plan.Ask)
        {
            PrivateTalkService.Ask(directory, transcript, plan);
            await store(transcript, cancellationToken).ConfigureAwait(false);
            await KeepTracksAsync().ConfigureAwait(false);
            PublishPrivateTalk(directory, "asked");
            return false;
        }
        await CutPrivateTalkAsync(directory, title, transcript, plan.Passages, store,
            (silences, token) => SettleAudioAsync(audio, keep, token, silences)).ConfigureAwait(false);
        if (plan.Passages.Count == 0) await ArchiveAudioAsync(audio, keep, cancellationToken).ConfigureAwait(false);
        return true;

        async Task<bool> StoreUncutAsync()
        {
            await store(transcript, cancellationToken).ConfigureAwait(false);
            await ArchiveAudioAsync(audio, keep, cancellationToken).ConfigureAwait(false);
            return true;
        }

        // A cut that comes later needs the tracks, to compress them only once they are silent.
        // Where no sound is kept, it goes now as ever.
        Task KeepTracksAsync() => keep && HasTracks(directory) ? Task.CompletedTask : ArchiveAudioAsync(audio, keep, cancellationToken);
    }

    private async Task ArchiveAudioAsync(SessionAudio audio, bool keep, CancellationToken cancellationToken)
    {
        try
        {
            await SettleAudioAsync(audio, keep, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The transcript is safe; the raw tracks stay rather than be lost to a failed archive.
            await LogAsync(audio.Directory, $"archive: {exception.Message}").ConfigureAwait(false);
        }
    }

    private static Task LogAsync(string directory, string line) =>
        File.AppendAllTextAsync(Path.Combine(directory, "transcribe.log"), $"{DateTimeOffset.UtcNow:O} {line}{Environment.NewLine}", CancellationToken.None);

    /// <summary>The transcript that is about to be replaced, or null when there is none that can be read.</summary>
    private static async Task<TranscriptDocument?> EarlierTranscriptAsync(string directory, CancellationToken cancellationToken)
    {
        if (!Has(directory, "transcript.json")) return null;
        try { return await ReadTranscriptAsync(directory, cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) when (exception is JsonException or InvalidDataException) { return null; }
    }

    // MARK: looking and cutting

    private Task<PrivateTalkPlan> FindPrivateTalkAsync(string directory, string title, TranscriptDocument transcript,
        IReadOnlyDictionary<string, string> names, CancellationToken cancellationToken)
    {
        currentProgress?.Begin(ProgressStep.PrivateTalk);
        Publish(directory, "private", T("Filtering private content…", "Private Inhalte werden gefiltert…"), true);
        var summary = settings().Summary;
        MeetingType? type = null;
        if (summary.MeetingTypes)
        {
            type = MeetingTypeChoice.Settle(directory, title, MeetingTypes.Load(templates ?? "", summary.Template));
            // It says nothing about the meeting.
            if (type.Id == MeetingTypes.Standard) type = null;
        }
        return privateTalk!.FindAsync(directory, title, transcript, type?.Name, names, cancellationToken);
    }

    /// <summary>Waits while no service can be reached, and gives up after five answers nobody could use.</summary>
    private async Task PrivateTalkFailedAsync(string directory, ProcessingFailure failure, CancellationToken cancellationToken)
    {
        await LogAsync(directory, $"private: {failure.Kind}: {failure.Message}").ConfigureAwait(false);
        await LanguageModelFailedAsync(directory, "private", failure,
            ledger => ledger.PrivateAttempts, (ledger, attempts) => ledger with { PrivateAttempts = attempts }, cancellationToken).ConfigureAwait(false);
        // Only now, so that it waits for the one or the other at any moment.
        File.Delete(Path.Combine(directory, PrivateTalkFiles.Requested));
        File.Delete(Path.Combine(directory, PrivateTalkFiles.Question));
    }

    private async Task CutPrivateTalkAsync(string directory, string title, TranscriptDocument transcript, IReadOnlyList<PrivatePassage> passages,
        Func<TranscriptDocument, CancellationToken, Task> write, Func<PrivateTalkSilences, CancellationToken, Task> silence)
    {
        // Cancelling a transcription must not stop a cut half way; quitting may, and the next launch finishes it.
        try { await privateTalk!.CutAsync(PrivateWork(directory, title, write, silence), transcript, passages, lifetime.Token).ConfigureAwait(false); }
        catch (ProcessingFailure failure) { await SoundNotSilencedAsync(directory, failure).ConfigureAwait(false); }
        CutDone(directory, wroteAnew: passages.Count > 0);
    }

    private PrivateTalkWork PrivateWork(string directory, string title, Func<TranscriptDocument, CancellationToken, Task> write, Func<PrivateTalkSilences, CancellationToken, Task> silence) =>
        new(directory, title, write, silence, () => LiveTextRemoved?.Invoke(this, directory)) { Filed = WasFiled(directory), OffsetMs = LargestOffset(directory) };

    /// <summary>The same for a transcript that is in the folder already.</summary>
    private PrivateTalkWork PrivateWork(string directory, string title) =>
        PrivateWork(directory, title, (document, token) => RewriteTranscriptAsync(directory, document, token), (silences, token) => SilenceLaterAsync(directory, silences, token));

    /// <summary>Whether copies were filed: they are, once, when the meeting is done for the first time. Judged by where they would go now.</summary>
    private bool WasFiled(string directory)
    {
        var export = settings().Export;
        return ReadLedger(directory).HookRan
            && (!string.IsNullOrWhiteSpace(export.Folder) || export.OneNote && !string.IsNullOrWhiteSpace(export.OneNoteSection) || export.SummaryTarget is not null);
    }

    private static void CutDone(string directory, bool wroteAnew)
    {
        var ledger = ReadLedger(directory);
        var next = ledger with { PrivateAttempts = 0, SummaryAttempts = wroteAnew ? 0 : ledger.SummaryAttempts };
        if (next != ledger) WriteLedger(directory, next);
    }

    private static async Task SoundNotSilencedAsync(string directory, ProcessingFailure failure)
    {
        await AtomicFiles.WriteTextAsync(Path.Combine(directory, PrivateTalkFiles.Deferred), failure.Message, CancellationToken.None).ConfigureAwait(false);
        await LogAsync(directory, $"private: {failure.Message}").ConfigureAwait(false);
    }

    private async Task RewriteTranscriptAsync(string directory, TranscriptDocument document, CancellationToken cancellationToken)
    {
        using var _ = await WritingAsync(cancellationToken).ConfigureAwait(false);
        var names = (await SpeakerFile.ReadAsync(directory, cancellationToken).ConfigureAwait(false)).Names;
        document = TranscriptEdits.Keep(document, await ReadTranscriptAsync(directory, cancellationToken).ConfigureAwait(false));
        await TranscriptWriter.WriteAsync(directory, await ReadTitleAsync(directory, cancellationToken).ConfigureAwait(false), document, names, cancellationToken,
            AttendeeFile.ReadIfEnabled(directory, settings())).ConfigureAwait(false);
        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    // MARK: sound of a transcript that is there already

    private static bool HasTracks(string directory) =>
        AudioPreprocessor.HasSamples(Path.Combine(directory, "mic.wav")) || AudioPreprocessor.HasSamples(Path.Combine(directory, "system.wav"));

    /// <remarks>
    /// With the raw tracks still there it is known when they began. A kept
    /// audio.m4a begins with its first track, and nobody wrote down whether the
    /// transcript counts from there or from the start of the recording. So the
    /// silence reaches further on both sides by the largest offset there can be:
    /// a second of work lost beside it is better than private talk left audible.
    /// </remarks>
    private async Task SilenceLaterAsync(string directory, PrivateTalkSilences silences, CancellationToken cancellationToken)
    {
        if (HasTracks(directory))
            await SettleAudioAsync(await LoadAudioAsync(directory, cancellationToken).ConfigureAwait(false), settings().KeepAudio, cancellationToken, silences).ConfigureAwait(false);
        else
            await Task.Run(() => PrivateTalkService.SilenceKept(directory, PrivateTalkCut.Widen(silences, LargestOffset(directory))), cancellationToken).ConfigureAwait(false);
        // Halves and drafts of the sound that a crash may have left.
        foreach (var name in new[] { ".archive-mic.wav", ".archive-system.wav", ".archive.wav", ".audio.m4a" }) File.Delete(Path.Combine(directory, name));
    }

    private static long LargestOffset(string directory)
    {
        try
        {
            using var meta = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "meta.json")));
            return meta.RootElement.TryGetProperty("start_offset_ms", out var offsets) && offsets.ValueKind == JsonValueKind.Object
                ? offsets.EnumerateObject().Select(offset => offset.Value.ValueKind == JsonValueKind.Number && offset.Value.TryGetInt64(out var ms) ? Math.Abs(ms) : 0).DefaultIfEmpty().Max()
                : 0;
        }
        catch (JsonException) { return 0; }
    }

    // MARK: a transcript that is there already

    private bool WillLookForPrivateTalk(string directory, bool transcribes) =>
        privateTalk is not null && (transcribes
            ? MeetingEgress.Route(EgressPurpose.PrivateTalk, settings()) is not null
            : Has(directory, PrivateTalkFiles.Requested) || Has(directory, PrivateTalkFiles.Deferred));

    /// <returns>Null when private talk has no say in it.</returns>
    private bool? PrivateTalkNeedsWork(string directory, AppSettings current)
    {
        if (privateTalk is null) return null;
        if (Has(directory, PrivateTalkFiles.Requested) || Has(directory, PrivateTalkFiles.Deferred) || PrivateTalkFiles.Read(directory)?.Pending is not null) return true;
        // Somebody has to answer first.
        if (Has(directory, PrivateTalkFiles.Question)) return false;
        if (Has(directory, PrivateTalkFiles.Failed)) return !current.PrivateTalk.Enabled;
        return null;
    }

    /// <summary>
    /// Finishes a cut that was interrupted, and looks for private talk where that
    /// had to wait or was asked for. Nothing of the kind, nothing happens.
    /// </summary>
    /// <returns>Whether names, summary and copies may follow.</returns>
    private async Task<bool> SettlePrivateTalkAsync(string directory, string title, CancellationToken cancellationToken)
    {
        if (privateTalk is null) return true;
        if (PrivateTalkFiles.Read(directory)?.Pending is not null)
        {
            try
            {
                if (await privateTalk.ResumeAsync(PrivateWork(directory, title), lifetime.Token).ConfigureAwait(false))
                {
                    CutDone(directory, wroteAnew: !Has(directory, "summary.md"));
                    return true;
                }
            }
            catch (ProcessingFailure failure)
            {
                await SoundNotSilencedAsync(directory, failure).ConfigureAwait(false);
                return true;
            }
        }

        var requested = Has(directory, PrivateTalkFiles.Requested);
        var enabled = settings().PrivateTalk.Enabled;
        if (!requested && (Has(directory, PrivateTalkFiles.Question) || enabled && Has(directory, PrivateTalkFiles.Failed)))
        {
            PublishPrivateTalk(directory, "deferred");
            return false;
        }
        if (requested || Has(directory, PrivateTalkFiles.Deferred))
        {
            var transcript = await ReadTranscriptAsync(directory, cancellationToken).ConfigureAwait(false);
            // The answer to a question needs no model, whatever has been switched off since.
            var passages = requested ? PrivateTalkService.Answered(directory, transcript) : null;
            if (passages is null && enabled && MeetingEgress.Route(EgressPurpose.PrivateTalk, settings()) is null)
                await AtomicFiles.WriteTextAsync(Path.Combine(directory, PrivateTalkFiles.Off), PrivateTalkStatus.NoServiceReason, cancellationToken).ConfigureAwait(false);
            else if (passages is null && enabled)
            {
                PrivateTalkPlan plan;
                try
                {
                    var names = (await SpeakerFile.ReadAsync(directory, cancellationToken).ConfigureAwait(false)).Names;
                    plan = await FindPrivateTalkAsync(directory, title, transcript, names, cancellationToken).ConfigureAwait(false);
                }
                catch (ProcessingFailure failure)
                {
                    await PrivateTalkFailedAsync(directory, failure, cancellationToken).ConfigureAwait(false);
                    return false;
                }
                if (plan.Ask)
                {
                    PrivateTalkService.Ask(directory, transcript, plan);
                    foreach (var marker in new[] { PrivateTalkFiles.Requested, PrivateTalkFiles.Deferred, PrivateTalkFiles.Failed }) File.Delete(Path.Combine(directory, marker));
                    PublishPrivateTalk(directory, "asked");
                    return false;
                }
                passages = plan.Passages;
            }
            if (passages is not null)
            {
                var work = PrivateWork(directory, title);
                await CutPrivateTalkAsync(directory, title, transcript, passages, work.Write, work.Silence).ConfigureAwait(false);
                if (passages.Count > 0) return true;
            }
        }
        // It goes on, uncut or with nothing found; what held it back is over.
        foreach (var marker in new[] { PrivateTalkFiles.Requested, PrivateTalkFiles.Question, PrivateTalkFiles.Deferred, PrivateTalkFiles.Failed })
            File.Delete(Path.Combine(directory, marker));
        // The tracks a cut would have needed.
        if (HasTracks(directory)) await ArchiveAudioAsync(await LoadAudioAsync(directory, cancellationToken).ConfigureAwait(false), settings().KeepAudio, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private void PublishPrivateTalk(string directory, string stage) => Publish(directory, stage, PrivateTalkStatus.Read(directory)?.Text ?? "", false);

    /// <summary>What to say instead of "Finished" while the kept sound still has the private parts.</summary>
    private string? SoundLeft(string directory) =>
        privateTalk is not null && PrivateTalkStatus.Read(directory) is { State: PrivateTalkState.SoundLeft } status ? status.Text : null;

    /// <summary>A summary written after the cut knows nothing of what was cut.</summary>
    private static void SummaryIsNew(string directory)
    {
        if (PrivateTalkFiles.Read(directory) is { OldSummary: true } record) PrivateTalkFiles.Write(directory, record with { OldSummary = null });
    }

    // MARK: what somebody decides

    /// <summary>Whether so much of a meeting may go, or whether a transcript that could not be checked may stay as it is.</summary>
    public void AnswerPrivateTalk(string directory, bool remove) => Decide(directory, () =>
    {
        if (remove)
        {
            File.WriteAllText(Path.Combine(directory, PrivateTalkFiles.Requested), "");
            return;
        }
        File.WriteAllText(Path.Combine(directory, PrivateTalkFiles.Off), PrivateTalkStatus.KeptReason);
        foreach (var marker in new[] { PrivateTalkFiles.Requested, PrivateTalkFiles.Question, PrivateTalkFiles.Deferred, PrivateTalkFiles.Failed })
            File.Delete(Path.Combine(directory, marker));
    });

    /// <summary>Looks for private talk in a meeting that is done already, for instance one from before there was a check.</summary>
    public void RemovePrivateTalk(string directory) => Decide(directory, () =>
    {
        File.WriteAllText(Path.Combine(directory, PrivateTalkFiles.Requested), "");
        File.Delete(Path.Combine(directory, PrivateTalkFiles.Off));
    });

    /// <summary>What can still be put back until midnight.</summary>
    public IReadOnlyList<RemovedTalk> RemovedPrivateTalk(string directory) => privateTalk?.Removed(directory) ?? [];

    /// <summary>
    /// Puts passages back into the transcript and has the summary written again.
    /// The sound stays silent, and copies that were filed stay as they are.
    /// </summary>
    /// <param name="ids">Which ones; null for all of them.</param>
    /// <returns>How many came back; 0 when it is after midnight.</returns>
    public async Task<int> BringBackPrivateTalkAsync(string directory, IReadOnlyCollection<int>? ids, CancellationToken cancellationToken = default)
    {
        directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        if (privateTalk is null) return 0;
        lock (queueLock)
            if (queued.Contains(directory) || !preparing.Add(directory)) throw Busy();
        int count;
        try
        {
            count = await privateTalk.BringBackAsync(directory, ids, (document, token) => RewriteTranscriptAsync(directory, document, token), cancellationToken).ConfigureAwait(false);
            if (count == 0) return 0;
            if (WasFiled(directory) && PrivateTalkFiles.Read(directory) is { } record) PrivateTalkFiles.Write(directory, record with { Filed = true });
            foreach (var marker in new[] { "summary.failed", "summary.deferred", "summary.off" }) File.Delete(Path.Combine(directory, marker));
            WriteLedger(directory, ReadLedger(directory) with { SummaryAttempts = 0 });
        }
        finally
        {
            lock (queueLock) preparing.Remove(directory);
        }
        Enqueue(directory);
        return count;
    }

    private void Decide(string directory, Action decision)
    {
        directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        if (!TryUseIdleSession(directory, () =>
        {
            decision();
            WriteLedger(directory, ReadLedger(directory) with { PrivateAttempts = 0 });
        })) throw Busy();
        Enqueue(directory);
    }

    private static InvalidOperationException Busy() => new(T(
        "Recording is currently processing",
        "Aufnahme wird gerade verarbeitet"));

    /// <summary>"Finish" on a meeting whose check waits or gave up. A cut of which only the sound is missing goes on by itself.</summary>
    private static void LookForPrivateTalkAgain(string directory)
    {
        if (!Has(directory, PrivateTalkFiles.Failed) && !Has(directory, PrivateTalkFiles.Deferred) || PrivateTalkFiles.Read(directory)?.Pending is not null) return;
        File.WriteAllText(Path.Combine(directory, PrivateTalkFiles.Requested), "");
        File.Delete(Path.Combine(directory, PrivateTalkFiles.Failed));
        File.Delete(Path.Combine(directory, PrivateTalkFiles.Deferred));
    }

    private async Task FinishCutBeforeAsync(string directory, CancellationToken cancellationToken)
    {
        if (privateTalk is null || PrivateTalkFiles.Read(directory)?.Pending is null) return;
        var work = PrivateWork(directory, await ReadTitleAsync(directory, cancellationToken).ConfigureAwait(false));
        try { await privateTalk.ResumeAsync(work, cancellationToken).ConfigureAwait(false); }
        catch (ProcessingFailure failure)
        {
            await SoundNotSilencedAsync(directory, failure).ConfigureAwait(false);
            throw new InvalidOperationException(failure.Message, failure);
        }
    }
}
