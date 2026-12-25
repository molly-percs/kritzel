using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Kritzel.Core.Processing;
using Block = Markdig.Syntax.Block;

namespace Kritzel.App;

/// <summary>What an edit in a transcript led to, with all it takes to forget it again.</summary>
/// <param name="Line">The line as it reads now.</param>
/// <param name="Typed">Its words as somebody typed them, before what was learned went for the rest of the line.</param>
/// <param name="Rules">What the transcript put right before it.</param>
/// <param name="Dictionary">The dictionary's misspellings before it.</param>
internal sealed record TranscriptEdit(string Directory, SpokenLine Line, string Typed, IReadOnlyList<WordChange> Learned, IReadOnlyList<WordChange> Offered,
    IReadOnlyDictionary<string, string> Rules, IReadOnlyDictionary<string, string> Dictionary);

/// <summary>
/// A transcript one can write in: the words somebody said, one line at a time.
/// Times, names and everything else stay as they are. A line is done when the
/// caret leaves it, with Enter, or when the window loses the keyboard; Escape
/// brings its words back.
/// </summary>
internal sealed class TranscriptView : MarkdownPreview
{
    private Dictionary<int, SpokenLine> lines = [];
    private string markdown = "";
    /// <summary>The paragraph somebody is writing in, once a word in it is another one.</summary>
    private Paragraph? open;
    private bool filling;

    /// <summary>A line got other words.</summary>
    public event Action<SpokenLine, string>? Edited;

    public TranscriptView()
    {
        IsReadOnly = false;
        IsUndoEnabled = true;
        AllowDrop = false;
        CommandManager.AddPreviewExecutedHandler(this, OnCommand);
        DataObject.AddCopyingHandler(this, (_, args) => { if (args.IsDragDrop) args.CancelCommand(); });
        TextChanged += (_, _) =>
        {
            if (filling || LineAt(CaretPosition) is not { } paragraph) return;
            open = Text(paragraph) == Shown(paragraph) ? null : paragraph;
        };
        SelectionChanged += (_, _) => { if (!filling && open is not null && CaretPosition.Paragraph != open) Commit(); };
        LostKeyboardFocus += (_, _) => Commit();
    }

    /// <summary>Hands over what was written, when anything was.</summary>
    public void Commit()
    {
        if (open is not { } paragraph) return;
        open = null;
        var line = (SpokenLine)paragraph.Tag;
        var words = Text(paragraph) is { } text && text.StartsWith(line.Head, StringComparison.Ordinal) ? OneLine(text[line.Head.Length..]) : "";
        // A line without words is no correction, and one whose head was hurt cannot be read.
        if (words.Length == 0 || words == line.Words) { Fill(paragraph, line); return; }
        // Until the file is read again this is what stands there.
        paragraph.Tag = line with { Words = words };
        Edited?.Invoke(line, words);
    }

    private void Revert()
    {
        if (open is not { } paragraph) return;
        open = null;
        Fill(paragraph, (SpokenLine)paragraph.Tag);
        CaretPosition = paragraph.ContentEnd;
    }

    public override void ShowMarkdown(string text, bool again = false)
    {
        // Under somebody's hands nothing is replaced; what they write is written, and read again after that.
        if (again && open is not null) return;
        if (again && TryRefill(text)) return;
        open = null;
        lines = TranscriptWriter.SpokenLines(text).ToDictionary(line => line.At);
        markdown = text;
        filling = true;
        try { base.ShowMarkdown(text, again); }
        finally { filling = false; }
    }

    public override void ShowText(string text)
    {
        (open, lines, markdown) = (null, [], "");
        filling = true;
        try { base.ShowText(text); }
        finally { filling = false; }
    }

    /// <summary>Changes only the words that are other ones, so the caret and the place stay when nothing else is new.</summary>
    private bool TryRefill(string text)
    {
        var paragraphs = Document.Blocks.OfType<Paragraph>().Where(paragraph => paragraph.Tag is SpokenLine).ToArray();
        var next = TranscriptWriter.SpokenLines(text);
        if (paragraphs.Length == 0 || paragraphs.Length != next.Count || Rest(markdown, [.. lines.Values.OrderBy(line => line.At)]) != Rest(text, next)) return false;
        for (var index = 0; index < next.Count; index++)
        {
            if (((SpokenLine)paragraphs[index].Tag).Words != next[index].Words) Fill(paragraphs[index], next[index]);
            else paragraphs[index].Tag = next[index];
        }
        lines = next.ToDictionary(line => line.At);
        markdown = text;
        Took(text);
        return true;

        static string Rest(string whole, IReadOnlyList<SpokenLine> spoken)
        {
            var rest = new System.Text.StringBuilder();
            var from = 0;
            foreach (var line in spoken)
            {
                rest.Append(whole, from, line.WordsAt - from);
                from = line.End;
            }
            return rest.Append(whole, from, whole.Length - from).ToString();
        }
    }

    /// <summary>The words as they are, not as Markdown: nobody dictates a heading, and what is typed over has to be what is in the file.</summary>
    protected override System.Windows.Documents.Block? Own(Block block, string source)
    {
        if (!lines.TryGetValue(block.Span.Start, out var line) || block.Span.End >= line.End) return null;
        var paragraph = NewParagraph();
        Fill(paragraph, line);
        return paragraph;
    }

    private void Fill(Paragraph paragraph, SpokenLine line)
    {
        var outer = filling;
        filling = true;
        try
        {
            paragraph.Tag = line;
            paragraph.Inlines.Clear();
            var head = TextRun(line.Head);
            head.FontWeight = FontWeights.Bold;
            paragraph.Inlines.Add(head);
            // The space is the words': typed right behind it, a letter is one of theirs and not bold.
            paragraph.Inlines.Add(TextRun(" " + line.Words));
            // Undoing goes back to what somebody wrote and never into what was filled in.
            IsUndoEnabled = false;
            IsUndoEnabled = true;
        }
        finally { filling = outer; }
    }

    private static string Text(Paragraph paragraph) => new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text;

    private static string Shown(Paragraph paragraph) => (SpokenLine)paragraph.Tag is var line ? line.Head + " " + line.Words : "";

    private static Paragraph? LineAt(TextPointer position) => position.Paragraph is { Tag: SpokenLine } paragraph ? paragraph : null;

    /// <summary>Where in the words of a line a position is; negative in the time and the name.</summary>
    private static int Offset(TextPointer position, Paragraph paragraph) =>
        new TextRange(paragraph.ContentStart, position).Text.Length - ((SpokenLine)paragraph.Tag).Head.Length - 1;

    /// <summary>Whether what is selected, or the place of the caret, lies in the words of one line.</summary>
    private bool InWords => LineAt(Selection.Start) is { } paragraph && Selection.End.Paragraph == paragraph && Offset(Selection.Start, paragraph) >= 0;

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        if (!InWords) e.Handled = true;
        base.OnPreviewTextInput(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && open is not null)
        {
            Revert();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    private void OnCommand(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command == ApplicationCommands.Paste) { Paste(); e.Handled = true; return; }
        if (e.Command == ApplicationCommands.Cut) { e.Handled = !InWords; return; }
        if (e.Command == ApplicationCommands.Delete) { e.Handled = !InWords; return; }
        if (e.Command is not RoutedCommand command || command.OwnerType != typeof(EditingCommands)) return;
        e.Handled = command.Name switch
        {
            "Backspace" or "ShiftBackspace" or "DeletePreviousWord" => !InWords || Selection.IsEmpty && Before.Length == 0,
            "Delete" or "DeleteNextWord" => !InWords || Selection.IsEmpty && LineAt(CaretPosition) is { } paragraph && new TextRange(CaretPosition, paragraph.ContentEnd).IsEmpty,
            "Space" or "ShiftSpace" => !InWords,
            "EnterParagraphBreak" or "EnterLineBreak" => Done(),
            var name => !name.StartsWith("Move", StringComparison.Ordinal) && !name.StartsWith("Select", StringComparison.Ordinal),
        };

        bool Done()
        {
            Commit();
            return true;
        }
    }

    /// <summary>The words of the line before the caret.</summary>
    private string Before => LineAt(CaretPosition) is { } paragraph && Offset(CaretPosition, paragraph) is var offset and > 0
        ? new TextRange(paragraph.ContentStart, CaretPosition).Text[^offset..] : "";

    /// <summary>Words alone, on one line, whatever they were copied from.</summary>
    private new void Paste()
    {
        if (!InWords) return;
        string text;
        try { text = Clipboard.ContainsText() ? OneLine(Clipboard.GetText()) : ""; }
        catch (System.Runtime.InteropServices.ExternalException) { return; }
        if (text.Length == 0) return;
        Selection.Text = text;
        CaretPosition = Selection.End;
    }

    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
