using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using AvaloniaEdit.TextMate;
using DataUi.App.ViewModels;
using TextMateSharp.Grammars;

namespace DataUi.App.Views;

public sealed partial class QueryEditorView : UserControl
{
    private TextMate.Installation? textMate;
    private RegistryOptions? registryOptions;
    private bool swallowNextTextInput;

    public QueryEditorView()
    {
        InitializeComponent();
        RunButton.Click += (_, _) => ExecuteCurrent();
        // Tunnel so the shortcut is seen before the text area handles the key itself.
        Editor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        Editor.AddHandler(TextInputEvent, OnEditorTextInput, RoutingStrategies.Tunnel);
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
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e) => ApplyHighlightingTheme();

    private void ApplyHighlightingTheme()
    {
        var themeName = ActualThemeVariant == ThemeVariant.Dark ? ThemeName.DarkPlus : ThemeName.LightPlus;
        if (textMate is null || registryOptions is null)
        {
            registryOptions = new RegistryOptions(themeName);
            textMate = Editor.InstallTextMate(registryOptions);
            textMate.SetGrammar(registryOptions.GetScopeByLanguageId(registryOptions.GetLanguageByExtension(".sql").Id));
        }
        else
        {
            textMate.SetTheme(registryOptions.LoadTheme(themeName));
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
    }

    // On macOS Option+X also produces a character ("≈"); keep it out of the editor.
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
