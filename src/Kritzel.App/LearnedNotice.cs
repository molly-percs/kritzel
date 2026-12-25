using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

/// <summary>
/// The line under a transcript that says what was learned from an edit, with
/// the way back, or asks about a word that exists. It goes by itself.
/// </summary>
internal sealed class LearnedNotice : Border
{
    private readonly TextBlock title = Ui.Title("");
    private readonly TextBlock detail = Ui.Detail("");
    private readonly ContentControl action = new() { Focusable = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly Queue<Action> waiting = [];

    public LearnedNotice()
    {
        Visibility = Visibility.Collapsed;
        Padding = new Thickness(12, 8, 12, 8);
        BorderThickness = new Thickness(0, 1, 0, 0);
        this.Brush(BorderBrushProperty, Brand.Divider);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(title);
        words.Children.Add(detail);
        var line = new DockPanel();
        DockPanel.SetDock(action, Dock.Right);
        line.Children.Add(action);
        line.Children.Add(words);
        Child = line;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(title, System.Windows.Automation.AutomationLiveSetting.Polite);
        clock.Tick += (_, _) => Next();
        // Not taken away from under the pointer.
        MouseEnter += (_, _) => clock.Stop();
        MouseLeave += (_, _) => { if (IsVisible) clock.Start(); };
        Unloaded += (_, _) => clock.Stop();
    }

    public void Learned(IReadOnlyList<WordChange> changes, Action undo) =>
        Add(T("Learned: ", "Gelernt: ") + string.Join(", ", changes.Select(change => $"{change.Heard} = {change.Meant}")), T("Only here", "Nur diese Stelle"), undo);

    public void Ask(WordChange change, Action replace) =>
        Add(T($"Always replace “{change.Heard}” with “{change.Meant}”?", $"„{change.Heard}“ immer durch „{change.Meant}“ ersetzen?"), T("Replace", "Ersetzen"), replace);

    private void Add(string words, string button, Action act)
    {
        waiting.Enqueue(() =>
        {
            title.Text = words;
            detail.Text = WordDialog.Reach(fromTranscript: true);
            action.Content = Ui.Button(button, () => { Next(); act(); }, small: true);
        });
        // One already read makes way for the newer one, a question waits for its turn.
        if (!clock.IsEnabled && !IsMouseOver) Next();
    }

    private void Next()
    {
        clock.Stop();
        if (!waiting.TryDequeue(out var show))
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        show();
        Visibility = Visibility.Visible;
        clock.Start();
        if (SystemParameters.ClientAreaAnimation) BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
    }
}
