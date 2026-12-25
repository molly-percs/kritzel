using System.IO;
using System.Net;
using System.Net.Http;
using Kritzel.App;
using Kritzel.Core.Processing;
using NAudio.Wave;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>A transcription server of the user's own, played by a handler that keeps what it was asked.</summary>
public sealed class OwnServerTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("kritzel-own-server-").FullName;
    private readonly List<(string Url, string? Key, string Body)> asked = [];

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
    }

    private OwnServerTranscriptionEngine Engine(string transcript, string? models, string? key = null, string model = "", string url = "https://speech.example/v1/") =>
        new(new HttpClient(new Server(request =>
        {
            asked.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), request.Content?.ReadAsStringAsync().Result ?? ""));
            var said = request.Method == HttpMethod.Get ? models : transcript;
            return new HttpResponseMessage(said is null ? HttpStatusCode.NotFound : HttpStatusCode.OK) { Content = new StringContent(said ?? "") };
        })), url, key, model, "de");

    private string Track(string name)
    {
        var path = Path.Combine(directory, name);
        using var writer = new WaveFileWriter(path, new WaveFormat(16_000, 16, 1));
        for (var index = 0; index < 32_000; index++) writer.WriteSample((float)Math.Sin(index / 6.0) * 0.3f);
        return path;
    }

    [Fact]
    public async Task Both_tracks_go_to_the_address_with_the_servers_speech_model_and_keep_their_side_and_time()
    {
        var engine = Engine("""{"segments":[{"start":0.5,"end":1.5,"text":" Guten Tag "}]}""",
            """{"data":[{"id":"llama-3"},{"id":"Systran/faster-whisper-large-v3"}]}""", key: "geheim");
        var audio = new SessionAudio(directory, "Test", Track("mic.wav"), Track("system.wav"), null, 0, 2000);

        var transcript = await engine.TranscribeAsync(audio, CancellationToken.None);

        Assert.Equal(["https://speech.example/v1/models", "https://speech.example/v1/audio/transcriptions", "https://speech.example/v1/audio/transcriptions"], asked.Select(request => request.Url));
        Assert.All(asked, request => Assert.Equal("Bearer geheim", request.Key));
        Assert.All(asked.Skip(1), request => Assert.Contains("Systran/faster-whisper-large-v3", request.Body));
        Assert.Equal([500L, 2500L], transcript.Segments.Select(segment => segment.StartMs));
        Assert.All(transcript.Segments, segment => Assert.Equal("Guten Tag", segment.Text));
        Assert.Equal(2, transcript.Segments.Select(segment => segment.Speaker).Distinct().Count());

        // A second go after a crash asks the server for nothing it has answered.
        asked.Clear();
        await engine.TranscribeAsync(audio, CancellationToken.None);
        Assert.DoesNotContain(asked, request => request.Url.EndsWith("transcriptions"));
    }

    [Fact]
    public async Task A_plain_server_without_key_model_list_or_times_will_do()
    {
        var engine = Engine("""{"text":"Nur Text"}""", null, url: "http://localhost:8000/v1");
        var transcript = await engine.TranscribeAsync(new SessionAudio(directory, "Test", null, null, Track("source.wav"), 0, 0), CancellationToken.None);
        var segment = Assert.Single(transcript.Segments);
        Assert.Equal((0L, "Nur Text"), (segment.StartMs, segment.Text));
        Assert.InRange(segment.EndMs, 1900, 2100);
        Assert.All(asked, request => Assert.Null(request.Key));
        Assert.Contains("whisper-1", asked[^1].Body);
    }

    [Fact]
    public async Task A_meeting_never_crosses_the_network_in_the_clear()
    {
        var engine = Engine("{}", null, url: "http://speech.example/v1");
        await Assert.ThrowsAsync<ProcessingFailure>(() => engine.TranscribeAsync(new SessionAudio(directory, "Test", null, null, Track("source.wav"), 0, 0), CancellationToken.None));
        Assert.Empty(asked);
    }
}
