using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using Kritzel.Core;
using Kritzel.Core.Processing;

namespace Kritzel.App;

/// <param name="Item">The model being fetched, by its name in <see cref="SpeechModels"/>.</param>
public sealed record DownloadProgress(string Item, long Received, long Total);

/// <summary>
/// The speech models on this computer: each in a folder of its own, fetched
/// once, checked against its checksum and never touched again.
/// </summary>
public sealed class ModelManager(string dataDirectory, HttpClient httpClient, IReadOnlyDictionary<string, SpeechModel>? catalog = null)
{
    private readonly IReadOnlyDictionary<string, SpeechModel> catalog = catalog ?? SpeechModels.All;
    private readonly HashSet<string> downloading = new(StringComparer.OrdinalIgnoreCase);

    public string ModelDirectory { get; } = Path.Combine(dataDirectory, "models");

    public event EventHandler<DownloadProgress>? Progress;
    public event EventHandler<string>? DownloadFinished;

    public string PathOf(string model) => Path.Combine(ModelDirectory, model);

    /// <summary>Every file there at its full size. Checksums are checked once, when a file arrives.</summary>
    public bool IsReady(string model) =>
        catalog.TryGetValue(model, out var files) && files.Files.All(file => Has(model, file));

    private bool Has(string model, DownloadArtifact file) =>
        new FileInfo(Path.Combine(PathOf(model), file.FileName)) is { Exists: true } info && info.Length == file.Size;

    /// <summary>What the model weighs, on this computer or still to come.</summary>
    public long Size(string model) => catalog[model].Size;

    public bool IsDownloading(string model)
    {
        lock (downloading) return downloading.Contains(model);
    }

    public async Task EnsureReadyAsync(string model, CancellationToken cancellationToken = default)
    {
        if (!catalog.TryGetValue(model, out var wanted)) throw new InvalidOperationException($"Unknown model: {model}");
        lock (downloading)
        {
            // A second click while the first download runs would fetch the same
            // file into the same place twice.
            if (!downloading.Add(model)) return;
        }
        try
        {
            if (IsReady(model)) return;
            Directory.CreateDirectory(PathOf(model));
            long before = 0;
            foreach (var file in wanted.Files)
            {
                if (!Has(model, file))
                    await DownloadAsync(model, file, before, wanted.Size, cancellationToken).ConfigureAwait(false);
                before += file.Size;
            }
        }
        finally
        {
            lock (downloading) downloading.Remove(model);
        }
        DownloadFinished?.Invoke(this, model);
    }

    /// <param name="before">What the model's earlier files weigh, so one bar runs through all of them.</param>
    private async Task DownloadAsync(string model, DownloadArtifact file, long before, long total, CancellationToken cancellationToken)
    {
        var destination = Path.Combine(PathOf(model), file.FileName);
        var partial = destination + ".partial";
        // A download that stopped halfway goes on where it stopped, rather than
        // starting the better part of a gigabyte again.
        var have = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (have > file.Size) { File.Delete(partial); have = 0; }
        if (have < file.Size)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
            if (have > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var resumed = have > 0 && response.StatusCode == System.Net.HttpStatusCode.PartialContent;
            if (!resumed) have = 0;
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var output = new FileStream(partial, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 128, true);
            var buffer = new byte[1024 * 128];
            var received = have;
            var reported = long.MinValue;
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;
                // Each report redraws a window; every megabyte is often enough.
                if (received - reported < 1_000_000 && received != file.Size) continue;
                reported = received;
                Progress?.Invoke(this, new DownloadProgress(model, before + received, total));
            }
        }
        if (!await MatchesAsync(partial, file.Sha256, cancellationToken).ConfigureAwait(false))
        {
            File.Delete(partial);
            throw new InvalidDataException($"{file.FileName} did not match its checksum.");
        }
        AtomicFiles.Replace(partial, destination);
    }

    private static async Task<bool> MatchesAsync(string path, string expected, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }
}
