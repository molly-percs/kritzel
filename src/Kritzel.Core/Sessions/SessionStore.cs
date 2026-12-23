using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Kritzel.Core.Sessions;

public enum SessionTrigger
{
    Manual,
    MicrophoneActivity,
}

public sealed record SessionHandle(
    string Directory,
    string MicrophoneTrack,
    string SystemTrack,
    DateTimeOffset StartedAt,
    string? Title,
    SessionTrigger Trigger,
    string? ProcessFamily);

public sealed partial class SessionStore(string rootDirectory, int processId)
{
    /// <summary>
    /// Where the next recording starts. A recording in progress finishes in the
    /// folder it started in; the change applies from the next one.
    /// </summary>
    public string RootDirectory
    {
        get => rootDirectory;
        set => rootDirectory = value;
    }

    private const string MarkerName = ".recording.json";
    private const string MetaName = "meta.json";

    public SessionHandle Start(
        DateTimeOffset startedAt,
        string? title,
        SessionTrigger trigger,
        string? processFamily)
    {
        Directory.CreateDirectory(rootDirectory);
        var prefix = startedAt.ToString("yyyy.MM.dd-HHmm", CultureInfo.InvariantCulture);
        var suffix = SanitizeTitle(title);
        var baseName = suffix.Length == 0 ? prefix : $"{prefix} {suffix}";
        var directory = UniqueDirectory(baseName);
        Directory.CreateDirectory(directory);

        var handle = new SessionHandle(
            directory,
            Path.Combine(directory, "mic.wav"),
            Path.Combine(directory, "system.wav"),
            startedAt,
            title,
            trigger,
            processFamily);

        WriteJsonAtomically(Path.Combine(directory, MarkerName), Marker(handle));
        return handle;
    }

    public void Complete(
        SessionHandle session,
        DateTimeOffset endedAt,
        string stopReason,
        int micOffsetMs,
        int systemOffsetMs,
        int pausedSeconds = 0)
    {
        WriteJsonAtomically(
            Path.Combine(session.Directory, MetaName),
            Meta(session, endedAt, stopReason, micOffsetMs, systemOffsetMs, pausedSeconds));
        File.Delete(Path.Combine(session.Directory, MarkerName));
    }

    /// <summary>
    /// Removes a session that should never have been one: a start that captured
    /// nothing, or an automatic recording too short to have been a meeting.
    /// </summary>
    public static void Discard(SessionHandle session)
    {
        try
        {
            if (Directory.Exists(session.Directory)) Directory.Delete(session.Directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A file still held by a closing device; the empty folder is harmless
            // and the marker in it keeps it out of the queue.
        }
    }

    public IReadOnlyList<string> RecoverInterrupted(
        DateTimeOffset now,
        Func<int, bool> processIsAlive)
    {
        if (!Directory.Exists(rootDirectory))
        {
            return [];
        }

        var recovered = new List<string>();
        foreach (var directory in Directory.EnumerateDirectories(rootDirectory))
        {
            var markerPath = Path.Combine(directory, MarkerName);
            if (!File.Exists(markerPath))
            {
                continue;
            }

            if (File.Exists(Path.Combine(directory, MetaName)))
            {
                File.Delete(markerPath);
                continue;
            }

            RecordingMarker? marker;
            try
            {
                marker = JsonSerializer.Deserialize<RecordingMarker>(
                    File.ReadAllText(markerPath), JsonOptions);
            }
            catch (JsonException)
            {
                continue;
            }

            if (marker is null || processIsAlive(marker.Pid))
            {
                continue;
            }

            var session = new SessionHandle(
                directory,
                Path.Combine(directory, marker.Files.Mic),
                Path.Combine(directory, marker.Files.System),
                marker.Started,
                marker.Title,
                ParseTrigger(marker.Trigger),
                marker.ProcessFamily);
            Complete(session, now, "interrupted", 0, 0);
            recovered.Add(directory);
        }

        return recovered;
    }

    /// <summary>
    /// Gives a finished session its meeting's name: in meta.json, which the
    /// transcript's heading is read from, and in the folder's name after the
    /// timestamp it began with.
    /// </summary>
    /// <returns>
    /// Where the session is now. The same folder when it could not be renamed —
    /// a file in it still open, a name already as it should be — which loses
    /// nothing: the title is in meta.json either way.
    /// </returns>
    public static string Retitle(string directory, string title)
    {
        directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        var metaPath = Path.Combine(directory, MetaName);
        if (JsonNode.Parse(File.ReadAllText(metaPath)) is not JsonObject meta) return directory;
        meta["title"] = title;
        WriteTextAtomically(metaPath, meta.ToJsonString(JsonOptions));

        var suffix = SanitizeTitle(title);
        var prefix = TimestampPrefix().Match(Path.GetFileName(directory));
        if (suffix.Length == 0 || !prefix.Success || Path.GetDirectoryName(directory) is not { } root) return directory;
        var baseName = $"{prefix.Value} {suffix}";
        var target = Path.Combine(root, baseName);
        if (string.Equals(target, directory, StringComparison.OrdinalIgnoreCase)) return directory;
        for (var number = 2; Directory.Exists(target); number++) target = Path.Combine(root, $"{baseName}-{number}");
        try
        {
            Directory.Move(directory, target);
            return target;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return directory;
        }
    }

    /// <summary>
    /// Gives a meeting a new name by hand, after its transcript and summary were
    /// written under the old one: their first heading takes the new name too,
    /// in every transcript version kept, and then meta.json and the folder
    /// follow as <see cref="Retitle"/> has them follow when a meeting is kept.
    /// </summary>
    /// <remarks>
    /// Only the heading line is replaced, not the documents rendered again, so
    /// the transcript's text, the speaker names and the summary stay exactly as
    /// they were. A file whose first line is neither a heading nor the summary's
    /// bold "**Title | date**" line is left alone: it was
    /// edited by someone, and a line of theirs is not ours to overwrite.
    /// </remarks>
    /// <returns>Where the session is now, as <see cref="Retitle"/> says.</returns>
    public static string Rename(string directory, string title)
    {
        // A title is one line: a line break would end the heading early and
        // start the transcript with the rest of the name.
        title = string.Join(' ', title.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (title.Length == 0) throw new ArgumentException("A meeting needs a name.", nameof(title));
        var versions = Path.Combine(directory, "transcripts");
        var folders = new List<string> { directory };
        if (Directory.Exists(versions))
            folders.AddRange(Directory.EnumerateDirectories(versions).Where(path => !Path.GetFileName(path).StartsWith('.')));
        foreach (var folder in folders)
            foreach (var name in new[] { "transcript.md", "summary.md" })
                ReplaceHeading(Path.Combine(folder, name), title);
        return Retitle(directory, title);
    }

    // Only the exact form the summary prompt asks for, name and date, counts as
    // the summary's title line: any other bold first line was written by a
    // person and is left alone.
    private static readonly Regex BoldTitle = new(@"\A\*\*(?<name>[^*\r\n]+?)(?<date> \| \d{1,2}\.\d{1,2}\.\d{4})\*\*\z", RegexOptions.CultureInvariant);

    private static void ReplaceHeading(string path, string title)
    {
        if (!File.Exists(path)) return;
        var text = File.ReadAllText(path);
        var start = 0;
        while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        var end = text.IndexOf('\n', start);
        if (end < 0) end = text.Length;
        if (end > start && text[end - 1] == '\r') end--;
        string updated;
        if (text.AsSpan(start).StartsWith("# ", StringComparison.Ordinal))
        {
            updated = string.Concat(text.AsSpan(0, start), "# ", title, text.AsSpan(end));
        }
        else
        {
            // The summary opens with a bold line, "**Title | 12.11.2026**", in
            // place of a heading. Its date stays and only the name before it changes.
            var match = BoldTitle.Match(text, start, end - start);
            if (!match.Success) return;
            updated = text[..start] + "**" + title + match.Groups["date"].Value + "**" + text[end..];
        }
        if (updated != text) WriteTextAtomically(path, updated);
    }

    private string UniqueDirectory(string baseName)
    {
        var candidate = Path.Combine(rootDirectory, baseName);
        for (var suffix = 2; Directory.Exists(candidate); suffix++)
        {
            candidate = Path.Combine(rootDirectory, $"{baseName}-{suffix}");
        }
        return candidate;
    }

    private object Marker(SessionHandle session) => new Dictionary<string, object?>
    {
        ["pid"] = processId,
        ["started"] = session.StartedAt,
        ["title"] = session.Title,
        ["trigger"] = TriggerName(session.Trigger),
        ["process_family"] = session.ProcessFamily,
        ["files"] = new Dictionary<string, string>
        {
            ["mic"] = Path.GetFileName(session.MicrophoneTrack),
            ["system"] = Path.GetFileName(session.SystemTrack),
        },
    };

    private static object Meta(
        SessionHandle session,
        DateTimeOffset endedAt,
        string stopReason,
        int micOffsetMs,
        int systemOffsetMs,
        int pausedSeconds) => new Dictionary<string, object?>
    {
        ["started"] = session.StartedAt,
        ["ended"] = endedAt,
        ["duration_seconds"] = Math.Max(0, (int)(endedAt - session.StartedAt).TotalSeconds),
        ["title"] = session.Title,
        ["trigger"] = TriggerName(session.Trigger),
        ["stop_reason"] = stopReason,
        ["paused_seconds"] = pausedSeconds,
        ["platform"] = "windows",
        ["process_family"] = session.ProcessFamily,
        ["system_audio"] = session.ProcessFamily is null ? "all" : $"app: {session.ProcessFamily}",
        ["files"] = new Dictionary<string, string>
        {
            ["mic"] = Path.GetFileName(session.MicrophoneTrack),
            ["system"] = Path.GetFileName(session.SystemTrack),
        },
        ["start_offset_ms"] = new Dictionary<string, int>
        {
            ["mic"] = micOffsetMs,
            ["system"] = systemOffsetMs,
        },
    };

    private static void WriteJsonAtomically(string path, object value) =>
        WriteTextAtomically(path, JsonSerializer.Serialize(value, JsonOptions));

    private static void WriteTextAtomically(string path, string text)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, text);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static string SanitizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var sanitized = InvalidFileNameCharacters().Replace(title, " ");
        sanitized = Whitespace().Replace(sanitized, " ").Trim().TrimEnd('.', ' ');
        return sanitized.Length <= 80 ? sanitized : sanitized[..80].TrimEnd();
    }

    private static string TriggerName(SessionTrigger trigger) => trigger switch
    {
        SessionTrigger.Manual => "manual",
        SessionTrigger.MicrophoneActivity => "mic-activity",
        _ => throw new ArgumentOutOfRangeException(nameof(trigger), trigger, null),
    };

    private static SessionTrigger ParseTrigger(string trigger) => trigger switch
    {
        "mic-activity" => SessionTrigger.MicrophoneActivity,
        _ => SessionTrigger.Manual,
    };

    private static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    [GeneratedRegex("[<>:\"/\\\\|?*\\x00-\\x1F]", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidFileNameCharacters();

    [GeneratedRegex("\\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    [GeneratedRegex("^\\d{4}\\.\\d{2}\\.\\d{2}-\\d{4}", RegexOptions.CultureInvariant)]
    private static partial Regex TimestampPrefix();

    private sealed record RecordingMarker(
        int Pid,
        DateTimeOffset Started,
        string? Title,
        string Trigger,
        string? ProcessFamily,
        TrackFiles Files);

    private sealed record TrackFiles(string Mic, string System);
}
