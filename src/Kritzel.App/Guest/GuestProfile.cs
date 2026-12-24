using System.IO;

namespace Kritzel.App.Guest;

/// <summary>
/// The folder a guest's browser works in, one for each page that is opened. What
/// a meeting page leaves behind belongs to that meeting, so it goes with it.
/// </summary>
internal static class GuestProfile
{
    public static string Folder(string dataDirectory) => Path.Combine(dataDirectory, "guest");

    public static string New(string dataDirectory) => Path.Combine(Folder(dataDirectory), Guid.NewGuid().ToString("N"));

    /// <summary>Folders a crash or a quick exit left behind. One still in use stays for the next time.</summary>
    public static void ClearLeftovers(string dataDirectory)
    {
        try
        {
            if (Directory.Exists(Folder(dataDirectory))) Directory.Delete(Folder(dataDirectory), recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    public static async Task DeleteAsync(string profile)
    {
        for (var attempt = 0; attempt < 20 && Directory.Exists(profile); attempt++)
        {
            try
            {
                Directory.Delete(profile, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(250).ConfigureAwait(false);
            }
        }
    }
}
