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

    public QueryEditorView()
    {
        InitializeComponent();
        RunButton.Click += (_, _) => ExecuteCurrent();
        // Tunnel so the shortcut is seen before the text area turns Enter into a new line.
        Editor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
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

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        var commandModifier = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers
            ?? KeyModifiers.Control;
        if (e.Key == Key.Enter && e.KeyModifiers == commandModifier)
        {
            ExecuteCurrent();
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
