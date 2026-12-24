using System.Net;
using System.Text.RegularExpressions;

namespace Kritzel.Core.Recording;

public enum MeetingPlatform
{
    Teams,
    Zoom,
    Meet,
}

/// <summary>
/// The link to a meeting the guest can be brought into, found in whatever text
/// somebody has: the link alone, or a whole invitation.
/// </summary>
/// <remarks>
/// Only https, only the hosts of the three platforms and only addresses that lead
/// into a meeting count. An invitation also holds links to options, dial-in
/// numbers and help pages, and a look-alike host must never open in a window that
/// carries kritzel's name.
/// </remarks>
public sealed partial record GuestLink(MeetingPlatform Platform, Uri Address)
{
    /// <summary>The first link in the text that leads into a meeting, or null.</summary>
    public static GuestLink? Find(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (Match match in Links().Matches(text))
        {
            // A sentence may end right behind the link, and HTML mail spells & as &amp;.
            var candidate = WebUtility.HtmlDecode(match.Value).TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '\'');
            if (Read(candidate) is { } link) return link;
        }
        // Zoom and Meet write their links without the scheme now and then; people do when they type them.
        var bare = text.Trim();
        return !bare.Contains("://", StringComparison.Ordinal) && !bare.Any(char.IsWhiteSpace) ? Read("https://" + bare) : null;
    }

    private static GuestLink? Read(string candidate)
    {
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)) return null;
        // Outlook wraps the links of an invitation in an address of its own. The
        // real one is written inside it, so nobody has to be asked for it.
        if (Unwrapped(uri) is { } inner) uri = inner;
        return PlatformOf(uri) is { } platform && LeadsToMeeting(platform, uri.AbsolutePath) ? new GuestLink(platform, uri) : null;
    }

    private static Uri? Unwrapped(Uri uri)
    {
        if (!IsHttps(uri) || !uri.IdnHost.EndsWith(".safelinks.protection.outlook.com", StringComparison.OrdinalIgnoreCase)) return null;
        var target = uri.Query.TrimStart('?').Split('&').FirstOrDefault(pair => pair.StartsWith("url=", StringComparison.OrdinalIgnoreCase));
        return target is not null && Uri.TryCreate(Uri.UnescapeDataString(target[4..]), UriKind.Absolute, out var inner) ? inner : null;
    }

    /// <summary>Whose page this is, or null for anybody else's.</summary>
    public static MeetingPlatform? PlatformOf(Uri uri)
    {
        if (!IsHttps(uri)) return null;
        var host = uri.IdnHost.ToLowerInvariant();
        return host switch
        {
            "teams.microsoft.com" or "teams.live.com" or "teams.cloud.microsoft" => MeetingPlatform.Teams,
            "meet.google.com" => MeetingPlatform.Meet,
            "zoom.us" => MeetingPlatform.Zoom,
            // Companies have a zoom.us address of their own, and the web client lives at app.zoom.us.
            _ when host.EndsWith(".zoom.us", StringComparison.Ordinal) => MeetingPlatform.Zoom,
            _ => null,
        };
    }

    /// <summary>https at its usual port and with no name in front of the host, where a familiar one could be made to stand.</summary>
    private static bool IsHttps(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    private static bool LeadsToMeeting(MeetingPlatform platform, string path) => platform switch
    {
        MeetingPlatform.Teams => TeamsMeeting().IsMatch(path),
        MeetingPlatform.Zoom => ZoomMeeting().IsMatch(path),
        _ => MeetMeeting().IsMatch(path),
    };

    [GeneratedRegex("""https://[^\s<>"|]+""", RegexOptions.IgnoreCase)]
    private static partial Regex Links();

    [GeneratedRegex("^/(l/meetup-join/.+|meet/.+)", RegexOptions.IgnoreCase)]
    private static partial Regex TeamsMeeting();

    [GeneratedRegex(@"^/([jw]/\d+|my/[^/]+|wc/join/\d+|wc/\d+/join)/?$", RegexOptions.IgnoreCase)]
    private static partial Regex ZoomMeeting();

    [GeneratedRegex("^/([a-z]{3}-[a-z]{4}-[a-z]{3}|lookup/[^/]+)/?$", RegexOptions.IgnoreCase)]
    private static partial Regex MeetMeeting();
}
