using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kritzel.Core;
using Kritzel.Core.Recording;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Kritzel.App;

/// <summary>
/// Turns the call app's track and the device loopbacks into the one call track
/// the transcript is made from, system.wav, and writes down what was chosen
/// and why in audio-decision.json. Everything downstream — transcription, the
/// echo filter, the kept audio — sees a single call track as it always has.
/// </summary>
internal static partial class CallTrackSettler
{
    public const string DecisionFile = "audio-decision.json";

    [GeneratedRegex(@"^endpoint-\d+\.wav$", RegexOptions.IgnoreCase)]
    private static partial Regex EndpointFileName();

    public static IEnumerable<string> EndpointFiles(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "endpoint-*.wav").Where(path => EndpointFileName().IsMatch(Path.GetFileName(path)))
            : [];

    public static object Describe(TrackLevels levels) => new
    {
        peak = levels.Peak,
        rms = levels.Rms,
        active_seconds = levels.ActiveSeconds,
        seconds = levels.Seconds,
    };

    /// <param name="app">The app's track levels, or null when it never started.</param>
    /// <param name="details">What the capture knows besides the levels, written into the decision file as it is.</param>
    public static CallTrackDecision Settle(
        string directory,
        string systemPath,
        TrackLevels? app,
        IReadOnlyList<(EndpointTrack Track, string Path, IReadOnlyCollection<string> Roles)> endpoints,
        bool wholeSystem,
        IDictionary<string, object?> details)
    {
        var decision = CallTrackChoice.Choose(app, endpoints.Select(item => item.Track).ToList(), wholeSystem);
        var report = new Dictionary<string, object?>(details)
        {
            ["chosen"] = decision.Chosen,
            ["reason"] = decision.Reason,
            ["mixed"] = decision.Mixed,
            ["app"] = app is null ? null : Describe(app),
            ["endpoints"] = endpoints.Select(item => new
            {
                track = item.Track.Name,
                device = item.Track.Device,
                roles = item.Roles,
                carries_call_app = item.Track.CarriesCallApp,
                levels = Describe(item.Track.Levels),
            }).ToList(),
        };
        // The decision is written before any file moves, so a crash in between
        // still leaves the reason on disk.
        WriteDecision(directory, report);
        Apply(systemPath, decision, endpoints.ToDictionary(item => item.Track.Name, item => item.Path, StringComparer.OrdinalIgnoreCase));
        return decision;
    }

    /// <summary>
    /// A recording that kritzel did not live to stop still has its device
    /// loopbacks beside the app's track. They are measured from the files and
    /// settled as the stop would have done, so the transcript is never made
    /// from a silent app track while the call is on disk next to it.
    /// </summary>
    public static void RecoverAfterCrash(string directory)
    {
        var files = EndpointFiles(directory).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) return;
        var systemPath = Path.Combine(directory, "system.wav");
        try
        {
            foreach (var file in files) AudioPreprocessor.RepairHeader(file);
            var app = AudioPreprocessor.HasSamples(systemPath) ? Measure(systemPath) : (TrackLevels?)null;
            // Which device the call app played on is not known any more; every
            // device counts alike.
            var endpoints = files.Select(file => (new EndpointTrack(Path.GetFileNameWithoutExtension(file), null, false,
                AudioPreprocessor.HasSamples(file) ? Measure(file) : TrackLevels.Silent), file, (IReadOnlyCollection<string>)Array.Empty<string>())).ToList();
            Settle(directory, systemPath, app, endpoints, wholeSystem: false,
                new Dictionary<string, object?> { ["mode"] = "recovered after kritzel stopped during the recording" });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            // The files stay as they are; the app's track is transcribed alone.
        }
    }

    private static void Apply(string systemPath, CallTrackDecision decision, IReadOnlyDictionary<string, string> endpoints)
    {
        if (decision.UseEndpoints)
        {
            var chosen = decision.Mixed.Where(endpoints.ContainsKey).Select(name => endpoints[name]).Where(AudioPreprocessor.HasSamples).ToList();
            if (chosen.Count == 1) AtomicFiles.Replace(chosen[0], systemPath);
            else if (chosen.Count > 1)
            {
                var partial = systemPath + ".mixing";
                Mix(chosen, partial);
                AtomicFiles.Replace(partial, systemPath);
            }
        }
        // The tracks not chosen are only evidence for the decision file, and
        // hundreds of megabytes each.
        foreach (var path in endpoints.Values) File.Delete(path);
    }

    /// <summary>
    /// Mono float tracks of the same recording, summed into one. All of them
    /// start at the recording's start, so no offsets are needed; one at
    /// another sample rate is resampled to the first one's.
    /// </summary>
    public static void Mix(IReadOnlyList<string> inputs, string destination)
    {
        var readers = inputs.Select(path => new AudioFileReader(path)).ToList();
        try
        {
            var rate = readers[0].WaveFormat.SampleRate;
            var sources = readers.Select(reader =>
            {
                ISampleProvider source = reader;
                if (source.WaveFormat.Channels > 1)
                {
                    var mono = new MultiplexingSampleProvider([source], 1);
                    mono.ConnectInputToOutput(0, 0);
                    source = mono;
                }
                return source.WaveFormat.SampleRate == rate ? source : new WdlResamplingSampleProvider(source, rate);
            });
            var mixer = new MixingSampleProvider(sources) { ReadFully = false };
            WaveFileWriter.CreateWaveFile(destination, mixer.ToWaveProvider());
        }
        finally
        {
            foreach (var reader in readers) reader.Dispose();
        }
    }

    /// <summary>The levels of a track on disk, measured as <see cref="TrackWriter"/> measures them while writing.</summary>
    public static TrackLevels Measure(string path)
    {
        using var reader = new AudioFileReader(path);
        var channels = reader.WaveFormat.Channels;
        var meter = new LevelMeter(reader.WaveFormat.SampleRate);
        var buffer = new float[reader.WaveFormat.SampleRate * channels];
        var mono = new float[reader.WaveFormat.SampleRate];
        long frames = 0;
        int read;
        while ((read = ((ISampleProvider)reader).Read(buffer.AsSpan())) > 0)
        {
            var count = read / channels;
            for (var frame = 0; frame < count; frame++) mono[frame] = buffer[frame * channels];
            // A made-up timeline from the start of the file: only the order of
            // the windows matters here.
            meter.Add(mono.AsSpan(0, count), 1 + frames * 10_000_000 / reader.WaveFormat.SampleRate);
            frames += count;
        }
        return meter.Snapshot();
    }

    private static void WriteDecision(string directory, object report)
    {
        try
        {
            File.WriteAllText(Path.Combine(directory, DecisionFile),
                JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Diagnostics only; the choice itself does not depend on them.
        }
    }
}
