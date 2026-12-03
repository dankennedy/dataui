using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using DataUi.Core.Completion;
using DataUi.Core.Connections;

namespace DataUi.App.Views;

/// <summary>One entry in the editor's completion list; inserts the name quoted for the dialect.</summary>
internal sealed class SqlCompletionData(CompletionItem item, DatabasePlatformKind platform) : ICompletionData
{
    public IImage? Image => null;

    // The list filters and matches on this as the user types.
    public string Text => item.Name;

    public object Content => item.Detail is null ? $"{item.Name}   {Label(item.Kind)}" : $"{item.Name}   {item.Detail}";

    public object Description => item.Detail is null ? Label(item.Kind) : $"{item.Name} {item.Detail}";

    public double Priority => 0;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
        textArea.Document.Replace(completionSegment, SqlCompletion.Quote(item.Name, platform));

    private static string Label(CompletionItemKind kind) => kind switch
    {
        CompletionItemKind.Schema => "schema",
        CompletionItemKind.View => "view",
        CompletionItemKind.TableFunction => "table function",
        CompletionItemKind.Column => "column",
        _ => "table",
    };
}
