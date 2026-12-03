using AvaloniaEdit.Document;

namespace DataUi.App.Views;

/// <summary>
/// Ctrl+/: comments or uncomments the lines a selection touches with <c>--</c>, which every
/// supported dialect accepts. If every non-blank line is already commented they are uncommented;
/// otherwise all are commented, at the column of the least-indented line so the shape of the code
/// stays readable. One undo step.
/// </summary>
public static class LineComments
{
    private const string Marker = "--";

    /// <summary>Toggles the lines from the selection; returns the new selection covering them.</summary>
    public static (int Start, int Length) Toggle(TextDocument document, int selectionStart, int selectionLength)
    {
        ArgumentNullException.ThrowIfNull(document);
        var first = document.GetLineByOffset(selectionStart);
        var last = document.GetLineByOffset(selectionStart + selectionLength);

        // A selection of whole lines ends at the start of the next one, which is not part of it.
        if (selectionLength > 0 && last.LineNumber > first.LineNumber && selectionStart + selectionLength == last.Offset)
        {
            last = last.PreviousLine;
        }

        var lines = new List<DocumentLine>();
        for (var line = first; line is not null && line.LineNumber <= last.LineNumber; line = line.NextLine)
        {
            lines.Add(line);
        }

        var content = lines.Where(line => !string.IsNullOrWhiteSpace(document.GetText(line))).ToList();
        if (content.Count == 0)
        {
            return (selectionStart, selectionLength);
        }

        var uncomment = content.All(line => document.GetText(line).TrimStart().StartsWith(Marker, StringComparison.Ordinal));
        var column = content.Min(line => Indent(document.GetText(line)));
        document.BeginUpdate();
        try
        {
            // Last line first, so earlier offsets stay valid.
            foreach (var line in Enumerable.Reverse(content))
            {
                var text = document.GetText(line);
                if (uncomment)
                {
                    var at = text.IndexOf(Marker, StringComparison.Ordinal);
                    var length = Marker.Length + (at + Marker.Length < text.Length && text[at + Marker.Length] == ' ' ? 1 : 0);
                    document.Remove(line.Offset + at, length);
                }
                else
                {
                    document.Insert(line.Offset + column, Marker + " ");
                }
            }
        }
        finally
        {
            document.EndUpdate();
        }

        return (first.Offset, last.EndOffset - first.Offset);
    }

    private static int Indent(string line) => line.Length - line.TrimStart(' ', '\t').Length;
}
