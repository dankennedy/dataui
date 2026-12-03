using Avalonia;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;

namespace DataUi.App.Views;

/// <summary>
/// Ctrl+D: selects the next occurrence of the selected text (or of the word at the caret), and
/// while several are selected, typing, Backspace, Delete and Enter edit all of them at once, as one
/// undo step. AvaloniaEdit has a single caret, so the extra selections are kept here as anchored
/// ranges that move with edits, drawn by a background renderer. Escape, a click or a caret key
/// returns to a single caret.
/// </summary>
public sealed class MultiSelection : IBackgroundRenderer
{
    private readonly TextEditor editor;
    private readonly List<(TextAnchor Start, TextAnchor End)> ranges = [];

    // The word Ctrl+D selected from a bare caret; matching stays to whole words only from there.
    private (int Start, int End)? selectedWord;
    private bool wholeWords;
    private bool editing;

    public MultiSelection(TextEditor editor)
    {
        this.editor = editor;
        editor.TextArea.TextView.BackgroundRenderers.Add(this);
        Watch(editor.Document);
        editor.DocumentChanged += (_, _) =>
        {
            Clear();
            Watch(editor.Document);
        };
    }

    private TextDocument? watched;

    // Changes made elsewhere (undo, paste, replace) end the multi-selection.
    private void Watch(TextDocument? document)
    {
        if (watched is not null)
        {
            watched.Changed -= OnDocumentChanged;
        }

        watched = document;
        if (watched is not null)
        {
            watched.Changed += OnDocumentChanged;
        }
    }

    private void OnDocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (!editing)
        {
            Clear();
        }
    }

    public KnownLayer Layer => KnownLayer.Selection;

    public bool IsActive => ranges.Count > 1;

    /// <summary>The selected ranges as (offset, length), in document order.</summary>
    public IReadOnlyList<(int Offset, int Length)> Ranges =>
        [.. ranges.Select(range => (range.Start.Offset, range.End.Offset - range.Start.Offset)).Order()];

    /// <summary>
    /// Adds the next occurrence after the last one selected, wrapping round; with nothing selected,
    /// first selects the word at the caret. Matching ignores case. As in VS Code, a word Ctrl+D picked
    /// from the caret matches whole words only, while text the user selected matches anywhere, so
    /// selecting "Waypoint" also finds it inside WaypointJobEntry.
    /// </summary>
    public void SelectNext()
    {
        var document = editor.Document;
        if (ranges.Count == 0)
        {
            if (editor.SelectionLength == 0)
            {
                var (start, end) = WordAt(document, editor.CaretOffset);
                if (start == end)
                {
                    return;
                }

                editor.Select(start, end - start);
                selectedWord = (start, end);
                return;
            }

            var selection = (editor.SelectionStart, editor.SelectionStart + editor.SelectionLength);
            wholeWords = selectedWord == selection;
            selectedWord = null;
            Add(selection.Item1, selection.Item2);
        }

        var (lastStart, lastEnd) = (ranges[^1].Start.Offset, ranges[^1].End.Offset);
        var target = document.GetText(lastStart, lastEnd - lastStart);
        var wholeWord = wholeWords && target.All(IsWordChar);
        var text = document.Text;
        foreach (var from in new[] { lastEnd, 0 })
        {
            for (var index = text.IndexOf(target, from, StringComparison.OrdinalIgnoreCase);
                 index >= 0;
                 index = text.IndexOf(target, index + 1, StringComparison.OrdinalIgnoreCase))
            {
                var end = index + target.Length;
                var isWord = !wholeWord || ((index == 0 || !IsWordChar(text[index - 1])) && (end == text.Length || !IsWordChar(text[end])));
                if (isWord && !ranges.Any(range => range.Start.Offset == index))
                {
                    Add(index, end);
                    ShowLast();
                    return;
                }

                if (from == 0 && index >= lastStart)
                {
                    break;
                }
            }
        }
    }

    /// <summary>Types into every range; true if handled.</summary>
    public bool Type(string text) => Edit(range => (range.Start, range.End, text));

    /// <summary>Every selected text in document order, one per line, as copied to the clipboard.</summary>
    public string SelectedText =>
        string.Join(NewLine, Ranges.Select(range => editor.Document.GetText(range.Offset, range.Length)));

    /// <summary>Removes every selected text, for cut.</summary>
    public bool DeleteSelections() => Edit(range => (range.Start, range.End, string.Empty));

    /// <summary>
    /// Pastes into every range: with one clipboard line per range, each gets its own line (so a cut
    /// pastes back where it came from); otherwise each gets the whole text.
    /// </summary>
    public bool Paste(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return lines.Length == ranges.Count
            ? Edit((range, index) => (range.Start, range.End, lines[index]))
            : Type(text);
    }

    public string NewLine => TextUtilities.GetNewLineFromDocument(editor.Document, editor.TextArea.Caret.Line);

    /// <summary>Backspace in every range: deletes the selection, or the character before the caret.</summary>
    public bool Backspace() =>
        Edit(range => range.Start == range.End ? (Math.Max(0, range.Start - 1), range.End, string.Empty) : (range.Start, range.End, string.Empty));

    /// <summary>Delete in every range: deletes the selection, or the character after the caret.</summary>
    public bool Delete() =>
        Edit(range => range.Start == range.End ? (range.Start, Math.Min(editor.Document.TextLength, range.End + 1), string.Empty) : (range.Start, range.End, string.Empty));

    public void Clear()
    {
        if (ranges.Count == 0)
        {
            return;
        }

        ranges.Clear();
        editor.TextArea.TextView.InvalidateLayer(Layer);
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!IsActive)
        {
            return;
        }

        var brush = editor.TextArea.SelectionBrush ?? Brushes.LightBlue;
        var caret = new Pen(editor.TextArea.Foreground ?? Brushes.Black, 1);
        foreach (var (start, end) in ranges)
        {
            if (start.Offset == end.Offset)
            {
                var position = textView.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(start.Offset)), VisualYPosition.LineTop) - textView.ScrollOffset;
                var bottom = textView.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(start.Offset)), VisualYPosition.LineBottom) - textView.ScrollOffset;
                drawingContext.DrawLine(caret, position, bottom);
                continue;
            }

            if (start.Offset == editor.SelectionStart && end.Offset == editor.SelectionStart + editor.SelectionLength)
            {
                continue; // The editor draws its own selection.
            }

            var builder = new BackgroundGeometryBuilder { AlignToWholePixels = true, CornerRadius = 1 };
            builder.AddSegment(textView, new TextSegment { StartOffset = start.Offset, EndOffset = end.Offset });
            if (builder.CreateGeometry() is { } geometry)
            {
                drawingContext.DrawGeometry(brush, null, geometry);
            }
        }
    }

    // Applies one edit per range, last first so earlier offsets stay valid, as a single undo step;
    // afterwards each range is a caret after its new text.
    private bool Edit(Func<(int Start, int End), (int Start, int End, string Text)> change) => Edit((range, _) => change(range));

    // The index passed to <paramref name="change"/> is the range's position in document order.
    private bool Edit(Func<(int Start, int End), int, (int Start, int End, string Text)> change)
    {
        if (!IsActive)
        {
            return false;
        }

        var document = editor.Document;
        var edits = ranges
            .Select(range => (range.Start.Offset, range.End.Offset))
            .Order()
            .Select((range, index) => change(range, index))
            .OrderByDescending(edit => edit.Start)
            .ToList();
        var carets = new List<int>();
        editing = true;
        document.BeginUpdate();
        try
        {
            foreach (var (start, end, text) in edits)
            {
                document.Replace(start, end - start, text);
            }
        }
        finally
        {
            document.EndUpdate();
            editing = false;
        }

        // Each edit shifted the ones after it; the anchors know where each range ended up.
        foreach (var (start, end) in ranges)
        {
            carets.Add(end.Offset);
        }

        ranges.Clear();
        foreach (var offset in carets.Distinct().Order())
        {
            Add(offset, offset);
        }

        editor.SelectionLength = 0;
        editor.CaretOffset = ranges[^1].End.Offset;
        editor.TextArea.TextView.InvalidateLayer(Layer);
        return true;
    }

    private void Add(int start, int end)
    {
        var document = editor.Document;
        var startAnchor = document.CreateAnchor(start);
        startAnchor.MovementType = AnchorMovementType.BeforeInsertion;
        var endAnchor = document.CreateAnchor(end);
        endAnchor.MovementType = AnchorMovementType.AfterInsertion;
        ranges.Add((startAnchor, endAnchor));
    }

    // The editor's own selection follows the newest range; the renderer draws the others.
    private void ShowLast()
    {
        var (start, end) = ranges[^1];
        editor.Select(start.Offset, end.Offset - start.Offset);
        editor.TextArea.Caret.BringCaretToView();
        editor.TextArea.TextView.InvalidateLayer(Layer);
    }

    private static (int Start, int End) WordAt(TextDocument document, int offset)
    {
        var text = document.Text;
        var start = offset;
        while (start > 0 && IsWordChar(text[start - 1]))
        {
            start--;
        }

        var end = offset;
        while (end < text.Length && IsWordChar(text[end]))
        {
            end++;
        }

        return (start, end);
    }

    private static bool IsWordChar(char character) => char.IsLetterOrDigit(character) || character is '_' or '$' or '#' or '@';
}
