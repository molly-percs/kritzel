using System.Text;
using System.Text.Json;

namespace Kritzel.Core;

/// <summary>
/// Writes a file so that a reader sees the old one or the new one, never half
/// of either: everything goes into a second file, which then takes the place of
/// the first.
/// </summary>
public static class AtomicFiles
{
    /// <summary>
    /// camelCase, as <see cref="WriteJsonAsync"/> writes it — and what must read
    /// it back: System.Text.Json's own default is PascalCase and case-sensitive,
    /// and reads every field of these files as null.
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static void Write(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text));

    public static void Write(string path, byte[] contents)
    {
        var temporary = Beside(path);
        try
        {
            File.WriteAllBytes(temporary, contents);
            Replace(temporary, path);
        }
        finally { File.Delete(temporary); }
    }

    public static Task WriteJsonAsync(string path, object value, CancellationToken cancellationToken) =>
        WriteTextAsync(path, JsonSerializer.Serialize(value, JsonOptions), cancellationToken);

    public static async Task WriteTextAsync(string path, string text, CancellationToken cancellationToken)
    {
        var temporary = Beside(path);
        try
        {
            await File.WriteAllTextAsync(temporary, text, cancellationToken).ConfigureAwait(false);
            Replace(temporary, path);
        }
        finally { File.Delete(temporary); }
    }

    /// <summary>
    /// Moves a finished file over another. A virus scanner, the search index or a
    /// cloud folder opens every new file for a moment, and Windows refuses to
    /// replace an open one, so this waits up to about a second for them.
    /// </summary>
    public static void Replace(string finished, string path)
    {
        for (var wait = 20; ; wait *= 2)
        {
            try
            {
                File.Move(finished, path, overwrite: true);
                return;
            }
            catch (Exception exception) when (wait < 1000 && File.Exists(finished) && exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(wait);
            }
        }
    }

    /// <summary>
    /// Reads a file somebody else may be replacing this moment. Windows refuses to
    /// open it for that instant, which is no reason to give a meeting up, so this
    /// waits as long as <see cref="Replace"/> does.
    /// </summary>
    public static async Task<string> ReadTextAsync(string path, CancellationToken cancellationToken = default)
    {
        for (var wait = 20; ; wait *= 2)
        {
            try { return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (wait < 1000 && exception is IOException or UnauthorizedAccessException
                && exception is not (FileNotFoundException or DirectoryNotFoundException))
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static string Beside(string path) => $"{path}.tmp-{Guid.NewGuid():N}";
}
