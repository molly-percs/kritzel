namespace Kritzel.Core.Recording;

/// <summary>A process playing sound, as Windows lists it, with the names of the processes above it and the output device it plays on.</summary>
public sealed record RenderSession(int ProcessId, string ProcessName, IReadOnlyList<string> Ancestors, bool Active, float Peak,
    string? DeviceId = null, string? DeviceName = null);

/// <summary>
/// Which process the other side of a call is heard from. Usually the call app's
/// own process tree, which is what the capture has always taken. The new Teams
/// plays a call through a media process of its own that Windows starts outside
/// that tree — on the test laptop the call track of two meetings in a row was
/// digital silence from start to end while the microphone track was fine.
/// </summary>
public static class CallAudioTarget
{
    /// <summary>
    /// A process of the call app's family that is playing sound outside the
    /// app's own process tree, or null when the tree already holds whatever the
    /// call plays — then the capture takes the tree, as before.
    /// </summary>
    public static RenderSession? OutsideTheTree(IEnumerable<RenderSession> sessions, string processFamily)
    {
        var family = BaseName(processFamily);
        if (family.Length == 0) return null;
        return sessions
            .Where(session => session.Active && BelongsTo(session, family) && !InTree(session, family))
            .OrderByDescending(session => session.Peak)
            .FirstOrDefault();
    }

    /// <summary>
    /// Of the family when it is named after it — ms-teams_modulehost for
    /// ms-teams — or started by it.
    /// </summary>
    public static bool BelongsTo(RenderSession session, string family) =>
        BaseName(session.ProcessName).StartsWith(family, StringComparison.OrdinalIgnoreCase) || InTree(session, family);

    private static bool InTree(RenderSession session, string family) =>
        BaseName(session.ProcessName).Equals(family, StringComparison.OrdinalIgnoreCase)
        || session.Ancestors.Any(ancestor => BaseName(ancestor).Equals(family, StringComparison.OrdinalIgnoreCase));

    public static string BaseName(string process)
    {
        var name = Path.GetFileName(process.Trim());
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}
