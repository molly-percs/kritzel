using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kritzel.Core.Processing;

/// <summary>When a cut passage began and ended. No words and no reason, because this lies beside the recording for good.</summary>
public sealed record PrivateTalkTime(int Id, long FromMs, long ToMs);

/// <summary>A cut that has begun and is not finished.</summary>
/// <param name="Passages">The passages it takes out.</param>
/// <param name="Transcript">
/// The hash the transcript has once it is cut, as long as nobody knows whether it
/// was: only a crash in that moment leaves it. Null once the transcript is cut.
/// </param>
/// <param name="OnlySound">Everything is done but the sound, which could not be silenced.</param>
public sealed record PrivateTalkPending(IReadOnlyList<int> Passages, string? Transcript = null, bool OnlySound = false);

/// <summary>
/// private.json: that a transcript was checked, and what was taken out of it. No
/// passages means that nothing private was found.
/// </summary>
/// <param name="Store">The file with the words, in kritzel's own data, until <paramref name="Expires"/>.</param>
/// <param name="Filed">Copies had been filed elsewhere when something was cut or put back, where nobody changes them. Null for no.</param>
/// <param name="OldSummary">The summary was written before the cut and stays, because no service for summaries is chosen. Null for no.</param>
public sealed record PrivateTalkRecord(
    DateTimeOffset At,
    IReadOnlyList<PrivateTalkTime> Passages,
    IReadOnlyList<int> BroughtBack,
    string? Store = null,
    DateTimeOffset? Expires = null,
    PrivateTalkPending? Pending = null,
    bool? Filed = null,
    bool? OldSummary = null)
{
    /// <summary>What "3 private passages removed" counts.</summary>
    [JsonIgnore]
    public int Removed => Passages.Count(passage => !BroughtBack.Contains(passage.Id));
}

/// <summary>private.ask: what was found when it was too much to cut unasked.</summary>
/// <param name="Transcript">The hash of the transcript whose lines the passages count.</param>
public sealed record PrivateTalkQuestion(double Share, string Transcript, IReadOnlyList<PrivatePassage> Passages);

/// <summary>The files in a session that say how far the search for private talk has come.</summary>
public static class PrivateTalkFiles
{
    public const string Record = "private.json";
    public const string Question = "private.ask";
    public const string Requested = "private.requested";
    public const string Deferred = "private.deferred";
    public const string Failed = "private.failed";
    public const string Off = "private.off";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Null when the meeting was never checked, or its file cannot be read.</summary>
    public static PrivateTalkRecord? Read(string sessionDirectory) =>
        Read<PrivateTalkRecord>(sessionDirectory, Record) is { Passages: not null, BroughtBack: not null, Pending: null or { Passages: not null } } record ? record : null;

    public static void Write(string sessionDirectory, PrivateTalkRecord record) => Write(sessionDirectory, Record, record);

    public static PrivateTalkQuestion? ReadQuestion(string sessionDirectory) =>
        Read<PrivateTalkQuestion>(sessionDirectory, Question) is { Transcript: not null, Passages: not null } question ? question : null;

    public static void WriteQuestion(string sessionDirectory, PrivateTalkQuestion question) => Write(sessionDirectory, Question, question);

    /// <summary>What makes two transcripts the same: every line with its time, words and speaker.</summary>
    public static string Hash(TranscriptDocument transcript) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(transcript.Segments)));

    private static T? Read<T>(string sessionDirectory, string name) where T : class
    {
        try
        {
            var path = Path.Combine(sessionDirectory, name);
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Options) : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static void Write<T>(string sessionDirectory, string name, T value) =>
        AtomicFiles.Write(Path.Combine(sessionDirectory, name), JsonSerializer.SerializeToUtf8Bytes(value, Options));
}
