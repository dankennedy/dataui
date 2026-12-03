using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using AvaloniaEdit.TextMate;
using DataUi.App.ViewModels;
using DataUi.App.Views.Highlighting;
using TextMateSharp.Grammars;

namespace DataUi.App.Views;

public sealed partial class QueryEditorView : UserControl
{
    private TextMate.Installation? textMate;
    private SqlRegistryOptions? registryOptions;
    private string? grammarScope;
    private bool swallowNextTextInput;
    private QueryDocumentViewModel? insertSource;

    public QueryEditorView()
    {
        InitializeComponent();
        RunButton.Click += (_, _) => ExecuteCurrent();
        // Tunnel so the shortcut is seen before the text area handles the key itself.
        Editor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        Editor.AddHandler(TextInputEvent, OnEditorTextInput, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            ApplyGrammar();
            if (insertSource is not null)
            {
                insertSource.InsertRequested -= OnInsertRequested;
            }

            insertSource = DataContext as QueryDocumentViewModel;
            if (insertSource is not null)
            {
                insertSource.InsertRequested += OnInsertRequested;
            }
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
        if (e.KeyModifiers == KeyModifiers.Alt && (e.PhysicalKey == PhysicalKey.X || e.Key == Key.X))
        {
            ExecuteCurrent();
            swallowNextTextInput = true;
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Control && (e.PhysicalKey == PhysicalKey.C || e.Key == Key.C)
            && Editor.SelectionLength == 0
            && DataContext is QueryDocumentViewModel { IsExecuting: true } document)
        {
            // Ctrl+C stops a running query, as in a terminal; with text selected it still copies.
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
