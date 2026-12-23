using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Styling;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.TextMate;
using DataUi.App.ViewModels;
using DataUi.App.Views.Highlighting;
using DataUi.Core.Completion;
using DataUi.Core.Formatting;
using DataUi.Core.Schema;
using TextMateSharp.Grammars;

namespace DataUi.App.Views;

public sealed partial class QueryEditorView : UserControl
{
    private TextMate.Installation? textMate;
    private SqlRegistryOptions? registryOptions;
    private string? grammarScope;
    private bool swallowNextTextInput;
    private QueryDocumentViewModel? insertSource;
    private readonly MultiSelection multiSelection;

    /// <summary>The Ctrl+D selections; exposed for tests.</summary>
    public MultiSelection MultiSelection => multiSelection;
    private double helpWidth = 460;

    // Help follows the caret once it settles, so typing does not navigate on every key.
    private readonly Avalonia.Threading.DispatcherTimer helpTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    public QueryEditorView()
    {
        InitializeComponent();
        multiSelection = new MultiSelection(Editor);

        // A click puts the caret somewhere new, so it ends a multi-selection.
        Editor.TextArea.AddHandler(PointerPressedEvent, (_, _) => multiSelection.Clear(), RoutingStrategies.Tunnel, handledEventsToo: true);
        RunButton.Click += (_, _) => ExecuteCurrent();
        ExportButton.Click += (_, _) => ExportCurrent();
        FormatButton.Click += (_, _) => FormatCurrent();
        EstimatedPlanItem.Click += (_, _) => ExplainCurrent(Core.Plans.PlanMode.Estimated);
        ActualPlanItem.Click += (_, _) => ExplainCurrent(Core.Plans.PlanMode.Actual);
        // Tunnel so the shortcut is seen before the text area handles the key itself.
        Editor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        Editor.AddHandler(TextInputEvent, OnEditorTextInput, RoutingStrategies.Tunnel);
        helpTimer.Tick += (_, _) =>
        {
            helpTimer.Stop();
            UpdateHelp();
        };
        Editor.TextArea.Caret.PositionChanged += (_, _) => RestartHelpTimer();
        Editor.TextArea.SelectionChanged += (_, _) => RestartHelpTimer();
        Editor.TextArea.TextEntered += (_, e) =>
        {
            if (e.Text is "." or " ")
            {
                _ = ShowCompletionAsync();
            }
        };
        DataContextChanged += (_, _) =>
        {
            ApplyGrammar();
            if (insertSource is not null)
            {
                insertSource.InsertRequested -= OnInsertRequested;
                insertSource.PropertyChanged -= OnDocumentPropertyChanged;
            }

            insertSource = DataContext as QueryDocumentViewModel;
            if (insertSource is not null)
            {
                insertSource.InsertRequested += OnInsertRequested;
                insertSource.PropertyChanged += OnDocumentPropertyChanged;
            }

            SizeHelpColumn();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyHighlightingTheme();
        ActualThemeVariantChanged += OnThemeVariantChanged;
        Editor.TextArea.Focus();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeVariantChanged;
        textMate?.Dispose();
        textMate = null;
        grammarScope = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e) => ApplyHighlightingTheme();

    private void ApplyHighlightingTheme()
    {
        var themeName = ActualThemeVariant == ThemeVariant.Dark ? ThemeName.DarkPlus : ThemeName.LightPlus;
        if (textMate is null || registryOptions is null)
        {
            registryOptions = new SqlRegistryOptions(themeName);
            textMate = Editor.InstallTextMate(registryOptions);
            ApplyGrammar();
        }
        else
        {
            textMate.SetTheme(registryOptions.LoadTheme(themeName));
        }
    }

    // Each console highlights the dialect of its connection.
    private void OnDocumentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(QueryDocumentViewModel.IsHelpOpen))
        {
            SizeHelpColumn();
        }
    }

    // The splitter resizes the column, so the panel's width lives there; it is kept while closed.
    private void SizeHelpColumn()
    {
        var column = EditorArea.ColumnDefinitions[2];
        if (DataContext is QueryDocumentViewModel { IsHelpOpen: true })
        {
            column.Width = new GridLength(helpWidth);
        }
        else
        {
            if (column.Width.IsAbsolute)
            {
                helpWidth = column.ActualWidth > 0 ? column.ActualWidth : helpWidth;
            }

            column.Width = GridLength.Auto;
        }
    }

    /// <summary>The open completion list, if any; exposed for tests.</summary>
    public CompletionWindow? Completion { get; private set; }

    // Typing '.' or a space after FROM/JOIN, or Ctrl+Space, offers names from the cached schema.
    private async Task ShowCompletionAsync()
    {
        if (Completion is not null || DataContext is not QueryDocumentViewModel document
            || await document.GetCompletionSchemaAsync() is not { } schema)
        {
            return;
        }

        var caret = Editor.CaretOffset;
        if (Completion is not null || SqlCompletion.Complete(Editor.Document.Text, caret, schema, document.PlatformHasSchemas) is not { } result)
        {
            return;
        }

        var window = new CompletionWindow(Editor.TextArea) { StartOffset = result.ReplaceStart, EndOffset = caret };
        foreach (var item in result.Items)
        {
            window.CompletionList.CompletionData.Add(new SqlCompletionData(item, document.Connection.Platform));
        }

        if (caret > result.ReplaceStart)
        {
            window.CompletionList.SelectItem(Editor.Document.GetText(result.ReplaceStart, caret - result.ReplaceStart));
        }

        window.Closed += (_, _) => Completion = null;
        Completion = window;
        window.Show();
    }

    private void RestartHelpTimer()
    {
        if (DataContext is QueryDocumentViewModel { IsHelpOpen: true })
        {
            helpTimer.Stop();
            helpTimer.Start();
        }
    }

    // Only the text near the caret is needed to find the keyword there.
    private void UpdateHelp()
    {
        if (DataContext is not QueryDocumentViewModel { IsHelpOpen: true } document)
        {
            return;
        }

        // A selection is looked up as a phrase; long selections are code, not a phrase to look up.
        const int maxPhrase = 100;
        if (Editor.SelectionLength is > 0 and <= maxPhrase)
        {
            document.ShowHelpForSelection(Editor.SelectedText);
            return;
        }

        const int window = 300;
        var caret = Editor.CaretOffset;
        var start = Math.Max(0, caret - window);
        var length = Math.Min(Editor.Document.TextLength, caret + window) - start;
        document.ShowHelpAt(Editor.Document.GetText(start, length), caret - start);
    }

    // Document.Replace keeps the text as given; pasting through the text area would normalise line endings.
    private void OnInsertRequested(object? sender, string text)
    {
        Editor.Document.Replace(Editor.SelectionStart, Editor.SelectionLength, text);
        Editor.SelectionLength = 0;
        Editor.TextArea.Focus();
    }

    private void ApplyGrammar()
    {
        if (textMate is null || DataContext is not QueryDocumentViewModel document)
        {
            return;
        }

        var scope = SqlGrammars.ScopeFor(document.Connection.Platform);
        if (scope != grammarScope)
        {
            textMate.SetGrammar(scope);
            grammarScope = scope;
        }
    }

    // Alt+X (Option+X on macOS) runs the highlighted text, or the whole console when nothing is highlighted.
    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (HandleMultiSelectionKey(e))
        {
            swallowNextTextInput = false;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Alt && (e.PhysicalKey == PhysicalKey.X || e.Key == Key.X))
        {
            ExecuteCurrent();
            swallowNextTextInput = true;
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Control && (e.PhysicalKey == PhysicalKey.E || e.Key == Key.E))
        {
            swallowNextTextInput = false;
            ExportCurrent();
            e.Handled = true;
        }
        else if ((e.PhysicalKey == PhysicalKey.L || e.Key == Key.L)
            && e.KeyModifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift))
        {
            swallowNextTextInput = false;
            ExplainCurrent(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? Core.Plans.PlanMode.Actual : Core.Plans.PlanMode.Estimated);
            e.Handled = true;
        }
        else if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control)
        {
            swallowNextTextInput = false;
            _ = ShowCompletionAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.F1 && e.KeyModifiers == KeyModifiers.None && DataContext is QueryDocumentViewModel helpDocument)
        {
            swallowNextTextInput = false;
            helpDocument.IsHelpOpen = !helpDocument.IsHelpOpen;
            UpdateHelp();
            e.Handled = true;
        }
        else if (e.Key == Key.F1 && e.KeyModifiers == KeyModifiers.Alt)
        {
            swallowNextTextInput = false;
            DescribeCurrent();
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Control && (e.PhysicalKey == PhysicalKey.C || e.Key == Key.C)
            && DataContext is QueryDocumentViewModel { IsExecuting: true } document)
        {
            // While a query runs Ctrl+C stops it, as in a terminal, even with the run's SQL still selected.
            swallowNextTextInput = false;
            document.CancelCommand.Execute(null);
            e.Handled = true;
        }
        else
        {
            // Windows and Linux produce no text for Alt+X, so the flag must not outlive the shortcut
            // or it would swallow the next character typed.
            swallowNextTextInput = false;
        }
    }

    // On macOS Option+X also produces a character ("≈") straight after the key; keep it out of the editor.
    private void OnEditorTextInput(object? sender, TextInputEventArgs e)
    {
        if (swallowNextTextInput)
        {
            swallowNextTextInput = false;
            e.Handled = true;
        }
        else if (!string.IsNullOrEmpty(e.Text) && multiSelection.Type(e.Text))
        {
            e.Handled = true;
        }
    }

    // Ctrl+D adds the next occurrence; while several are selected, editing keys apply to all of
    // them and keys that move the caret return to one. Ctrl+R opens find and replace.
    private bool HandleMultiSelectionKey(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && (e.PhysicalKey == PhysicalKey.D || e.Key == Key.D))
        {
            multiSelection.SelectNext();
            e.Handled = true;
            return true;
        }

        // Ctrl+Alt+L (as in DataGrip) or Shift+Alt+F (as in VS Code) formats the SQL.
        if ((e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt) && (e.PhysicalKey == PhysicalKey.L || e.Key == Key.L))
            || (e.KeyModifiers == (KeyModifiers.Shift | KeyModifiers.Alt) && (e.PhysicalKey == PhysicalKey.F || e.Key == Key.F)))
        {
            FormatCurrent();
            e.Handled = true;
            return true;
        }

        // Ctrl+/ (the slash key, or / on the number pad) toggles line comments.
        if (e.KeyModifiers == KeyModifiers.Control && (e.PhysicalKey is PhysicalKey.Slash or PhysicalKey.NumPadDivide || e.Key is Key.OemQuestion or Key.Divide))
        {
            multiSelection.Clear();
            var (start, length) = LineComments.Toggle(Editor.Document, Editor.SelectionStart, Editor.SelectionLength);
            if (Editor.SelectionLength > 0)
            {
                Editor.Select(start, length);
            }

            e.Handled = true;
            return true;
        }

        if (e.KeyModifiers == KeyModifiers.Control && (e.PhysicalKey == PhysicalKey.R || e.Key == Key.R))
        {
            multiSelection.Clear();
            Editor.SearchPanel.IsReplaceMode = true;
            Editor.SearchPanel.Open();
            Editor.SearchPanel.Reactivate();
            e.Handled = true;
            return true;
        }

        if (!multiSelection.IsActive)
        {
            return false;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.C or Key.X or Key.V)
        {
            // While a query runs Ctrl+C cancels it (handled after this), even with selections.
            if (e.Key == Key.C && DataContext is QueryDocumentViewModel { IsExecuting: true })
            {
                return false;
            }

            _ = ClipboardAsync(e.Key);
            e.Handled = true;
            return true;
        }

        switch (e.Key)
        {
            case Key.Back:
                e.Handled = multiSelection.Backspace();
                return true;
            case Key.Delete:
                e.Handled = multiSelection.Delete();
                return true;
            case Key.Enter:
                e.Handled = multiSelection.Type(multiSelection.NewLine);
                return true;
            case Key.Tab:
                e.Handled = multiSelection.Type("	");
                return true;
            case Key.Escape:
                multiSelection.Clear();
                e.Handled = true;
                return true;
            case Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown:
            case Key.Z or Key.Y when e.KeyModifiers == KeyModifiers.Control:
                multiSelection.Clear();
                return false;
            default:
                return false;
        }
    }

    // Copy, cut and paste across every Ctrl+D selection.
    private async Task ClipboardAsync(Key key)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        if (key is Key.C or Key.X)
        {
            await clipboard.SetTextAsync(multiSelection.SelectedText);
            if (key == Key.X)
            {
                multiSelection.DeleteSelections();
            }
        }
        else if (await clipboard.TryGetTextAsync() is { Length: > 0 } text)
        {
            multiSelection.Paste(text);
        }
    }

    /// <summary>Formats the selection, or the whole console, as one undo step.</summary>
    public void FormatCurrent()
    {
        if (DataContext is not QueryDocumentViewModel document)
        {
            return;
        }

        multiSelection.Clear();
        var selected = Editor.SelectionLength > 0;
        var (start, length) = selected ? (Editor.SelectionStart, Editor.SelectionLength) : (0, Editor.Document.TextLength);
        var text = Editor.Document.GetText(start, length);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var platform = document.Connection.Platform;
        if (SqlFormatter.Format(text, platform, SqlGrammars.KeywordsFor(platform)) is not { } formatted)
        {
            document.Messages.Add(Core.Execution.ExecutionMessage.Warning(
                "Not formatted: the SQL uses something the formatter cannot lay out safely (such as a mysql DELIMITER script), so it was left as it is."));
            return;
        }

        // Keep the editor's line endings, and a selection's leading indentation and final line break.
        var newLine = AvaloniaEdit.Document.TextUtilities.GetNewLineFromDocument(Editor.Document, Editor.TextArea.Caret.Line);
        var leading = text[..(text.Length - text.TrimStart().Length)];
        var trailing = text.EndsWith('\n') ? newLine : string.Empty;
        formatted = leading + formatted.Replace("\n", newLine, StringComparison.Ordinal) + trailing;
        if (formatted == text)
        {
            return;
        }

        Editor.Document.Replace(start, length, formatted);
        if (selected)
        {
            Editor.Select(start, formatted.Length);
        }
        else
        {
            Editor.CaretOffset = Math.Min(Editor.CaretOffset, Editor.Document.TextLength);
        }
    }

    // Alt+F1 describes the highlighted object, as in SSMS, or the one at the caret.
    private void DescribeCurrent()
    {
        if (DataContext is not QueryDocumentViewModel document)
        {
            return;
        }

        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        var name = Editor.SelectionLength > 0
            ? ObjectName.Parse(Editor.SelectedText)
            : ObjectName.At(Editor.Document.GetText(line), Editor.CaretOffset - line.Offset);
        if (document.DescribeCommand.CanExecute(name))
        {
            document.DescribeCommand.Execute(name);
        }
    }

    // Ctrl+E exports what Alt+X would run: the highlighted text, or the whole console.
    private void ExportCurrent()
    {
        var sql = Editor.SelectionLength > 0 ? Editor.SelectedText : Editor.Text;
        if (DataContext is QueryDocumentViewModel document && document.ExportCommand.CanExecute(sql))
        {
            document.ExportCommand.Execute(sql);
        }
    }

    // Plans cover what Alt+X would run: the highlighted text, or the whole console.
    private void ExplainCurrent(Core.Plans.PlanMode mode)
    {
        if (DataContext is not QueryDocumentViewModel document)
        {
            return;
        }

        var sql = Editor.SelectionLength > 0 ? Editor.SelectedText : Editor.Text;
        var command = mode == Core.Plans.PlanMode.Actual ? document.ExplainActualCommand : document.ExplainEstimatedCommand;
        if (command.CanExecute(sql))
        {
            command.Execute(sql);
        }
    }

    // Selection if there is one, otherwise the whole console; statement-under-caret detection
    // arrives with the per-dialect statement splitter (plan 001, phase 2).
    private void ExecuteCurrent()
    {
        if (DataContext is not QueryDocumentViewModel document)
        {
            return;
        }

        var sql = Editor.SelectionLength > 0 ? Editor.SelectedText : Editor.Text;
        if (document.ExecuteCommand.CanExecute(sql))
        {
            document.ExecuteCommand.Execute(sql);
        }
    }
}
