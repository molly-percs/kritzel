using System.Reflection;
using System.Windows.Controls;
using Kritzel.App;
using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Xunit;

namespace Kritzel.Live.Tests;

public sealed class RecordingActionsTests
{
    [Fact]
    public void A_recording_without_audio_explains_disabled_audio_actions_in_its_details() => WindowThread.Run(() =>
    {
        WithWindow((window, root) =>
        {
            Select(window, Item(root, false), null);
            Assert.False(Field<Button>(window, "retranscribe").IsEnabled);
            Assert.False(Field<Button>(window, "listen").IsEnabled);
            Assert.Contains(Localized.T("This recording has no audio left", "Für diese Aufnahme gibt es keinen Ton mehr"),
                Field<TextBlock>(window, "processingStatus").Text);
        });
    });

    [Fact]
    public void Selecting_an_idle_completed_recording_enables_its_audio_actions_while_another_is_busy() => WindowThread.Run(() =>
    {
        WithWindow((window, root) =>
        {
            var busy = Item(root, true) with { Transcript = ProcessingStep.Pending, Summary = ProcessingStep.Pending };
            Select(window, busy, new(root, "transcribing", "Transcribing", true));
            Assert.False(Field<Button>(window, "retranscribe").IsEnabled);
            Assert.False(Field<Button>(window, "delete").IsEnabled);
            var completed = Item(root, true) with { Directory = Path.Combine(root, "other") };
            Select(window, completed, null);
            Assert.True(Field<Button>(window, "retranscribe").IsEnabled);
            Assert.True(Field<Button>(window, "listen").IsEnabled);
            Assert.True(Field<Button>(window, "delete").IsEnabled);
            Assert.False(Field<Button>(window, "finish").IsEnabled); // Nothing left to finish.
        });
    });

    private static SessionListItem Item(string directory, bool audio) => new(directory, "Test", DateTimeOffset.UtcNow,
        1, "manual", "parakeet", ProcessingStep.Done, ProcessingStep.Done, ProcessingStep.Done, 0, audio);

    private static void Select(RecordingsWindow window, SessionListItem item, ProcessingStatus? status)
    {
        var row = Activator.CreateInstance(typeof(RecordingsWindow).GetNestedType("Row", BindingFlags.NonPublic)!, item, status)!;
        var grid = Field<DataGrid>(window, "grid");
        grid.ItemsSource = new[] { row };
        grid.SelectedItem = row;
        ((Task)typeof(RecordingsWindow).GetMethod("ShowSelectedAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, null)!).GetAwaiter().GetResult();
    }

    private static T Field<T>(RecordingsWindow window, string name) =>
        (T)typeof(RecordingsWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    private static void WithWindow(Action<RecordingsWindow, string> test)
    {
        var root = Path.Combine(Path.GetTempPath(), "kritzel-actions-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var settings = AppSettings.CreateConservative(root);
        settings.RecordingsDirectory = Path.Combine(root, "recordings");
        File.WriteAllText(Path.Combine(root, "config.json"), System.Text.Json.JsonSerializer.Serialize(settings, AppSettings.JsonOptions));
        var store = new AppSettingsStore(Path.Combine(root, "config.json"), root);
        var runtime = (KritzelRuntime)typeof(KritzelRuntime).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single()
            .Invoke([store, store.Load(), root]);
        try
        {
            var window = new RecordingsWindow(runtime);
            try { test(window, root); }
            finally { window.Close(); }
        }
        finally
        {
            runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Directory.Delete(root, true);
        }
    }
}
