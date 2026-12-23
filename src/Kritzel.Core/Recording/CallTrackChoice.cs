namespace Kritzel.Core.Recording;

/// <summary>A loopback of one output device, recorded beside the call app's own track.</summary>
/// <param name="Name">The file name without extension, endpoint-1 and so on.</param>
/// <param name="Device">The device's friendly name, for the decision file.</param>
/// <param name="CarriesCallApp">Whether the call app had a sound session on this device while it was recorded.</param>
public sealed record EndpointTrack(string Name, string? Device, bool CarriesCallApp, TrackLevels Levels);

/// <summary>Which recording of the call side goes into the transcript, and why.</summary>
/// <param name="UseEndpoints">False for the call app's own track, true for the device loopbacks.</param>
/// <param name="Mixed">The endpoint tracks to mix into the call track when <paramref name="UseEndpoints"/> is set.</param>
public sealed record CallTrackDecision(bool UseEndpoints, IReadOnlyList<string> Mixed, string Reason)
{
    public string Chosen => UseEndpoints ? "endpoints" : "app";
}

/// <summary>
/// Picks the call side for the transcript from the call app's own track and the
/// loopbacks of the output devices. The app's track is the cleaner one — it
/// holds the call and nothing else — so it wins whenever it heard about as much
/// as the devices did. When it heard far less, the capture of the app went
/// wrong: the new Teams on the test laptop left it silent through two whole
/// meetings while the people in the call came out of the laptop's speakers.
/// Silence on the call side is never the answer while a device played speech.
/// </summary>
public static class CallTrackChoice
{
    /// <summary>Less sound than this on every device is no evidence against the app's track.</summary>
    public const double MinimumActiveSeconds = 2;

    /// <summary>The share of the devices' sound the app's track must reach to count as comparable.</summary>
    public const double Comparable = 0.5;

    /// <param name="app">The call app's track, or null when it never started.</param>
    /// <param name="wholeSystem">
    /// Set when the person asked for every sound on the computer. The app's track
    /// is then a loopback of the default device only, and the device loopbacks,
    /// which include it and any other device a call plays on, win whenever they
    /// heard anything.
    /// </param>
    public static CallTrackDecision Choose(TrackLevels? app, IReadOnlyList<EndpointTrack> endpoints, bool wholeSystem = false)
    {
        var heard = endpoints.Where(track => track.Levels.ActiveSeconds >= MinimumActiveSeconds).ToList();
        // The devices the call app played on say most about the call; the others
        // may carry music or a video next to it and only count without them.
        var callDevices = heard.Where(track => track.CarriesCallApp).ToList();
        var candidates = callDevices.Count > 0 ? callDevices : heard;
        var appActive = app?.ActiveSeconds ?? 0;

        if (candidates.Count == 0)
            return new CallTrackDecision(app is null && endpoints.Count > 0, app is null ? endpoints.Select(track => track.Name).ToList() : [],
                app is null ? "the call app's track never started and no device played sound" : "no device played sound, the call app's track stays");

        var loudest = candidates.Max(track => track.Levels.ActiveSeconds);
        var names = candidates.Select(track => track.Name).ToList();
        if (app is null)
            return new CallTrackDecision(true, names, "the call app's track never started");
        if (wholeSystem)
            return new CallTrackDecision(true, heard.Select(track => track.Name).ToList(),
                "every sound on this computer was asked for, so every device that played sound is mixed");
        if (appActive >= loudest * Comparable)
            return new CallTrackDecision(false, [],
                $"the call app's track heard {appActive:0.#} s of sound, comparable to {loudest:0.#} s on the devices");
        return new CallTrackDecision(true, names,
            $"the call app's track heard {appActive:0.#} s of sound against {loudest:0.#} s on the devices");
    }
}

/// <summary>
/// The live check while a call is recorded: when the call app's track stays
/// silent while the devices play sound and the microphone hears someone, the
/// capture of the app is taken to have failed, and the call's sound is judged
/// from the device loopbacks from then on — for the stop rules, the meter and
/// live transcription — until the app's track carries sound again.
/// </summary>
public sealed class CallSideWatch
{
    /// <summary>How long a call runs before its silence on the app's track is believed.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(20);

    /// <summary>How much sound the app's track must carry again before the devices are let go.</summary>
    public const double RecoverySeconds = 3;

    private readonly long started100ns;
    private double appActiveAtSwitch;

    public CallSideWatch(long started100ns) => this.started100ns = started100ns;

    public bool UsingEndpoints { get; private set; }

    /// <returns>A line for the trace when the judgement changed, otherwise null.</returns>
    public string? Update(long now100ns, TrackLevels app, TrackLevels microphone, TrackLevels endpoints)
    {
        var window = Window.Ticks;
        if (now100ns - started100ns < window) return null;
        bool Recent(TrackLevels levels) => levels.LastActive100ns > 0 && now100ns - levels.LastActive100ns <= window;

        if (!UsingEndpoints)
        {
            if (Recent(app) || !Recent(endpoints) || microphone.ActiveSeconds <= 0) return null;
            UsingEndpoints = true;
            appActiveAtSwitch = app.ActiveSeconds;
            return $"the call app's track has been silent for {Window.TotalSeconds:0} s while the speakers played sound and the microphone heard someone, so the call's sound is now taken from the speakers";
        }
        // The app's track has to prove itself again with a few seconds of sound,
        // so that a single notification chime does not switch back and forth.
        if (Recent(app) && app.ActiveSeconds - appActiveAtSwitch >= RecoverySeconds)
        {
            UsingEndpoints = false;
            return "the call app's track carries sound again, so the call's sound is taken from it again";
        }
        return null;
    }
}
