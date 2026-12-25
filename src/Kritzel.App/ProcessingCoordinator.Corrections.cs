using System.IO;
using Kritzel.Core;
using Kritzel.Core.Calendar;
using Kritzel.Core.Processing;

namespace Kritzel.App;

/// <summary>Words put right: from the dictionary when a transcript is made, and by hand afterwards. No meeting changes another one.</summary>
public sealed partial class ProcessingCoordinator
{
    private static readonly IReadOnlyDictionary<string, string> Nothing = new Dictionary<string, string>();

    /// <summary>A transcript just made, with what the dictionary has for it.</summary>
    private TranscriptDocument LookUp(string directory, TranscriptDocument transcript, IReadOnlyDictionary<string, string> names)
    {
        var current = settings();
        return transcript with
        {
            Rules = WordBook.Rules(transcript.Segments, current.Transcription.Corrections, current.Transcription.Words,
                [.. names.Values, .. AttendeeFile.ReadIfEnabled(directory, current).Select(attendee => attendee.Name)], Spelling.IsWord),
        };
    }

    /// <summary>
    /// Changes the rules of one meeting's transcripts, all versions of it, and
    /// writes them again where that changes a word. Summaries and copies filed
    /// elsewhere stay as they are.
    /// </summary>
    /// <param name="directory">The transcript somebody works on, which gets the rule even where it changes nothing yet.</param>
    /// <param name="done">Whether that one has it already.</param>
    internal async Task TeachAsync(string directory, Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> change, bool done = false,
        CancellationToken cancellationToken = default)
    {
        var session = SessionOf(directory);
        var changed = false;
        foreach (var version in (string[])[session, .. Versions(session)])
        {
            var own = string.Equals(version, directory, StringComparison.OrdinalIgnoreCase);
            if (own && done || !Has(version, "transcript.json") || !Has(version, "transcript.md")) continue;
            using var _ = await WritingAsync(cancellationToken).ConfigureAwait(false);
            var transcript = await ReadTranscriptAsync(version, cancellationToken).ConfigureAwait(false);
            var taught = transcript with { Rules = change(transcript.Rules ?? Nothing) };
            var (before, after) = (transcript.Corrections(), taught.Corrections());
            var same = transcript.Segments.All(segment => segment.Words(before) == segment.Words(after));
            if (same && !own) continue;
            var render = await RendererAsync(version, cancellationToken).ConfigureAwait(false);
            await TranscriptWriter.WriteWordsAsync(version, taught, cancellationToken).ConfigureAwait(false);
            if (same) continue;
            var path = Path.Combine(version, "transcript.md");
            var markdown = await AtomicFiles.ReadTextAsync(path, cancellationToken).ConfigureAwait(false);
            if (TranscriptWriter.Recorrect(markdown, render(transcript), render(taught), after) is not { } text) continue;
            await AtomicFiles.WriteTextAsync(path, text, cancellationToken).ConfigureAwait(false);
            changed = true;
        }
        if (changed) SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>What writes this transcript's transcript.md.</summary>
    private async Task<Func<TranscriptDocument, string>> RendererAsync(string directory, CancellationToken cancellationToken)
    {
        var session = SessionOf(directory);
        var title = await ReadTitleAsync(session, cancellationToken).ConfigureAwait(false);
        var names = (await SpeakerFile.ReadAsync(directory, cancellationToken).ConfigureAwait(false)).Names;
        var attendees = AttendeeFile.ReadIfEnabled(session, settings());
        var marks = MeetingMarks.Read(directory);
        return document => TranscriptWriter.RenderMarkdown(title, document, names, attendees, marks);
    }

    /// <summary>What was recognised in a line of transcript.md; null in one whose lines are no longer those of transcript.json.</summary>
    internal async Task<TranscriptSegment?> SpokenAsync(string directory, SpokenLine line, CancellationToken cancellationToken = default)
    {
        if (!Has(directory, "transcript.json")) return null;
        var transcript = await ReadTranscriptAsync(directory, cancellationToken).ConfigureAwait(false);
        return Place(transcript, line) is var index and >= 0 ? transcript.Segments[index] : null;
    }

    /// <summary>Writes other words into one line somebody said, in transcript.json beside what was recognised and in transcript.md.</summary>
    /// <param name="change">What becomes of the transcript's rules with it, for the rest of the transcript as well.</param>
    /// <param name="typedUnder">The words were typed when the changed rules were in force, not the ones before.</param>
    /// <returns>The line as it reads now; null when it was not there any more.</returns>
    internal async Task<SpokenLine?> EditAsync(string directory, SpokenLine line, string words,
        Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>>? change = null, bool typedUnder = false, CancellationToken cancellationToken = default)
    {
        using (await WritingAsync(cancellationToken).ConfigureAwait(false))
        {
            var path = Path.Combine(directory, "transcript.md");
            var markdown = await AtomicFiles.ReadTextAsync(path, cancellationToken).ConfigureAwait(false);
            var transcript = Has(directory, "transcript.json") ? await ReadTranscriptAsync(directory, cancellationToken).ConfigureAwait(false) : null;
            var edited = change is null ? transcript : transcript is null ? null : transcript with { Rules = change(transcript.Rules ?? Nothing) };
            var after = edited?.Corrections() ?? Corrections.None;
            string? text;
            if (transcript is not null && Place(transcript, line) is var index and >= 0)
            {
                var segments = transcript.Segments.ToArray();
                segments[index] = TranscriptEdits.Edit(segments[index], words, typedUnder ? after : transcript.Corrections(), after);
                edited = edited! with { Segments = segments };
                words = segments[index].Words(after);
                var render = await RendererAsync(directory, cancellationToken).ConfigureAwait(false);
                text = TranscriptWriter.Reword(markdown, line, words, render(transcript), render(edited), after);
            }
            else text = TranscriptWriter.Reword(markdown, line, words, null, "", after);
            if (text is null) return null;
            if (edited is not null && edited != transcript) await TranscriptWriter.WriteWordsAsync(directory, edited, cancellationToken).ConfigureAwait(false);
            if (text != markdown) await AtomicFiles.WriteTextAsync(path, text, cancellationToken).ConfigureAwait(false);
        }
        SessionsChanged?.Invoke(this, EventArgs.Empty);
        return line with { Words = words };
    }

    /// <summary>The line's place in transcript.json, or -1 where transcript.md says something else, because somebody worked on the file.</summary>
    private static int Place(TranscriptDocument transcript, SpokenLine line) =>
        line.Number < transcript.Segments.Count && transcript.Segments[line.Number] is var segment && TranscriptWriter.Time(segment) == line.Time
            && segment.Words(transcript.Corrections()) == line.Words ? line.Number : -1;

    /// <summary>The meeting a transcript belongs to: the folder itself, or the one an earlier version lies in.</summary>
    private static string SessionOf(string directory) =>
        Directory.GetParent(directory) is { Name: "transcripts", Parent: { } session } ? session.FullName : directory;

    private static IEnumerable<string> Versions(string session)
    {
        var root = Path.Combine(session, "transcripts");
        return Directory.Exists(root) ? Directory.EnumerateDirectories(root).Where(path => !Path.GetFileName(path).StartsWith('.')) : [];
    }
}
