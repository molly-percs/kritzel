using System.Net;
using System.Security.Cryptography;
using Kritzel.App;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class ModelManagerTests
{
    private static readonly byte[] First = Enumerable.Range(0, 3000).Select(index => (byte)index).ToArray();
    private static readonly byte[] Second = Enumerable.Range(0, 5000).Select(index => (byte)(index * 7)).ToArray();

    private static readonly Dictionary<string, SpeechModel> Catalog = new()
    {
        ["small"] = new("small",
        [
            new DownloadArtifact("https://models.test/a.bin", Convert.ToHexStringLower(SHA256.HashData(First)), First.Length, "a.bin"),
            new DownloadArtifact("https://models.test/b.bin", Convert.ToHexStringLower(SHA256.HashData(Second)), Second.Length, "b.bin"),
        ]),
    };

    [Fact]
    public async Task A_model_is_ready_once_all_its_files_are_here_and_is_not_fetched_again()
    {
        using var temporary = new TemporaryDirectory();
        var server = new Server();
        var manager = new ModelManager(temporary.Path, new HttpClient(server), Catalog);
        var progress = new List<DownloadProgress>();
        var finished = new List<string>();
        manager.Progress += (_, step) => progress.Add(step);
        manager.DownloadFinished += (_, model) => finished.Add(model);
        Assert.False(manager.IsReady("small"));

        await manager.EnsureReadyAsync("small");

        Assert.True(manager.IsReady("small"));
        Assert.Equal(["small"], finished);
        Assert.Equal(First, File.ReadAllBytes(Path.Combine(manager.PathOf("small"), "a.bin")));
        Assert.Equal(Second, File.ReadAllBytes(Path.Combine(manager.PathOf("small"), "b.bin")));
        Assert.Equal(manager.Size("small"), progress[^1].Received);
        Assert.All(progress, step => Assert.Equal(8000, step.Total));

        await manager.EnsureReadyAsync("small");
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task A_download_that_stopped_halfway_goes_on_where_it_stopped()
    {
        using var temporary = new TemporaryDirectory();
        var server = new Server();
        var manager = new ModelManager(temporary.Path, new HttpClient(server), Catalog);
        Directory.CreateDirectory(manager.PathOf("small"));
        File.WriteAllBytes(Path.Combine(manager.PathOf("small"), "a.bin.partial"), First[..1000]);

        await manager.EnsureReadyAsync("small");

        Assert.Equal(1000, server.Requests[0].Headers.Range!.Ranges.Single().From);
        Assert.Equal(First, File.ReadAllBytes(Path.Combine(manager.PathOf("small"), "a.bin")));
    }

    [Fact]
    public async Task A_file_with_the_wrong_checksum_is_thrown_away()
    {
        using var temporary = new TemporaryDirectory();
        var server = new Server { Damage = true };
        var manager = new ModelManager(temporary.Path, new HttpClient(server), Catalog);

        await Assert.ThrowsAsync<InvalidDataException>(() => manager.EnsureReadyAsync("small"));

        Assert.False(manager.IsReady("small"));
        Assert.False(manager.IsDownloading("small"));
        Assert.Empty(Directory.GetFiles(manager.PathOf("small")));
    }

    [Fact]
    public void The_real_models_come_from_pinned_versions_over_https()
    {
        Assert.Equal([SpeechModels.Parakeet, SpeechModels.ParakeetHexagon, SpeechModels.ParakeetNpu, SpeechModels.Voices], SpeechModels.All.Keys.Order());
        foreach (var file in SpeechModels.All.Values.SelectMany(model => model.Files))
        {
            Assert.Matches("^https://(huggingface\\.co/[^/]+/[^/]+/resolve/[0-9a-f]{40}|github\\.com/palatine-dev/kritzel/releases/download/(speech|voice)-model-[0-9]+)/", file.Url);
            Assert.Matches("^[0-9a-f]{64}$", file.Sha256);
            Assert.True(file.Size > 0);
        }
    }

    private sealed class Server : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public bool Damage { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var body = request.RequestUri!.AbsolutePath == "/a.bin" ? First.ToArray() : Second.ToArray();
            if (Damage) body[5] ^= 1;
            var from = (int)(request.Headers.Range?.Ranges.Single().From ?? 0);
            return Task.FromResult(new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new ByteArrayContent(body[from..]) });
        }
    }
}
