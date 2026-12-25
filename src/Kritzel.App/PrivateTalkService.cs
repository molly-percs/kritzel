using System.IO;
using System.Text;
using System.Text.Json;
using Kritzel.App.Speech;
using Kritzel.Core;
using Kritzel.Core.Calendar;
using Kritzel.Core.Captions;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

/// <summary>What only the one who processes the meeting can do for a cut.</summary>
/// <param name="Write">Writes the cut transcript as the meeting's own, transcript.md and transcript.json.</param>
/// <param name="Silence">
/// Leaves no private sound behind: silences what is kept and deletes the tracks it
/// was made from. May be called again after a crash.
/// </param>
/// <param name="ClearLive">Takes the meeting's words out of the main window, which showed them during the call.</param>
public sealed record PrivateTalkWork(
    string Directory,
    string Title,
    Func<TranscriptDocument, CancellationToken, Task> Write,
    Func<PrivateTalkSilences, CancellationToken, Task> Silence,
    Action ClearLive)
{
    /// <summary>Whether copies of the meeting were filed elsewhere already, which nobody can cut.</summary>
    public bool Filed { get; init; }

    /// <summary>
    /// How far the times of this transcript may be from those of the captions and
    /// of an earlier transcript: one made from the raw tracks counts from the
    /// start of the recording, one made from the kept sound from the first track.
    /// </summary>
    public long OffsetMs { get; init; }
}

/// <summary>A passage that can still be put back, and how its first line begins.</summary>
public sealed record RemovedTalk(int Id, long FromMs, string Words);

/// <summary>The steps of a cut, in their order. Between any two of them kritzel may stop.</summary>
internal enum PrivateTalkStep { Stored, Recorded, Written, Versions, Sound, Traces, Live }

/// <summary>
/// Finds the private talk in a transcript, takes it out of everything kritzel
/// keeps of the meeting, and puts it back until midnight.
/// </summary>
/// <remarks>
/// What is taken out is written to <see cref="RemovedTalkStore"/> first and
/// private.json says what is about to happen before it does, so a crash at any
/// point leaves either the uncut transcript, which is checked again, or a cut one
/// whose remaining traces <see cref="ResumeAsync"/> removes. It must not run for a
/// meeting while anything else works on it.
/// </remarks>
public sealed class PrivateTalkService
{
    /// <summary>What summary.stale says when something came back that the summary does not know.</summary>
    public const string BroughtBackReason = "private talk brought back";

    /// <summary>Teams writes a caption a moment after the words were said, and corrects it for a while.</summary>
    private const long CaptionMarginMs = 3000;

    private readonly Func<string?> backend;
    private readonly Func<string, string, CancellationToken, Task<string>> ask;
    private readonly RemovedTalkStore store;
    private readonly Func<AppSettings> settings;
    private readonly TimeProvider time;

    public PrivateTalkService(LanguageModels models, RemovedTalkStore store, Func<AppSettings> settings, TimeProvider time)
        : this(() => models.For(EgressPurpose.PrivateTalk).FirstOrDefault()?.Name,
            async (system, prompt, token) => (await models.AskAsync(EgressPurpose.PrivateTalk, system, prompt, token).ConfigureAwait(false)).Text,
            store, settings, time) { }

    internal PrivateTalkService(Func<string?> backend, Func<string, string, CancellationToken, Task<string>> ask,
        RemovedTalkStore store, Func<AppSettings> settings, TimeProvider time) =>
        (this.backend, this.ask, this.store, this.settings, this.time) = (backend, ask, store, settings, time);

    /// <summary>For the tests, which stop here as a crash would.</summary>
    internal Action<PrivateTalkStep>? Done { get; set; }

    // MARK: finding

    /// <summary>Asks the model what is private. Changes nothing.</summary>
    /// <param name="meetingType">What kind of meeting it is, if known: in an interview a life story is the work.</param>
    /// <remarks>
    /// How much text goes into one request is decided by the service asked first. If
    /// <c>auto</c> ends with Ollama after a larger one refused, the request is
    /// larger than Ollama's own would be, and its context length grows with it.
    /// </remarks>
    /// <exception cref="ProcessingFailure">No service could be reached, or its answer was unusable.</exception>
    public Task<PrivateTalkPlan> FindAsync(string directory, string title, TranscriptDocument transcript, string? meetingType,
        IReadOnlyDictionary<string, string>? names, CancellationToken cancellationToken) =>
        PrivateTalkFinder.FindAsync(transcript.Segments, title, meetingType, names,
            MeetingMarks.Read(directory).Select(mark => mark.AtMs).ToArray(),
            PrivateTalkPrompt.LimitFor(backend() ?? ""), ask, cancellationToken);

    /// <summary>Keeps what was found until somebody says whether so much of a meeting may go.</summary>
    public static void Ask(string directory, TranscriptDocument transcript, PrivateTalkPlan plan) =>
        PrivateTalkFiles.WriteQuestion(directory, new PrivateTalkQuestion(plan.Share, PrivateTalkFiles.Hash(transcript), plan.Passages));

    /// <summary>What was asked about, for "Remove". Null when the transcript is another one by now and has to be checked again.</summary>
    public static IReadOnlyList<PrivatePassage>? Answered(string directory, TranscriptDocument transcript) =>
        PrivateTalkFiles.ReadQuestion(directory) is { } question && question.Transcript == PrivateTalkFiles.Hash(transcript) ? question.Passages : null;

    // MARK: cutting

    /// <summary>
    /// Takes the passages out of the transcript, writes it, and removes them from
    /// everything else. No passages means the meeting was checked and nothing found.
    /// </summary>
    /// <param name="transcript">The uncut transcript the passages were found in. It is written nowhere but into the encrypted file, passage by passage.</param>
    /// <exception cref="ProcessingFailure">
    /// Everything is clean but the sound, which could not be silenced.
    /// <see cref="ResumeAsync"/> tries again, and until then the meeting must not be called clean.
    /// </exception>
    public async Task CutAsync(PrivateTalkWork work, TranscriptDocument transcript, IReadOnlyList<PrivatePassage> passages, CancellationToken cancellationToken)
    {
        var before = await SettledAsync(work.Directory, cancellationToken).ConfigureAwait(false);
        var cut = PrivateTalkCut.Apply(transcript, passages);
        if (passages.Count == 0)
        {
            await work.Write(cut, cancellationToken).ConfigureAwait(false);
            var record = (before ?? new PrivateTalkRecord(time.GetUtcNow(), [], [])) with { At = time.GetUtcNow() };
            PrivateTalkFiles.Write(work.Directory, record);
            await FinishAsync(work, record, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Passages of an earlier transcript go on counting and can still be put back.
        var known = before?.Passages ?? [];
        var next = known.Select(passage => passage.Id).DefaultIfEmpty().Max() + 1;
        var added = passages.Select((passage, index) => (Passage: passage, Id: next + index)).ToArray();
        var (id, expires) = store.Save(
        [
            .. Kept(before),
            .. added.Select(item => new RemovedPassage(item.Id, transcript.CreatedAt, PrivateTalkCut.Removed(transcript, item.Passage))),
        ]);
        Done?.Invoke(PrivateTalkStep.Stored);

        var pending = new PrivateTalkPending([.. before?.Pending?.Passages ?? [], .. added.Select(item => item.Id)], PrivateTalkFiles.Hash(cut));
        var after = new PrivateTalkRecord(time.GetUtcNow(), [.. known, .. added.Select(item => new PrivateTalkTime(item.Id, item.Passage.FromMs, item.Passage.ToMs))],
            before?.BroughtBack ?? [], id, expires, pending, work.Filed ? true : before?.Filed, before?.OldSummary);
        PrivateTalkFiles.Write(work.Directory, after);
        DeleteFile(before?.Store);
        Done?.Invoke(PrivateTalkStep.Recorded);

        await work.Write(cut, cancellationToken).ConfigureAwait(false);
        Done?.Invoke(PrivateTalkStep.Written);
        after = after with { Pending = pending with { Transcript = null } };
        PrivateTalkFiles.Write(work.Directory, after);
        await FinishAsync(work, after, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Finishes a cut that was interrupted after its transcript was written. One
    /// interrupted before that is forgotten, and the transcript has to be checked again.
    /// </summary>
    /// <returns>Whether there was one to finish.</returns>
    public async Task<bool> ResumeAsync(PrivateTalkWork work, CancellationToken cancellationToken)
    {
        if (await SettledAsync(work.Directory, cancellationToken).ConfigureAwait(false) is not { Pending: not null } record) return false;
        await FinishAsync(work, record, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>What private.json says, once it is known whether the cut it announces took place.</summary>
    private async Task<PrivateTalkRecord?> SettledAsync(string directory, CancellationToken cancellationToken)
    {
        var record = PrivateTalkFiles.Read(directory);
        if (record?.Pending is not { Transcript: { } expected } pending) return record;
        if (await ReadTranscriptAsync(directory, cancellationToken).ConfigureAwait(false) is { } transcript && PrivateTalkFiles.Hash(transcript) == expected)
        {
            record = record with { Pending = pending with { Transcript = null } };
            PrivateTalkFiles.Write(directory, record);
            return record;
        }
        var left = record.Passages.Where(passage => !pending.Passages.Contains(passage.Id)).ToArray();
        // Nobody may be offered to put back what is still there. Should the file be
        // locked, private.json no longer names those passages, and that decides.
        if (record.Store is { } id)
            try { store.Drop(id, pending.Passages); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or JsonException) { }
        if (left.Length == 0)
        {
            File.Delete(Path.Combine(directory, PrivateTalkFiles.Record));
            return null;
        }
        record = record with { Passages = left, Pending = null };
        PrivateTalkFiles.Write(directory, record);
        return record;
    }

    /// <summary>Everything after the transcript. Each part can be done twice.</summary>
    private async Task FinishAsync(PrivateTalkWork work, PrivateTalkRecord record, CancellationToken cancellationToken)
    {
        var directory = work.Directory;
        ProcessingFailure? failure = null;
        if (record.Pending is { } pending)
        {
            var times = record.Passages.Where(passage => pending.Passages.Contains(passage.Id) && !record.BroughtBack.Contains(passage.Id))
                .Select(passage => new Silence(passage.FromMs, passage.ToMs)).ToArray();
            var elsewhere = times.Select(time => new Silence(time.StartMs - work.OffsetMs, time.EndMs + work.OffsetMs)).ToArray();
            if (!pending.OnlySound)
            {
                await CleanVersionsAsync(work, elsewhere, cancellationToken).ConfigureAwait(false);
                Done?.Invoke(PrivateTalkStep.Versions);
            }
            var transcript = await ReadTranscriptAsync(directory, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("transcript.json is missing");
            try { await work.Silence(PrivateTalkCut.Silences(transcript.Segments, times), cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failure = new ProcessingFailure(FailureKind.Environmental, T(
                    $"Filtered in transcript but still present in audio: {exception.Message}",
                    $"Im Transkript entfernt jedoch noch im Audio enthalten: {exception.Message}"), exception);
            }
            if (failure is null) Done?.Invoke(PrivateTalkStep.Sound);
            if (!pending.OnlySound)
            {
                RemoveTraces(directory, elsewhere);
                Done?.Invoke(PrivateTalkStep.Traces);
                work.ClearLive();
                Done?.Invoke(PrivateTalkStep.Live);
            }
        }
        foreach (var name in new[] { PrivateTalkFiles.Deferred, PrivateTalkFiles.Failed, PrivateTalkFiles.Question, PrivateTalkFiles.Requested })
            File.Delete(Path.Combine(directory, name));
        if (record.Pending is not null)
            PrivateTalkFiles.Write(directory, record with
            {
                Pending = failure is null ? null : record.Pending with { OnlySound = true },
                // One that is still here after the cut could not be written again.
                OldSummary = record.Pending.OnlySound ? record.OldSummary : File.Exists(Path.Combine(directory, "summary.md")) ? true : null,
            });
        if (failure is not null) throw failure;
    }

    /// <summary>
    /// The transcripts of other engines, which count time as this one does, and
    /// the summaries written before the cut.
    /// </summary>
    private async Task CleanVersionsAsync(PrivateTalkWork work, IReadOnlyList<Silence> times, CancellationToken cancellationToken)
    {
        var current = settings();
        var attendees = AttendeeFile.ReadIfEnabled(work.Directory, current);
        var versions = Path.Combine(work.Directory, "transcripts");
        foreach (var version in Directory.Exists(versions) ? Directory.GetDirectories(versions) : [])
        {
            if (Path.GetFileName(version).StartsWith('.'))
            {
                // A copy that was never finished, which nobody would clean later.
                Directory.Delete(version, recursive: true);
                continue;
            }
            if (await ReadTranscriptAsync(version, cancellationToken).ConfigureAwait(false) is not { } transcript) continue;
            var kept = transcript.Segments.Where(segment => !times.Any(cut => Private(segment, cut))).ToArray();
            if (kept.Length == transcript.Segments.Count) continue;
            // The summary first: once the lines are gone nothing tells that it was written from them.
            File.Delete(Path.Combine(version, "summary.md"));
            File.Delete(Path.Combine(version, "summary.stale"));
            var names = (await SpeakerFile.ReadAsync(version, cancellationToken).ConfigureAwait(false)).Names;
            await TranscriptWriter.WriteAsync(version, work.Title, transcript with { Segments = kept }, names, cancellationToken, attendees).ConfigureAwait(false);
        }
        // Without a service for summaries the old one is all there will ever be, and stays.
        if (MeetingEgress.Route(EgressPurpose.Summary, current) is null || !File.Exists(Path.Combine(work.Directory, "summary.md"))) return;
        foreach (var name in new[] { "summary.failed", "summary.off", "summary.stale", "summary.md" }) File.Delete(Path.Combine(work.Directory, name));
    }

    /// <summary>
    /// Whether a line of another engine is part of what was cut. Engines draw lines
    /// differently, so a long one that only reaches into a passage goes too: this
    /// transcript is not the one people read, and what stays in it stays for good.
    /// </summary>
    private static bool Private(TranscriptSegment segment, Silence cut)
    {
        if (segment.StartMs > cut.EndMs || segment.EndMs < cut.StartMs) return false;
        var shared = Math.Min(segment.EndMs, cut.EndMs) - Math.Max(segment.StartMs, cut.StartMs);
        return shared >= 1000 || shared * 2 >= segment.EndMs - segment.StartMs;
    }

    /// <summary>What the engines and Teams left beside the recording with the same words in it.</summary>
    private void RemoveTraces(string directory, IReadOnlyList<Silence> times)
    {
        ProviderCache.Clear(directory);
        File.Delete(Path.Combine(directory, CallTranscriber.NotesFile));
        File.Delete(Path.Combine(directory, CallVoices.NotesFile));
        if (!settings().KeepAudio) File.Delete(Path.Combine(directory, SpeakingLog.FileName));
        else SpeakingLog.Remove(directory, [.. times.Select(cut => (cut.StartMs, cut.EndMs))]);
        var captions = Path.Combine(directory, CaptionLog.FileName);
        if (!File.Exists(captions)) return;
        // They only give names to a new transcript, and without sound there will be none.
        if (!settings().KeepAudio)
        {
            File.Delete(captions);
            return;
        }
        // Not by CaptionLog.Read, for which a file that is locked is an empty one.
        var lines = CaptionLog.Parse(File.ReadAllText(captions, Encoding.UTF8));
        var said = lines.Where(caption => times.Any(cut => caption.Ms >= cut.StartMs - CaptionMarginMs && caption.Ms <= cut.EndMs + CaptionMarginMs))
            .Select(caption => caption.Line).ToHashSet();
        // Every sighting of a line, because an earlier one holds the beginning of the same words.
        AtomicFiles.Write(captions, string.Concat(lines.Where(caption => !said.Contains(caption.Line)).Select(caption => CaptionLog.Format(caption) + "\n")));
    }

    /// <summary>
    /// Silences what is kept of a meeting already: audio.m4a, and an imported file,
    /// which becomes source.m4a.
    /// </summary>
    /// <param name="startMs">The time of the transcript at which the sound begins, see <see cref="AudioPreprocessor.Silence"/>.</param>
    public static void SilenceKept(string directory, PrivateTalkSilences silences, long startMs = 0)
    {
        if (silences.Microphone.Count + silences.Call.Count == 0) return;
        foreach (var path in Directory.GetFiles(directory))
            if (Path.GetFileName(path).Equals("audio.m4a", StringComparison.OrdinalIgnoreCase))
                AudioPreprocessor.SilenceCompressed(path, path, silences, startMs);
            else if (Path.GetFileNameWithoutExtension(path).Equals("source", StringComparison.OrdinalIgnoreCase))
                AudioPreprocessor.SilenceCompressed(path, Path.Combine(directory, "source.m4a"), silences, startMs);
    }

    // MARK: bringing back

    /// <summary>What can still be put back, in the order it was said. Empty after midnight.</summary>
    public IReadOnlyList<RemovedTalk> Removed(string directory) =>
        Kept(PrivateTalkFiles.Read(directory)).Where(passage => passage.Segments.Count > 0)
            .Select(passage => new RemovedTalk(passage.Id, passage.Segments[0].StartMs, FirstWords(passage.Segments[0].Text)))
            .OrderBy(passage => passage.FromMs).ToArray();

    /// <summary>
    /// Puts passages back into the transcript, where they stay: nothing checks it
    /// again by itself. The sound stays silent, and a summary is written anew.
    /// </summary>
    /// <param name="ids">Which ones; null for all of them.</param>
    /// <param name="write">Writes the transcript as the meeting's own.</param>
    /// <returns>How many came back; 0 when it is after midnight.</returns>
    public async Task<int> BringBackAsync(string directory, IReadOnlyCollection<int>? ids,
        Func<TranscriptDocument, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        if (await SettledAsync(directory, cancellationToken).ConfigureAwait(false) is not { } record) return 0;
        var back = Kept(record).Where(passage => ids is null || ids.Contains(passage.Id)).ToArray();
        if (back.Length == 0 || await ReadTranscriptAsync(directory, cancellationToken).ConfigureAwait(false) is not { } transcript) return 0;

        // First, because after a crash one summary too many is better than one that lacks what is back.
        if (File.Exists(Path.Combine(directory, "summary.md")))
            await AtomicFiles.WriteTextAsync(Path.Combine(directory, "summary.stale"), BroughtBackReason, cancellationToken).ConfigureAwait(false);
        var lines = back.SelectMany(passage => passage.Segments.Select(segment =>
            passage.Transcript == transcript.CreatedAt ? segment : segment with { Speaker = Side(segment.Speaker) }))
            // They may be there from a try that did not get further.
            .Where(line => !transcript.Segments.Any(there => there.StartMs == line.StartMs && there.EndMs == line.EndMs && there.Text == line.Text)).ToArray();
        if (lines.Length > 0)
            await write(transcript with { Segments = transcript.Segments.Concat(lines).OrderBy(segment => segment.StartMs).ToArray() }, cancellationToken).ConfigureAwait(false);
        PrivateTalkFiles.Write(directory, record with { BroughtBack = [.. record.BroughtBack, .. back.Select(passage => passage.Id)] });
        try { store.Drop(record.Store!, back.Select(passage => passage.Id).ToArray()); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // private.json says that they are back, and the file goes at midnight.
        }
        return back.Length;
    }

    /// <summary>For a meeting that is deleted, before its folder goes.</summary>
    public void Forget(string directory) => DeleteFile(PrivateTalkFiles.Read(directory)?.Store);

    /// <summary>What private.json says was cut and is not back yet, as long as its file may be read.</summary>
    private IEnumerable<RemovedPassage> Kept(PrivateTalkRecord? record) =>
        record is null ? [] : store.Read(record.Store).Where(passage =>
            record.Passages.Any(known => known.Id == passage.Id) && !record.BroughtBack.Contains(passage.Id)
            // Announced, and nobody knows yet whether it is out of the transcript.
            && !(record.Pending is { Transcript: not null } pending && pending.Passages.Contains(passage.Id)));

    private void DeleteFile(string? id)
    {
        try { store.Delete(id); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Encrypted, named nowhere any more, and gone at midnight.
        }
    }

    /// <summary>In another transcript the letters may stand for other people, but a side stays a side.</summary>
    private static string? Side(string? speaker) =>
        SpeakerLabels.IsMe(speaker) ? SpeakerLabels.Me : SpeakerLabels.IsThem(speaker) ? SpeakerLabels.Them : null;

    private static string FirstWords(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Take(6)) + (words.Length > 6 ? "…" : "");
    }

    private static async Task<TranscriptDocument?> ReadTranscriptAsync(string directory, CancellationToken cancellationToken)
    {
        var path = Path.Combine(directory, "transcript.json");
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<TranscriptDocument>(await AtomicFiles.ReadTextAsync(path, cancellationToken).ConfigureAwait(false)); }
        catch (JsonException) { return null; }
    }
}
