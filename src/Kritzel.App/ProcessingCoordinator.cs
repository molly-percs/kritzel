using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Kritzel.Core;
using Kritzel.Core.Calendar;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using Kritzel.App.Speech;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

/// <param name="Progress">
/// How far the session being worked on has come, read whenever it is drawn:
/// it moves between statuses, so the bar can fill without an event per step.
/// Null for a session that is only waiting its turn.
/// </param>
/// <param name="QueuePlace">
/// Where the session stands in the queue when the status was read: 0 for the
/// one being worked on, 1 for the next to come and so on, null for a session
/// that is not queued. Only <see cref="ProcessingCoordinator.StatusFor"/> fills
/// it, because a place goes stale the moment the session ahead finishes.
/// </param>
public sealed record ProcessingStatus(string? SessionDirectory, string Stage, string Message, bool IsBusy, ProcessingProgress? Progress = null,
    int? QueuePlace = null);

/// <summary>A session in the processing queue, with the title it is shown by.</summary>
public sealed record QueuedSession(string Directory, string Title);

/// <summary>
/// The processing queue as it stands: the session being worked on, with its
/// status, and the ones waiting behind it in the order they will be taken up.
/// </summary>
public sealed record ProcessingQueue(QueuedSession? Active, ProcessingStatus? ActiveStatus, IReadOnlyList<QueuedSession> Waiting)
{
    public static readonly ProcessingQueue Empty = new(null, null, []);

    /// <summary>0 for the session being worked on, 1 for the next and so on, null for one not in the queue.</summary>
    public int? PlaceOf(string directory)
    {
        if (Active is { } active && SameSession(active.Directory, directory)) return 0;
        for (var index = 0; index < Waiting.Count; index++)
            if (SameSession(Waiting[index].Directory, directory)) return index + 1;
        return null;
    }

    private static bool SameSession(string one, string other) =>
        string.Equals(one.TrimEnd(Path.DirectorySeparatorChar), other.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
}

/// <summary>What one session's processing has cost so far, kept in its processing.json.</summary>
/// <param name="PrivateAttempts">Tries at finding private talk that reached a model. Not written while there were none, as without that switch.</param>
public sealed record ProcessingLedger(
    int TranscribeAttempts = 0,
    int NamesAttempts = 0,
    int SummaryAttempts = 0,
    bool HookRan = false,
    bool NamesAsked = false,
    string? LastError = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int PrivateAttempts = 0);

/// <summary>
/// Turns recordings into transcripts, names and summaries, one session at a time.
/// </summary>
/// <remarks>
/// <para>
/// One worker takes the sessions strictly one after another, in the order they
/// were queued: a meeting that finished recording, an import, Finish and a new
/// transcript all join the end of the same line. Two transcriptions at once
/// would only share the processor and make both meetings late, and a line
/// that keeps its order is one people can read in the windows and on the bar.
/// </para>
/// <para>
/// What a failure costs depends on whose fault it was. A missing key, a model not
/// downloaded or no network is this computer's, and waits for the computer to
/// change without using up an attempt; only a failure of the recording itself
/// counts towards the three a transcription gets. Names and summaries give up
/// after five tries that reached a model, so a transcript is not re-sent to
/// every backend at every launch for ever. The on_stop command runs once, after
/// names and summary are done or definitively skipped.
/// </para>
/// </remarks>
public sealed partial class ProcessingCoordinator : IAsyncDisposable
{
    public const int TranscribeAttemptLimit = 3;
    public const int LanguageModelAttemptLimit = 5;

    private readonly Func<AppSettings> settings;
    private readonly Func<bool> configReadable;
    private readonly SecretStore secrets;
    private readonly ModelManager models;
    private readonly HttpClient httpClient;
    private readonly ISpeechService speech;
    private readonly IVoiceService? voices;
    private readonly LanguageModels languageModels;
    private readonly string? templates;
    private readonly Func<string, AppSettings, ITranscriptionEngine>? localEngineFactory;
    private readonly Channel<string> queue = Channel.CreateUnbounded<string>();
    private readonly CancellationTokenSource lifetime = new();
    private readonly HashSet<string> queued = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// The sessions waiting their turn, first come first. The channel only says
    /// that there is one more to take; which one is decided here, so two sessions
    /// queued at the same moment from two threads keep the order they are shown in.
    /// </summary>
    private readonly List<string> waiting = [];
    /// <summary>The title each queued session is shown by, read once when it joins the queue.</summary>
    private readonly ConcurrentDictionary<string, string> titles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock queueLock = new();
    private readonly HashSet<string> again = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> preparing = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> held = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ProcessingStatus> statuses = new(StringComparer.OrdinalIgnoreCase);
    private string? current;
    /// <summary>Cancels the session being worked on, and only that one; linked to the queue's lifetime.</summary>
    private CancellationTokenSource? currentRun;
    /// <summary>How far the session being worked on has come; every busy status about it carries it.</summary>
    private ProcessingProgress? currentProgress;
    /// <summary>
    /// What a second of audio took the last time each local model transcribed,
    /// so the next session's first chunk creeps at a measured pace rather than a guess.
    /// </summary>
    private readonly ConcurrentDictionary<string, double> secondsPerUnit = new(StringComparer.OrdinalIgnoreCase);
    private Task? worker;

    /// <summary>
    /// Left in a session whose transcription somebody stopped: the queue passes
    /// it by from then on, at every rescan and launch, until Finish or a new
    /// transcript asks for it again. Its text is what the session says it is.
    /// </summary>
    public const string CancelledMarker = "transcribe.cancelled";

    internal ProcessingCoordinator(
        Func<AppSettings> settings,
        Func<bool> configReadable,
        SecretStore secrets,
        ModelManager models,
        HttpClient httpClient,
        ISpeechService speech,
        Func<string, AppSettings, ITranscriptionEngine>? localEngineFactory = null,
        IVoiceService? voices = null,
        string? templates = null,
        RemovedTalkStore? removed = null,
        TimeProvider? time = null)
    {
        this.templates = templates;
        this.settings = settings;
        this.configReadable = configReadable;
        this.secrets = secrets;
        this.models = models;
        this.httpClient = httpClient;
        this.speech = speech;
        this.voices = voices;
        this.localEngineFactory = localEngineFactory;
        languageModels = new LanguageModels(httpClient, secrets, settings);
        privateTalk = removed is null ? null : new PrivateTalkService(languageModels, removed, settings, time ?? TimeProvider.System);
    }

    public event EventHandler<ProcessingStatus>? StatusChanged;
    public event EventHandler? SessionsChanged;
    /// <summary>A session joined the queue, came up or left it.</summary>
    public event EventHandler? QueueChanged;

    public LanguageModels LanguageModels => languageModels;

    public ProcessingStatus? StatusFor(string directory)
    {
        directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        lock (queueLock)
        {
            if (preparing.Contains(directory))
                return new(directory, "preparing", T("Preparing processing…", "Verarbeitung wird vorbereitet…"), true);
            return statuses.GetValueOrDefault(directory) is { } status
                ? status with { IsBusy = queued.Contains(directory), QueuePlace = PlaceLocked(directory) } : null;
        }
    }

    /// <summary>The session being worked on and the ones waiting behind it, as they stand now.</summary>
    public ProcessingQueue Queue
    {
        get
        {
            string? active;
            List<string> next;
            lock (queueLock)
            {
                active = current;
                next = [.. waiting];
            }
            if (active is null && next.Count == 0) return ProcessingQueue.Empty;
            return new ProcessingQueue(active is null ? null : Entry(active), active is null ? null : StatusFor(active),
                next.Select(Entry).ToList());
        }
    }

    private QueuedSession Entry(string directory) => new(directory, titles.GetValueOrDefault(directory) ?? Path.GetFileName(directory));

    private int? PlaceLocked(string directory)
    {
        if (string.Equals(current, directory, StringComparison.OrdinalIgnoreCase)) return 0;
        var index = waiting.FindIndex(item => string.Equals(item, directory, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? null : index + 1;
    }

    /// <summary>Reserve this session while an action changes its files; other sessions can still queue.</summary>
    internal bool TryUseIdleSession(string directory, Action action)
    {
        directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        lock (queueLock)
        {
            if (queued.Contains(directory) || !preparing.Add(directory)) return false;
        }
        try { action(); return true; }
        finally { lock (queueLock) preparing.Remove(directory); }
    }

    public bool IsBusy
    {
        get { lock (queueLock) return queued.Count > 0; }
    }

    public void Start()
    {
        worker ??= Task.Run(() => WorkerAsync(lifetime.Token));
        Rescan();
    }

    /// <summary>
    /// Queues every session that has work left. Called at launch, when settings
    /// change — a new key, a model downloaded — when the network comes back, and
    /// on a slow clock, which is what lets an environmental failure recover.
    /// </summary>
    public void Rescan()
    {
        var root = settings().RecordingsDirectory;
        try
        {
            if (!Directory.Exists(root)) return;
            // Oldest first: a session's folder begins with the date and time it
            // started, so the order of the names is the order of the meetings,
            // and the queue takes them up in the order they were recorded.
            foreach (var directory in Directory.EnumerateDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (NeedsWork(directory)) Enqueue(directory, rescan: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A recordings folder on a share that just went away; the next rescan tries again.
        }
    }

    private bool NeedsWork(string directory)
    {
        if (Path.GetFileName(directory).StartsWith('.')) return false;
        if (!File.Exists(Path.Combine(directory, "meta.json")) || File.Exists(Path.Combine(directory, ".recording.json"))) return false;
        if (Has(directory, "transcribe.failed") || Has(directory, CancelledMarker)) return false;
        if (Has(directory, "transcribe.off")) return !ReadLedger(directory).HookRan;
        if (!Has(directory, "transcript.json") || Has(directory, TranscriptVersions.RequestFile)) return true;
        var current = settings();
        if (PrivateTalkNeedsWork(directory, current) is { } needed) return needed;
        // A session finished while naming or summaries were off stays that way:
        // switching them on is not a request to send every old meeting to a model.
        // Finish on the session is.
        var namesPending = current.SpeakerNames.Enabled && !Has(directory, "speakers.json") && !Has(directory, "speakers.failed") && !Has(directory, "speakers.off");
        var summaryPending = current.Summary.IsOn && (!Has(directory, "summary.md") || Has(directory, "summary.stale"))
                             && !Has(directory, "summary.failed") && !Has(directory, "summary.off");
        return namesPending || summaryPending || !ReadLedger(directory).HookRan;
    }

    /// <summary>
    /// Keeps a finished recording out of the queue while the person is asked
    /// whether to keep it: a rescan in that minute must not start transcribing
    /// a meeting about to be thrown away, nor hold its folder while it is renamed.
    /// The hold lives in memory only, so a session held when kritzel quit is simply
    /// processed at the next launch.
    /// </summary>
    public void Hold(string sessionDirectory)
    {
        var directory = Path.GetFullPath(sessionDirectory).TrimEnd(Path.DirectorySeparatorChar);
        lock (queueLock) held.Add(directory);
    }

    public void Release(string sessionDirectory)
    {
        var directory = Path.GetFullPath(sessionDirectory).TrimEnd(Path.DirectorySeparatorChar);
        lock (queueLock) held.Remove(directory);
    }

    /// <summary>Whether a finished recording still waits for the question after the meeting.</summary>
    public bool IsHeld(string sessionDirectory)
    {
        var directory = Path.GetFullPath(sessionDirectory).TrimEnd(Path.DirectorySeparatorChar);
        lock (queueLock) return held.Contains(directory);
    }

    public void Enqueue(string sessionDirectory) => Enqueue(sessionDirectory, rescan: false);

    /// <param name="rescan">
    /// Whether a rescan found the session. A rescan sees the session being
    /// worked on as unfinished because it is, and sending it round again after
    /// would put a meeting that just finished back at the end of the queue.
    /// </param>
    private void Enqueue(string sessionDirectory, bool rescan)
    {
        var directory = Path.GetFullPath(sessionDirectory).TrimEnd(Path.DirectorySeparatorChar);
        lock (queueLock)
        {
            if (preparing.Contains(directory) || held.Contains(directory)) return;
            if (!queued.Add(directory))
            {
                // Asked for while it is being worked on: go round once more after,
                // so a change made mid-pass is not lost to the pass that missed it.
                if (!rescan && string.Equals(current, directory, StringComparison.OrdinalIgnoreCase)) again.Add(directory);
                return;
            }
            waiting.Add(directory);
        }
        titles[directory] = TitleOf(directory);
        Publish(directory, "queued", T("Queued for processing", "Wartet auf Verarbeitung"), true);
        queue.Writer.TryWrite(directory);
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The meeting's title for the queue, or its folder's name when meta.json cannot say.</summary>
    private static string TitleOf(string directory)
    {
        try
        {
            using var meta = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "meta.json")));
            if (meta.RootElement.TryGetProperty("title", out var value) && value.ValueKind == JsonValueKind.String
                && value.GetString() is { } title && !string.IsNullOrWhiteSpace(title))
                return title.Trim();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) { }
        return Path.GetFileName(directory);
    }

    public Task EnsureLocalModelAsync(string model, CancellationToken cancellationToken = default) =>
        models.EnsureReadyAsync(model, cancellationToken);

    public async Task<string> ImportAsync(string source, CancellationToken cancellationToken = default)
    {
        var root = settings().RecordingsDirectory;
        var started = DateTimeOffset.Now;
        var title = Path.GetFileNameWithoutExtension(source);
        var baseName = $"{started:yyyy.MM.dd-HHmm} {title}";
        var directory = Path.Combine(root, baseName);
        for (var suffix = 2; Directory.Exists(directory); suffix++) directory = Path.Combine(root, $"{baseName}-{suffix}");
        // Copied under a hidden name and renamed once whole, so a rescan never
        // picks up half a file.
        var staging = Path.Combine(root, "." + Path.GetFileName(directory));
        Directory.CreateDirectory(staging);
        var destination = Path.Combine(staging, "source" + Path.GetExtension(source).ToLowerInvariant());
        await using (var input = File.OpenRead(source))
        await using (var output = File.Create(destination))
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        var duration = AudioPreprocessor.DurationSeconds(destination);
        await AtomicFiles.WriteJsonAsync(Path.Combine(staging, "meta.json"), new
        {
            started,
            ended = started.AddSeconds(duration),
            duration_seconds = duration,
            title,
            trigger = "import",
            stop_reason = "imported",
            platform = "windows",
            files = new { source = Path.GetFileName(destination) },
        }, cancellationToken).ConfigureAwait(false);
        Directory.Move(staging, directory);
        Enqueue(directory);
        SessionsChanged?.Invoke(this, EventArgs.Empty);
        return directory;
    }

    /// <summary>
    /// "Finish": clears what gave up or is waiting and tries again, keeping the
    /// transcript and every name somebody typed.
    /// </summary>
    public void Finish(string directory)
    {
        directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        if (!TryUseIdleSession(directory, () =>
        {
            foreach (var marker in new[] { "transcribe.failed", "transcribe.deferred", CancelledMarker, "speakers.failed", "speakers.deferred", "speakers.off",
                     "summary.failed", "summary.deferred", "summary.off" })
                File.Delete(Path.Combine(directory, marker));
            LookForPrivateTalkAgain(directory);
            WriteLedger(directory, ReadLedger(directory) with { TranscribeAttempts = 0, NamesAttempts = 0, SummaryAttempts = 0, PrivateAttempts = 0, LastError = null });
        })) return;
        Enqueue(directory);
    }

    /// <summary>
    /// Stops the transcription of one session, the one being worked on when none
    /// is named. Nothing is deleted: the
    /// recording stays, the session is marked so the queue does not take it up
    /// again by itself, and Finish resumes it. The sessions after it go on.
    /// </summary>
    /// <returns>Whether there was such a session in the queue.</returns>
    public bool Cancel(string? sessionDirectory = null)
    {
        string directory;
        CancellationTokenSource? run;
        bool wasWaiting;
        lock (queueLock)
        {
            if ((sessionDirectory is null ? current : Path.GetFullPath(sessionDirectory).TrimEnd(Path.DirectorySeparatorChar)) is not { } chosen
                || !queued.Contains(chosen)) return false;
            directory = chosen;
            run = string.Equals(current, directory, StringComparison.OrdinalIgnoreCase) ? currentRun : null;
            again.Remove(directory);
            // A session still waiting its turn leaves the line at once, so the
            // windows stop counting it. The token it left in the channel finds
            // nobody waiting for it and is passed over.
            wasWaiting = !string.Equals(current, directory, StringComparison.OrdinalIgnoreCase) && waiting.Remove(directory);
            if (wasWaiting) queued.Remove(directory);
        }
        try
        {
            File.WriteAllText(Path.Combine(directory, CancelledMarker), CancelledMessage);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Without the marker a rescan may take it up again; it is stopped now all the same.
        }
        run?.Cancel();
        if (wasWaiting)
        {
            Publish(directory, "cancelled", CancelledMessage, false);
            QueueChanged?.Invoke(this, EventArgs.Empty);
        }
        return true;
    }

    private static string CancelledMessage =>
        T("Transcription cancelled: click Finish to resume", "Transkription abgebrochen: über Fertigstellen fortsetzen");

    /// <summary>
    /// Transcribes a session again, optionally with a particular engine, which is
    /// remembered by the session so a queue draining in the background never
    /// substitutes its own. Provider caches go, or a corrected language would
    /// return the old text. The existing transcript and names remain available
    /// until the replacement succeeds; completed versions are archived separately.
    /// </summary>
    public async Task RetranscribeAsync(string directory, string? engine, CancellationToken cancellationToken = default)
    {
        directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        lock (queueLock)
        {
            if (queued.Contains(directory) || !preparing.Add(directory))
                throw new InvalidOperationException(T(
                    "Recording is currently processing",
                    "Aufnahme wird gerade verarbeitet"));
        }
        try
        {
            // First, or the new transcript would hear what a cut has yet to silence.
            await FinishCutBeforeAsync(directory, cancellationToken).ConfigureAwait(false);
            var audio = await LoadAudioAsync(directory, cancellationToken).ConfigureAwait(false);
            if (!audio.HasAudio)
                throw new InvalidOperationException(T(
                    "Audio file was deleted after transcription",
                    "Audiodatei wurde nach der Transkription gelöscht"));
            ProviderCache.Clear(directory);
            File.Delete(Path.Combine(directory, CallTranscriber.NotesFile));
            File.Delete(Path.Combine(directory, CallVoices.NotesFile));
            foreach (var file in (string[])["transcribe.failed", "transcribe.deferred", "transcribe.off", CancelledMarker,
                         "speakers.failed", "speakers.deferred", "summary.failed", "summary.deferred", .. PrivateTalkMarkers])
                File.Delete(Path.Combine(directory, file));
            engine ??= settings().Transcription.Engine;
            var choice = Path.Combine(directory, "transcribe.engine");
            await AtomicFiles.WriteTextAsync(choice, engine, cancellationToken).ConfigureAwait(false);
            // on_stop has had its run for this session; a new transcript does not earn another.
            WriteLedger(directory, new ProcessingLedger(HookRan: ReadLedger(directory).HookRan));
            await AtomicFiles.WriteTextAsync(Path.Combine(directory, TranscriptVersions.RequestFile), engine, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (queueLock) preparing.Remove(directory);
        }
        Enqueue(directory);
    }

    public async Task SetSpeakerNameAsync(string directory, string label, string name, CancellationToken cancellationToken = default, string? title = null)
    {
        // Read and written in one go: a cut in between would come undone.
        using var _ = await WritingAsync(cancellationToken).ConfigureAwait(false);
        var transcript = await ReadTranscriptAsync(directory, cancellationToken).ConfigureAwait(false);
        var file = await SpeakerFile.ReadAsync(directory, cancellationToken).ConfigureAwait(false);
        var names = new Dictionary<string, string>(file.Names);
        var sources = new Dictionary<string, string>(file.Sources);
        if (string.IsNullOrWhiteSpace(name))
        {
            names.Remove(label);
            sources.Remove(label);
        }
        else
        {
            names[label] = name.Trim();
            sources[label] = "manual";
        }
        await SpeakerFile.WriteAsync(directory, names, sources, cancellationToken).ConfigureAwait(false);
        await TranscriptWriter.WriteAsync(directory, title ?? await ReadTitleAsync(directory, cancellationToken), transcript, names, cancellationToken,
                AttendeeFile.ReadIfEnabled(directory, settings()))
            .ConfigureAwait(false);
        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>What summary.stale says when the transcript is the same and only the summary is to be another one.</summary>
    public const string RewriteReason = "type";

    /// <summary>
    /// The type of meeting somebody chose for a summary, which is then written
    /// again. The one there is stays readable until the new one is done; copies
    /// filed elsewhere stay as they are.
    /// </summary>
    public void SetMeetingType(string directory, string id)
    {
        directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        if (!TryUseIdleSession(directory, () =>
        {
            new MeetingTypeChoice(id, ByUser: true).Write(directory);
            // One already out of date for another reason stays so for that one.
            if (Has(directory, "summary.md") && !Has(directory, "summary.stale"))
                AtomicFiles.Write(Path.Combine(directory, "summary.stale"), RewriteReason);
            foreach (var marker in new[] { "summary.failed", "summary.deferred", "summary.off" }) File.Delete(Path.Combine(directory, marker));
            WriteLedger(directory, ReadLedger(directory) with { SummaryAttempts = 0 });
        }))
            throw new InvalidOperationException(T(
                "Recording is currently processing",
                "Aufnahme wird gerade verarbeitet"));
        Enqueue(directory);
    }

    private async Task WorkerAsync(CancellationToken cancellationToken)
    {
        try
        {
            // One session at a time: the next is not taken until this loop has
            // finished every step of the last, its export and hook included.
            await foreach (var _ in queue.Reader.ReadAllAsync(cancellationToken))
            {
                using var run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var completed = false;
                string directory;
                lock (queueLock)
                {
                    if (waiting.Count == 0) continue;
                    directory = waiting[0];
                    waiting.RemoveAt(0);
                    current = directory;
                    currentRun = run;
                }
                QueueChanged?.Invoke(this, EventArgs.Empty);
                try
                {
                    await ProcessAsync(directory, run.Token).ConfigureAwait(false);
                    completed = true;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (OperationCanceledException) when (run.IsCancellationRequested)
                {
                    Publish(directory, "cancelled", CancelledMessage, false);
                }
                catch (Exception exception)
                {
                    // Nothing one session does may stop the queue for the others:
                    // it is written down, and the session waits for the next pass.
                    try
                    {
                        await File.AppendAllTextAsync(Path.Combine(directory, "transcribe.log"),
                            $"{DateTimeOffset.UtcNow:O} {exception}{Environment.NewLine}", CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception logging) when (logging is IOException or UnauthorizedAccessException) { }
                    Publish(directory, "deferred", exception.Message, false);
                    ScheduleRetry(directory, TimeSpan.FromMinutes(10));
                }
                finally
                {
                    bool repeat;
                    lock (queueLock)
                    {
                        queued.Remove(directory);
                        current = null;
                        currentRun = null;
                        currentProgress = null;
                        repeat = again.Remove(directory);
                    }
                    // Cancelled in the moment after the work was done: the work
                    // stands, and so the marker that would hold it back goes.
                    if (completed && run.IsCancellationRequested)
                        File.Delete(Path.Combine(directory, CancelledMarker));
                    SessionsChanged?.Invoke(this, EventArgs.Empty);
                    QueueChanged?.Invoke(this, EventArgs.Empty);
                    if (repeat) Enqueue(directory);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task ProcessAsync(string directory, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directory) || !File.Exists(Path.Combine(directory, "meta.json"))) return;
        if (Has(directory, CancelledMarker))
        {
            Publish(directory, "cancelled", CancelledMessage, false);
            return;
        }
        if (!configReadable())
        {
            Publish(directory, "deferred", T("Waiting for valid config.json", "Wartet auf gültige config.json"), false);
            return;
        }

        var current = settings();
        var title = await ReadTitleAsync(directory, cancellationToken).ConfigureAwait(false);
        var ledger = ReadLedger(directory);
        var transcribes = !Has(directory, "transcript.json") || Has(directory, TranscriptVersions.RequestFile);
        var progress = new ProcessingProgress(transcribes, privateTalk: WillLookForPrivateTalk(directory, transcribes));
        lock (queueLock) currentProgress = progress;

        if (transcribes)
        {
            if (Has(directory, "transcribe.failed")) return;
            if (!current.Transcription.Enabled && !Has(directory, TranscriptVersions.RequestFile))
            {
                await AtomicFiles.WriteTextAsync(Path.Combine(directory, "transcribe.off"), "disabled", cancellationToken).ConfigureAwait(false);
                await RunHookOnceAsync(directory, cancellationToken).ConfigureAwait(false);
                Publish(directory, "complete", T("Recording saved (transcription is off)", "Aufnahme gespeichert (Transkription ist aus)"), false);
                return;
            }
            var transcribed = await TranscribeAsync(directory, title, ledger, cancellationToken).ConfigureAwait(false);
            if (!transcribed) return;
            ledger = ReadLedger(directory);
        }
        else if (!await SettlePrivateTalkAsync(directory, title, cancellationToken).ConfigureAwait(false)) return;

        var transcript = await ReadTranscriptAsync(directory, cancellationToken).ConfigureAwait(false);
        var namesSettled = await NameSpeakersAsync(directory, title, transcript, cancellationToken).ConfigureAwait(false);
        var summarySettled = await SummarizeAsync(directory, cancellationToken).ConfigureAwait(false);
        if (!namesSettled || !summarySettled) return;

        progress.Begin(ProgressStep.Finishing);
        await RunHookOnceAsync(directory, cancellationToken).ConfigureAwait(false);
        progress.Complete();
        var left = SoundLeft(directory);
        // Said once as the end of the meeting, and quietly each time silencing the sound is tried again.
        Publish(directory, left is null || !ledger.HookRan ? "complete" : "deferred", left ?? T($"Finished {title}", $"Fertig: {title}"), false);
    }

    /// <returns>Whether there is now a transcript to go on with. One that may still hold private talk is there and waits.</returns>
    private async Task<bool> TranscribeAsync(string directory, string title, ProcessingLedger ledger, CancellationToken cancellationToken)
    {
        var current = settings();
        currentProgress?.Begin(ProgressStep.Transcribing);
        Publish(directory, "transcribing", T("Transcribing…", "Transkribiere…"), true);
        var audio = await LoadAudioAsync(directory, cancellationToken).ConfigureAwait(false);
        if (!audio.HasAudio)
        {
            await GiveUpAsync(directory, T("Recording contains silence only", "Aufnahme enthält nur Stille"), cancellationToken).ConfigureAwait(false);
            return false;
        }

        var engine = ReadText(directory, "transcribe.engine") ?? current.Transcription.Engine;
        var plan = EngineResolver.Plan(engine, current.Transcription.Cloud,
            provider => EngineResolver.ServiceReady(provider, current.Transcription, secrets.Get), models.IsReady);
        if (!plan.Usable)
        {
            await DeferAsync(directory, "transcribe.deferred", plan.Missing!, cancellationToken).ConfigureAwait(false);
            return false;
        }

        try
        {
            var transcript = await RunPlanAsync(plan, audio, current, cancellationToken).ConfigureAwait(false);
            if (audio.BothSides)
                transcript = transcript with { Segments = TranscriptEchoFilter.Filter(transcript.Segments) };
            if (transcript.Segments.All(segment => string.IsNullOrWhiteSpace(segment.Text)))
            {
                await GiveUpAsync(directory, T("Recording contains silence only", "Aufnahme enthält nur Stille"), cancellationToken).ConfigureAwait(false);
                return false;
            }
            var speakers = await SpeakerFile.ReadAsync(directory, cancellationToken).ConfigureAwait(false);
            var replacing = Has(directory, TranscriptVersions.RequestFile);
            IReadOnlyDictionary<string, string> names = replacing
                ? speakers.Names.Where(pair => speakers.Sources.GetValueOrDefault(pair.Key) == "manual").ToDictionary()
                : speakers.Names;
            // Teams captions name the call side before the transcript is first written; see TeamsCaptionNaming.
            var captioned = TeamsCaptionNaming.Apply(directory, transcript, names, current);
            if (replacing && names.Count > 0)
            {
                var carried = SpeakerLabels.Carry(names, await EarlierTranscriptAsync(directory, cancellationToken).ConfigureAwait(false), captioned.Transcript);
                if (carried.Count != names.Count)
                {
                    names = carried;
                    captioned = TeamsCaptionNaming.Apply(directory, transcript, names, current);
                }
            }
            var known = TeamsCaptionNaming.Merge(names, captioned);
            WriteLedger(directory, ReadLedger(directory) with { LastError = null });
            return await StoreCheckedAsync(audio, title, LookUp(directory, captioned.Transcript, known), known, current.KeepAudio, StoreAsync, cancellationToken).ConfigureAwait(false);

            async Task StoreAsync(TranscriptDocument document, CancellationToken token)
            {
                using var _ = await WritingAsync(token).ConfigureAwait(false);
                await TranscriptVersions.ArchiveCurrentAsync(directory, token).ConfigureAwait(false);
                if (replacing && Has(directory, "summary.md"))
                    await AtomicFiles.WriteTextAsync(Path.Combine(directory, "summary.stale"), "retranscribed", token).ConfigureAwait(false);
                await TranscriptWriter.WriteAsync(directory, title, document, known, token, AttendeeFile.ReadIfEnabled(directory, settings())).ConfigureAwait(false);
                if (replacing)
                {
                    if (names.Count == 0) File.Delete(Path.Combine(directory, "speakers.json"));
                    else await SpeakerFile.WriteAsync(directory, names, names.ToDictionary(pair => pair.Key, _ => "manual"), token).ConfigureAwait(false);
                    foreach (var marker in new[] { TranscriptVersions.RequestFile, "speakers.off", "summary.off" })
                        File.Delete(Path.Combine(directory, marker));
                }
                await TeamsCaptionNaming.SaveAsync(directory, captioned, token).ConfigureAwait(false);
                File.Delete(Path.Combine(directory, "transcribe.deferred"));
                SessionsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (ProcessingFailure failure)
        {
            await File.AppendAllTextAsync(Path.Combine(directory, "transcribe.log"),
                $"{DateTimeOffset.UtcNow:O} {failure.Kind}: {failure.Message}{Environment.NewLine}", cancellationToken).ConfigureAwait(false);
            if (failure.Kind != FailureKind.Recording)
            {
                await DeferAsync(directory, "transcribe.deferred", failure.Message, cancellationToken).ConfigureAwait(false);
                if (failure.Kind == FailureKind.Transient) ScheduleRetry(directory, TimeSpan.FromMinutes(2));
                return false;
            }
            var attempts = ledger.TranscribeAttempts + 1;
            WriteLedger(directory, ReadLedger(directory) with { TranscribeAttempts = attempts, LastError = failure.Message });
            if (attempts >= TranscribeAttemptLimit)
            {
                await GiveUpAsync(directory, failure.Message, cancellationToken).ConfigureAwait(false);
                return false;
            }
            await DeferAsync(directory, "transcribe.deferred", failure.Message, cancellationToken).ConfigureAwait(false);
            ScheduleRetry(directory, TimeSpan.FromSeconds(30));
            return false;
        }
    }

    /// <summary>
    /// The cloud first when the plan has one, and this computer's model only when
    /// the cloud could not be reached or was busy — for this session alone.
    /// </summary>
    private async Task<TranscriptDocument> RunPlanAsync(EnginePlan plan, SessionAudio audio, AppSettings current, CancellationToken cancellationToken)
    {
        var progress = currentProgress;
        if (plan.Cloud is { } cloud)
        {
            try
            {
                // A service answers only when it is done, so its bar creeps by
                // a guess: an upload and a few seconds per minute of audio.
                progress?.Begin(ProgressStep.Transcribing, TimeSpan.FromSeconds(30 + 0.1 * AudioSeconds(audio)));
                return await CreateCloud(cloud, current, cache: true).TranscribeAsync(audio, cancellationToken).ConfigureAwait(false);
            }
            catch (ProcessingFailure failure) when (plan.Local is not null && failure.Kind != FailureKind.Recording)
            {
                await File.AppendAllTextAsync(Path.Combine(audio.Directory, "transcribe.log"),
                    $"{DateTimeOffset.UtcNow:O} {cloud} → {plan.Local}: {failure.Message}{Environment.NewLine}", cancellationToken).ConfigureAwait(false);
            }
        }
        var engine = CreateLocal(plan.Local!, current);
        if (engine is not LocalTranscriptionEngine local || progress is null)
            return await engine.TranscribeAsync(audio, cancellationToken).ConfigureAwait(false);
        local.Progress = progress;
        local.TellingVoicesApart = seconds =>
        {
            // The words are what the bar counts; this is the first step after them, a few hundredths of the sound.
            progress.Begin(ProgressStep.Speakers, TimeSpan.FromSeconds(1 + 0.02 * seconds));
            Publish(audio.Directory, "transcribing", T("Separating voices…", "Stimmen werden getrennt…"), true);
        };
        if (secondsPerUnit.TryGetValue(plan.Local!, out var known)) local.SecondsPerUnitGuess = known;
        var transcript = await local.TranscribeAsync(audio, cancellationToken).ConfigureAwait(false);
        if (progress.MeasuredSecondsPerUnit is { } measured and > 0) secondsPerUnit[plan.Local!] = measured;
        return transcript;
    }

    /// <summary>The length of every track the engines will hear, in seconds; 0 for a file that cannot be read, which only makes the bar's guess shorter.</summary>
    private static double AudioSeconds(SessionAudio audio) =>
        new[] { audio.Microphone, audio.System, audio.Single }.OfType<string>().Sum(AudioPreprocessor.DurationSeconds);

    public ITranscriptionEngine CreateCloud(string provider, AppSettings current, bool cache)
    {
        if (provider == TranscriptionSettings.OwnServer)
            return new OwnServerTranscriptionEngine(httpClient, current.Transcription.Server.BaseUrl, secrets.Get(provider),
                current.Transcription.Server.Model, MeetingLanguages.Pin(MeetingLanguages.Expected(current.Transcription.Language)), cache);
        var key = secrets.Get(provider) ?? throw new ProcessingFailure(FailureKind.Environmental,
            T($"{EngineResolver.DisplayName(provider)} needs a key", $"{EngineResolver.DisplayName(provider)} braucht einen Schlüssel"));
        var expected = MeetingLanguages.Expected(current.Transcription.Language);
        return provider switch
        {
            "openai" => new OpenAiTranscriptionEngine(httpClient, key, current.Transcription.OpenAi.Model, MeetingLanguages.Pin(expected), cache),
            "elevenlabs" => new ElevenLabsTranscriptionEngine(httpClient, key, cache),
            _ => new AssemblyAiTranscriptionEngine(httpClient, key, expected, current.Transcription.AssemblyAi.SpeechModel, cache),
        };
    }

    public ITranscriptionEngine CreateLocal(string model, AppSettings current) =>
        localEngineFactory?.Invoke(model, current)
        ?? new LocalTranscriptionEngine(speech, voices);

    /// <returns>Whether naming is done, off, or given up on — anything but waiting.</returns>
    private async Task<bool> NameSpeakersAsync(string directory, string title, TranscriptDocument transcript, CancellationToken cancellationToken)
    {
        var current = settings();
        if (!current.SpeakerNames.Enabled)
        {
            await AtomicFiles.WriteTextAsync(Path.Combine(directory, "speakers.off"), "disabled", cancellationToken).ConfigureAwait(false);
            return true;
        }
        if (Has(directory, "speakers.failed") || Has(directory, "speakers.off")) return true;
        if (Has(directory, "speakers.json") && !Has(directory, "speakers.deferred"))
        {
            // Asked once and answered: labels the model could not name stay
            // unnamed rather than send the transcript again at every pass.
            if (ReadLedger(directory).NamesAsked) return true;
            var labels = transcript.Segments.Select(segment => segment.Speaker).OfType<string>().Distinct();
            var known = (await SpeakerFile.ReadAsync(directory, cancellationToken).ConfigureAwait(false)).Names;
            if (labels.All(known.ContainsKey) || MeetingEgress.Route(EgressPurpose.SpeakerNames, current) is null) return true;
        }
        currentProgress?.Begin(ProgressStep.Speakers);
        Publish(directory, "speakers", T("Identifying speakers…", "Sprecher werden ermittelt…"), true);
        try
        {
            var result = await new SpeakerNamingService(languageModels, settings).ResolveAsync(directory, transcript, cancellationToken).ConfigureAwait(false);
            using (await WritingAsync(cancellationToken).ConfigureAwait(false))
            {
                // The model took its time, and somebody may have changed words meanwhile.
                transcript = TranscriptEdits.Keep(transcript, await ReadTranscriptAsync(directory, cancellationToken).ConfigureAwait(false));
                await TranscriptWriter.WriteAsync(directory, title, transcript, result.Names, cancellationToken, AttendeeFile.ReadIfEnabled(directory, settings())).ConfigureAwait(false);
            }
            File.Delete(Path.Combine(directory, "speakers.deferred"));
            if (result.AskedModel) WriteLedger(directory, ReadLedger(directory) with { NamesAsked = true });
            return true;
        }
        catch (ProcessingFailure failure)
        {
            return await LanguageModelFailedAsync(directory, "speakers", failure,
                ledger => ledger.NamesAttempts, (ledger, attempts) => ledger with { NamesAttempts = attempts }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <returns>Whether the summary is done, off, or given up on.</returns>
    private async Task<bool> SummarizeAsync(string directory, CancellationToken cancellationToken)
    {
        var current = settings();
        if (MeetingEgress.Route(EgressPurpose.Summary, current) is null)
        {
            if (!Has(directory, "summary.md"))
                await AtomicFiles.WriteTextAsync(Path.Combine(directory, "summary.off"), "disabled", cancellationToken).ConfigureAwait(false);
            return true;
        }
        if (Has(directory, "summary.failed") || Has(directory, "summary.off")) return true;
        if (Has(directory, "summary.md") && !Has(directory, "summary.stale")) return true;
        currentProgress?.Begin(ProgressStep.Summary);
        Publish(directory, "summary", ReadText(directory, "summary.stale") is RewriteReason or PrivateTalkService.BroughtBackReason
            ? T("Updating summary…", "Zusammenfassung wird aktualisiert…")
            : T("Writing summary…", "Zusammenfassung wird erstellt…"), true);
        try
        {
            var markdown = await AtomicFiles.ReadTextAsync(Path.Combine(directory, "transcript.md"), cancellationToken).ConfigureAwait(false);
            await new SummaryService(languageModels, settings, templates).GenerateAsync(directory, markdown, cancellationToken).ConfigureAwait(false);
            File.Delete(Path.Combine(directory, "summary.deferred"));
            SummaryIsNew(directory);
            return true;
        }
        catch (ProcessingFailure failure)
        {
            return await LanguageModelFailedAsync(directory, "summary", failure,
                ledger => ledger.SummaryAttempts, (ledger, attempts) => ledger with { SummaryAttempts = attempts }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits while nothing could be reached; counts every try that reached a model
    /// and gave up after five, so a stale failure is not retried at every launch.
    /// </summary>
    private async Task<bool> LanguageModelFailedAsync(
        string directory, string prefix, ProcessingFailure failure,
        Func<ProcessingLedger, int> attemptsOf, Func<ProcessingLedger, int, ProcessingLedger> withAttempts,
        CancellationToken cancellationToken)
    {
        var ledger = ReadLedger(directory);
        if (failure.Kind == FailureKind.Environmental)
        {
            await DeferAsync(directory, $"{prefix}.deferred", failure.Message, cancellationToken).ConfigureAwait(false);
            return false;
        }
        var attempts = attemptsOf(ledger) + 1;
        WriteLedger(directory, withAttempts(ledger, attempts) with { LastError = failure.Message });
        if (attempts >= LanguageModelAttemptLimit)
        {
            File.Delete(Path.Combine(directory, $"{prefix}.deferred"));
            await AtomicFiles.WriteTextAsync(Path.Combine(directory, $"{prefix}.failed"), failure.Message, cancellationToken).ConfigureAwait(false);
            Publish(directory, "failed", failure.Message, false);
            return true;
        }
        await DeferAsync(directory, $"{prefix}.deferred", failure.Message, cancellationToken).ConfigureAwait(false);
        ScheduleRetry(directory, TimeSpan.FromMinutes(failure.Kind == FailureKind.Transient ? 5 : 1));
        return false;
    }

    private async Task DeferAsync(string directory, string marker, string message, CancellationToken cancellationToken)
    {
        await AtomicFiles.WriteTextAsync(Path.Combine(directory, marker), message, cancellationToken).ConfigureAwait(false);
        WriteLedger(directory, ReadLedger(directory) with { LastError = message });
        Publish(directory, "deferred", message, false);
    }

    /// <summary>
    /// The transcription is over for good. The audio is kept whatever keep_audio
    /// says — a recording that never got a transcript is all there is of that
    /// meeting — but compressed, so a failed session does not hold gigabytes.
    /// </summary>
    private async Task GiveUpAsync(string directory, string message, CancellationToken cancellationToken)
    {
        await AtomicFiles.WriteTextAsync(Path.Combine(directory, "transcribe.failed"), message, cancellationToken).ConfigureAwait(false);
        File.Delete(Path.Combine(directory, "transcribe.deferred"));
        WriteLedger(directory, ReadLedger(directory) with { LastError = message });
        var audio = await LoadAudioAsync(directory, cancellationToken).ConfigureAwait(false);
        if (audio.HasAudio)
        {
            try { await SettleAudioAsync(audio, keep: true, cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The raw tracks stay; a failed compression costs space, not the meeting.
            }
        }
        Publish(directory, "failed", message, false);
    }

    private void ScheduleRetry(string directory, TimeSpan delay) => _ = Task.Run(async () =>
    {
        try
        {
            await Task.Delay(delay, lifetime.Token).ConfigureAwait(false);
            Enqueue(directory);
        }
        catch (OperationCanceledException) { }
    });

    public static async Task<SessionAudio> LoadAudioAsync(string directory, CancellationToken cancellationToken)
    {
        using var meta = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "meta.json"), cancellationToken).ConfigureAwait(false));
        var root = meta.RootElement;
        var title = root.TryGetProperty("title", out var titleValue) && titleValue.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(titleValue.GetString())
            ? titleValue.GetString()!
            : Path.GetFileName(directory);
        var mic = Path.Combine(directory, "mic.wav");
        var system = Path.Combine(directory, "system.wav");
        var single = Directory.EnumerateFiles(directory).FirstOrDefault(path =>
            Path.GetFileNameWithoutExtension(path).Equals("source", StringComparison.OrdinalIgnoreCase) && IsMedia(path));
        var archive = Path.Combine(directory, "audio.m4a");
        if (!AudioPreprocessor.HasSamples(mic) && !AudioPreprocessor.HasSamples(system) && single is null && File.Exists(archive))
        {
            // Kept audio is one stereo file, mic left and the call right, already
            // aligned: split back into its two sides, it transcribes like a fresh
            // recording. The halves are hidden and go when the audio is settled.
            mic = Path.Combine(directory, ".archive-mic.wav");
            system = Path.Combine(directory, ".archive-system.wav");
            if (!File.Exists(mic) || !File.Exists(system)) AudioPreprocessor.SplitStereo(archive, mic, system);
            return new SessionAudio(directory, title, AudioPreprocessor.HasSamples(mic) ? mic : null,
                AudioPreprocessor.HasSamples(system) ? system : null, null, 0, 0);
        }
        var micOffset = 0;
        var systemOffset = 0;
        if (root.TryGetProperty("start_offset_ms", out var offsets))
        {
            if (offsets.TryGetProperty("mic", out var value)) value.TryGetInt32(out micOffset);
            if (offsets.TryGetProperty("system", out value)) value.TryGetInt32(out systemOffset);
        }
        return new SessionAudio(directory, title,
            AudioPreprocessor.HasSamples(mic) ? mic : null,
            AudioPreprocessor.HasSamples(system) ? system : null,
            single, micOffset, systemOffset);
    }

    private static bool IsMedia(string path) => new[] { ".wav", ".m4a", ".mp3", ".flac", ".ogg", ".mp4", ".aac", ".mov", ".mkv", ".webm", ".wma" }
        .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// After a transcript: one stereo M4A — mic left, the call right — when the
    /// audio is kept, and the raw tracks gone either way.
    /// </summary>
    /// <param name="silences">
    /// What must not be heard in anything that stays. Silenced before it is
    /// compressed, so no such file ever holds it; should that fail, the raw tracks stay.
    /// </param>
    private static async Task SettleAudioAsync(SessionAudio audio, bool keep, CancellationToken cancellationToken, PrivateTalkSilences? silences = null)
    {
        var archive = Path.Combine(audio.Directory, "audio.m4a");
        var startMs = Math.Min(audio.Microphone is null ? int.MaxValue : audio.MicrophoneOffsetMs, audio.System is null ? int.MaxValue : audio.SystemOffsetMs);
        if (startMs == int.MaxValue) startMs = 0;
        var makes = keep && !File.Exists(archive) && (audio.Microphone is not null || audio.System is not null);
        if (makes)
        {
            var temp = Path.Combine(audio.Directory, ".archive.wav");
            var partial = Path.Combine(audio.Directory, ".audio.m4a");
            try
            {
                await Task.Run(() =>
                {
                    AudioPreprocessor.CreateAlignedStereo16k(audio.Microphone, audio.System, audio.MicrophoneOffsetMs, audio.SystemOffsetMs, temp);
                    if (silences is not null) AudioPreprocessor.Silence(temp, silences, startMs);
                    AudioPreprocessor.EncodeAac(temp, partial);
                }, cancellationToken).ConfigureAwait(false);
                AtomicFiles.Replace(partial, archive);
            }
            finally
            {
                File.Delete(temp);
                File.Delete(partial);
            }
        }
        else if (silences is not null)
        {
            if (!keep && audio.Single is not null) File.Delete(audio.Single);
            await Task.Run(() => PrivateTalkService.SilenceKept(audio.Directory, silences, startMs), cancellationToken).ConfigureAwait(false);
        }
        foreach (var name in new[] { "mic.wav", "system.wav", ".archive-mic.wav", ".archive-system.wav", CallTranscriber.NotesFile, CallVoices.NotesFile }) File.Delete(Path.Combine(audio.Directory, name));
        foreach (var path in CallTrackSettler.EndpointFiles(audio.Directory).ToList()) File.Delete(path);
        if (!keep && audio.Single is not null) File.Delete(audio.Single);
    }

    /// <summary>
    /// Files the transcript where the person said: a copy in a folder, a page in
    /// OneNote, and the summary in its own folder or beside the transcript. Once
    /// a meeting, with the hook, which runs only after the summary is settled, so
    /// the summary is there to file. A meeting transcribed again later is not
    /// filed twice. What fails is written to the session's log and said; the
    /// files in the session folder are there either way.
    /// </summary>
    private async Task ExportAsync(string directory, CancellationToken cancellationToken)
    {
        var export = settings().Export;
        var transcriptFolder = export.TranscriptTarget;
        var toOneNote = export.OneNote && !string.IsNullOrWhiteSpace(export.OneNoteSection);
        var summaryFolder = export.SummaryTarget;
        var transcriptPath = Path.Combine(directory, "transcript.md");
        // A summary still marked stale belongs to an earlier transcript and is no summary of this one.
        var summaryPath = Path.Combine(directory, "summary.md");
        var toSummaryFolder = summaryFolder is not null && File.Exists(summaryPath) && !Has(directory, "summary.stale");
        if ((transcriptFolder is null && !toOneNote && !toSummaryFolder) || !File.Exists(transcriptPath)) return;

        var markdown = await AtomicFiles.ReadTextAsync(transcriptPath, cancellationToken).ConfigureAwait(false);
        var (started, title) = await ReadStartAndTitleAsync(directory, cancellationToken).ConfigureAwait(false);
        if (toSummaryFolder)
        {
            try
            {
                var summary = await AtomicFiles.ReadTextAsync(summaryPath, cancellationToken).ConfigureAwait(false);
                Directory.CreateDirectory(summaryFolder!);
                var path = MeetingExport.UniquePath(summaryFolder!, MeetingExport.SummaryFileName(started, title));
                await File.WriteAllTextAsync(path, summary, new System.Text.UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                await ReportExportProblemAsync(directory, T("Summary export failed", "Export der Zusammenfassung fehlgeschlagen"),
                    $"{summaryFolder}: {exception.Message}").ConfigureAwait(false);
            }
        }
        if (transcriptFolder is not null)
        {
            try
            {
                Directory.CreateDirectory(transcriptFolder);
                var path = MeetingExport.UniquePath(transcriptFolder, MeetingExport.FileName(started, title));
                await File.WriteAllTextAsync(path, markdown, new System.Text.UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                await ReportExportProblemAsync(directory, T("Transcript export failed", "Export des Transkripts fehlgeschlagen"),
                    $"{transcriptFolder}: {exception.Message}").ConfigureAwait(false);
            }
        }
        if (toOneNote)
        {
            try
            {
                var when = started.LocalDateTime.ToString("dddd, d. MMMM yyyy, HH:mm", Culture);
                await CreateOneNotePage(export.OneNoteSection!, title ?? MeetingExport.UntitledMeeting, when, markdown).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await ReportExportProblemAsync(directory, T("OneNote export failed", "OneNote-Export fehlgeschlagen"),
                    exception.Message).ConfigureAwait(false);
            }
        }
    }

    /// <summary>For the tests, which have no OneNote.</summary>
    internal Func<string, string, string, string, Task> CreateOneNotePage { get; set; } = OneNoteNotebook.CreatePageAsync;

    /// <summary>A filing that failed: a line in the session's log, and a notification.</summary>
    public event EventHandler<(string Title, string Message)>? ExportFailed;

    private async Task ReportExportProblemAsync(string directory, string title, string message)
    {
        try
        {
            await File.AppendAllTextAsync(Path.Combine(directory, "transcribe.log"),
                $"{DateTimeOffset.UtcNow:O} export: {title}: {message}{Environment.NewLine}").ConfigureAwait(false);
        }
        catch (Exception logging) when (logging is IOException or UnauthorizedAccessException) { }
        ExportFailed?.Invoke(this, (title, message));
    }

    /// <summary>When the meeting began, and its name — null for a meeting nobody named.</summary>
    private static async Task<(DateTimeOffset Started, string? Title)> ReadStartAndTitleAsync(string directory, CancellationToken cancellationToken)
    {
        using var meta = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "meta.json"), cancellationToken).ConfigureAwait(false));
        var root = meta.RootElement;
        var started = root.TryGetProperty("started", out var value) && value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var at)
            ? at : Directory.GetCreationTime(directory);
        var title = root.TryGetProperty("title", out var name) && name.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(name.GetString())
            ? name.GetString() : null;
        return (started, title);
    }

    private async Task RunHookOnceAsync(string directory, CancellationToken cancellationToken)
    {
        var ledger = ReadLedger(directory);
        if (ledger.HookRan || !configReadable()) return;
        WriteLedger(directory, ledger with { HookRan = true });
        await ExportAsync(directory, cancellationToken).ConfigureAwait(false);
        if (settings().OnStop is not { } hook || string.IsNullOrWhiteSpace(hook.Executable)) return;
        try
        {
            // The hook is the person's own command, and a viewer it opens is meant
            // to be seen, so its window style is left alone. A console it does
            // not need, such as the one a .bat file would get, stays hidden.
            var info = new ProcessStartInfo(hook.Executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory };
            foreach (var argument in hook.Arguments) info.ArgumentList.Add(argument.Replace("{session}", directory, StringComparison.Ordinal));
            // A hook may open a viewer such as Notepad. Launch it once, then
            // let the queue continue while the viewer remains open.
            using var process = Process.Start(info);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            await File.AppendAllTextAsync(Path.Combine(directory, "transcribe.log"),
                $"{DateTimeOffset.UtcNow:O} on_stop: {exception.Message}{Environment.NewLine}", cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool Has(string directory, string name) => File.Exists(Path.Combine(directory, name));

    private static string? ReadText(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        return File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } text ? text : null;
    }

    private static ProcessingLedger ReadLedger(string directory)
    {
        var path = Path.Combine(directory, "processing.json");
        if (!File.Exists(path)) return new ProcessingLedger();
        try
        {
            return JsonSerializer.Deserialize<ProcessingLedger>(File.ReadAllText(path), LedgerOptions) ?? new ProcessingLedger();
        }
        catch (JsonException) { return new ProcessingLedger(); }
    }

    private static void WriteLedger(string directory, ProcessingLedger ledger) =>
        AtomicFiles.Write(Path.Combine(directory, "processing.json"), JsonSerializer.Serialize(ledger, LedgerOptions));

    public static ProcessingLedger Ledger(string directory) => ReadLedger(directory);

    private static readonly JsonSerializerOptions LedgerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static async Task<TranscriptDocument> ReadTranscriptAsync(string directory, CancellationToken cancellationToken) =>
        JsonSerializer.Deserialize<TranscriptDocument>(await AtomicFiles.ReadTextAsync(Path.Combine(directory, "transcript.json"), cancellationToken).ConfigureAwait(false))
        ?? throw new InvalidDataException("transcript.json is empty");

    public static async Task<string> ReadTitleAsync(string directory, CancellationToken cancellationToken)
    {
        using var meta = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "meta.json"), cancellationToken).ConfigureAwait(false));
        return meta.RootElement.TryGetProperty("title", out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!
            : Path.GetFileName(directory);
    }

    private void Publish(string directory, string stage, string message, bool busy)
    {
        // Only the session being worked on has a bar to fill; one waiting its turn has none yet.
        ProcessingProgress? progress;
        lock (queueLock) progress = busy && string.Equals(current, directory, StringComparison.OrdinalIgnoreCase) ? currentProgress : null;
        var status = new ProcessingStatus(directory, stage, message, busy, progress);
        statuses[directory] = status;
        StatusChanged?.Invoke(this, status);
        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        queue.Writer.TryComplete();
        if (worker is not null)
            try { await worker.ConfigureAwait(false); } catch (OperationCanceledException) { }
        lifetime.Dispose();
    }
}
