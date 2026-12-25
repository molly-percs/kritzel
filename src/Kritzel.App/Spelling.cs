using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using TextBox = System.Windows.Controls.TextBox;

namespace Kritzel.App;

/// <summary>
/// Whether a word exists, asked of the spelling dictionaries Windows has for
/// German and English. Nothing leaves the computer for it. The dictionaries
/// answer only on a thread with a message loop, so they have one of their own.
/// </summary>
internal static class Spelling
{
    private static readonly Lazy<(Dispatcher Loop, IReadOnlyList<TextBox> Spellers)> own = new(Start);

    /// <returns>Null when Windows has no dictionary for either language.</returns>
    public static bool? IsWord(string word)
    {
        var (loop, spellers) = own.Value;
        return spellers.Count == 0 ? null : loop.Invoke(() => spellers.Any(speller => Knows(speller, word)));
    }

    private static (Dispatcher, IReadOnlyList<TextBox>) Start()
    {
        var ready = new TaskCompletionSource<(Dispatcher, IReadOnlyList<TextBox>)>();
        var thread = new Thread(() =>
        {
            try
            {
                ready.SetResult((Dispatcher.CurrentDispatcher, [.. new[] { "de-DE", "en-US" }.Select(Speller).Where(speller => !Knows(speller, "Xqzvkwpf"))]));
                Dispatcher.Run();
            }
            catch (Exception exception) when (!ready.Task.IsCompleted) { ready.SetException(exception); }
        }) { IsBackground = true, Name = "Spelling" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }

    private static TextBox Speller(string language)
    {
        var box = new TextBox { Language = XmlLanguage.GetLanguage(language) };
        box.SpellCheck.IsEnabled = true;
        return box;
    }

    private static bool Knows(TextBox speller, string word)
    {
        speller.Text = word;
        // A dictionary that is missing finds no mistake in anything, which is what the made-up word above is for.
        return speller.GetSpellingError(0) is null;
    }
}
