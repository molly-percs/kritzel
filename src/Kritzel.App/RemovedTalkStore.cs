using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Kritzel.Core;
using Kritzel.Core.Processing;
using Microsoft.Win32;

namespace Kritzel.App;

/// <summary>One private passage as it was cut, for putting it back.</summary>
/// <param name="Transcript">When the transcript it was cut from was made. In a newer one the letters may mean other people.</param>
public sealed record RemovedPassage(int Id, DateTimeOffset Transcript, IReadOnlyList<TranscriptSegment> Segments);

/// <summary>
/// The private talk cut from transcripts, readable by this Windows user alone and
/// only until the next midnight.
/// </summary>
/// <remarks>
/// <para>
/// One file for each cut, <c>&lt;id&gt;.&lt;made&gt;.&lt;expires&gt;.bin</c> with both times in
/// UTC. They stand in the name so that nothing has to be opened, or be readable,
/// to be deleted in time. The folder is in kritzel's data and not beside the
/// recordings, because those may lie in one a cloud service keeps copies of.
/// </para>
/// <para>
/// Deleted means gone from the folder, not overwritten on the disk; what somebody
/// could recover there is still encrypted for this Windows user.
/// </para>
/// </remarks>
public sealed class RemovedTalkStore(string directory, TimeProvider time) : IDisposable
{
    private const string TimeFormat = "yyyyMMdd'T'HHmmss'Z'";

    /// <summary>
    /// Clocks are corrected by seconds all the time. Only one that goes back by more
    /// than this to before a file was made was set back, and then its midnight means nothing.
    /// </summary>
    private static readonly TimeSpan Correction = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Longest = TimeSpan.FromHours(1);

    private readonly Lock access = new();
    private ITimer? timer;

    private sealed record Entry(string Path, string Id, DateTimeOffset Made, DateTimeOffset Expires);

    /// <summary>Keeps what was cut until the next local midnight.</summary>
    public (string Id, DateTimeOffset Expires) Save(IReadOnlyList<RemovedPassage> passages)
    {
        var made = Second(time.GetUtcNow());
        var entry = Named(Guid.NewGuid().ToString("N"), made, NextMidnight(made, time.LocalTimeZone));
        lock (access)
        {
            Directory.CreateDirectory(directory);
            Write(entry, passages);
        }
        Schedule(purge: false);
        return (entry.Id, entry.Expires);
    }

    /// <summary>What can still be put back: nothing once the time is over, even while the file cannot be deleted.</summary>
    public IReadOnlyList<RemovedPassage> Read(string? id)
    {
        lock (access)
        {
            try { return Find(id) is { } entry && !Over(entry) ? Load(entry) : []; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { return []; }
        }
    }

    /// <summary>Takes passages out of a file, because they are back in their transcript or were never cut. The rest expires when it would have.</summary>
    public void Drop(string id, IReadOnlyCollection<int> passages)
    {
        lock (access)
        {
            if (Find(id) is not { } entry) return;
            // Not by Read, whose empty answer for a file it cannot open just now would delete the rest here.
            var left = Load(entry).Where(passage => !passages.Contains(passage.Id)).ToArray();
            if (left.Length == 0) File.Delete(entry.Path);
            else Write(entry, left);
        }
    }

    /// <summary>With its meeting, or when another file took over what it held.</summary>
    public void Delete(string? id)
    {
        lock (access)
            if (Find(id) is { } entry) File.Delete(entry.Path);
    }

    /// <summary>Deletes everything whose time is over, and what a crash left half written.</summary>
    /// <returns>Whether all of it is gone. A file somebody holds open is not, and has to be tried again.</returns>
    public bool Purge()
    {
        lock (access)
        {
            var gone = true;
            foreach (var path in Files())
            {
                if (Parse(path) is { } entry && !Over(entry)) continue;
                try { File.Delete(path); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { gone = false; }
            }
            return gone;
        }
    }

    // MARK: midnight

    /// <summary>
    /// Purges now, at every expiry and at least once an hour from then on, and
    /// whenever the computer wakes up or its clock is changed. A timer alone would
    /// do neither: it stands still while the computer sleeps.
    /// </summary>
    public void Start()
    {
        SystemEvents.PowerModeChanged += OnPower;
        SystemEvents.TimeChanged += OnClock;
        timer = time.CreateTimer(_ => Schedule(purge: true), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Schedule(purge: true);
    }

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPower;
        SystemEvents.TimeChanged -= OnClock;
        timer?.Dispose();
    }

    private void OnPower(object sender, PowerModeChangedEventArgs change)
    {
        if (change.Mode == PowerModes.Resume) Schedule(purge: true);
    }

    private void OnClock(object? sender, EventArgs change)
    {
        // The time zone may have changed with it, and .NET remembers the old one.
        TimeZoneInfo.ClearCachedData();
        Schedule(purge: true);
    }

    private void Schedule(bool purge)
    {
        if (timer is null) return;
        TimeSpan wait;
        try
        {
            var gone = !purge || Purge();
            lock (access)
                wait = gone ? Files().Select(Parse).OfType<Entry>().Select(entry => entry.Expires - time.GetUtcNow()).Append(Longest).Min() : Retry;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { wait = Retry; }
        // A little after the moment, so that it is over when the timer looks.
        try { timer.Change(wait < TimeSpan.Zero ? TimeSpan.FromSeconds(1) : wait + TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// The first moment of the next day where this computer is. Where clocks
    /// change at midnight the day may begin at one, or begin twice, and then the first time counts.
    /// </summary>
    internal static DateTimeOffset NextMidnight(DateTimeOffset now, TimeZoneInfo zone)
    {
        var midnight = TimeZoneInfo.ConvertTime(now, zone).Date.AddDays(1);
        while (zone.IsInvalidTime(midnight)) midnight = midnight.AddMinutes(15);
        var offset = zone.IsAmbiguousTime(midnight) ? zone.GetAmbiguousTimeOffsets(midnight).Max() : zone.GetUtcOffset(midnight);
        return new DateTimeOffset(midnight, offset).ToUniversalTime();
    }

    // MARK: files

    private bool Over(Entry entry) => time.GetUtcNow() is var now && (now >= entry.Expires || now < entry.Made - Correction);

    private IReadOnlyList<string> Files() => Directory.Exists(directory) ? Directory.GetFiles(directory, "*.bin*") : [];

    private Entry? Find(string? id) => string.IsNullOrEmpty(id) ? null : Files().Select(Parse).OfType<Entry>().FirstOrDefault(entry => entry.Id == id);

    private Entry Named(string id, DateTimeOffset made, DateTimeOffset expires) =>
        new(Path.Combine(directory, $"{id}.{Text(made)}.{Text(expires)}.bin"), id, made, expires);

    /// <summary>Null for a name that is not one of these, such as that of a file still being written when kritzel stopped.</summary>
    private static Entry? Parse(string path)
    {
        var parts = Path.GetFileName(path).Split('.');
        return parts.Length == 4 && parts[3] == "bin" && Time(parts[1]) is { } made && Time(parts[2]) is { } expires ? new Entry(path, parts[0], made, expires) : null;
    }

    private static string Text(DateTimeOffset at) => at.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture);

    private static DateTimeOffset? Time(string text) =>
        DateTimeOffset.TryParseExact(text, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at : null;

    private static DateTimeOffset Second(DateTimeOffset at) => new(at.UtcTicks - at.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

    private static IReadOnlyList<RemovedPassage> Load(Entry entry) =>
        JsonSerializer.Deserialize<RemovedPassage[]>(ProtectedData.Unprotect(File.ReadAllBytes(entry.Path), null, DataProtectionScope.CurrentUser)) ?? [];

    private static void Write(Entry entry, IReadOnlyList<RemovedPassage> passages) =>
        AtomicFiles.Write(entry.Path, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(passages), null, DataProtectionScope.CurrentUser));
}
