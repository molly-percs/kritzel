using System.IO;
using System.Net.Http;
using Kritzel.App;
using Kritzel.App.Speech;
using Kritzel.Core.Processing;

namespace Kritzel.Live.Tests;

/// <summary>Speech models that are there without a download, and a speech service that must not be asked.</summary>
internal static class TestSpeech
{
    public static ModelManager Models(string root, HttpClient http, bool ready = true)
    {
        var catalog = new[] { SpeechModels.Parakeet, SpeechModels.ParakeetNpu, SpeechModels.ParakeetHexagon }
            .ToDictionary(name => name, name => new SpeechModel(name, [new DownloadArtifact("https://models.invalid/" + name, "", 0, "model")]));
        var models = new ModelManager(root, http, catalog);
        if (ready)
        {
            Directory.CreateDirectory(models.PathOf(SpeechModels.Parakeet));
            File.WriteAllBytes(Path.Combine(models.PathOf(SpeechModels.Parakeet), "model"), []);
        }
        return models;
    }

    public sealed class Unused : ISpeechService
    {
        public Task<SpeechOutcome> RunAsync(SpeechJob job, Action<double, double>? progress,
            Action<string, IReadOnlyList<TimedWord>>? found, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("This test has an engine of its own.");
    }
}
