using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using AvaloniaEdit.TextMate;
using DataUi.App.ViewModels;
using DataUi.App.Views.Highlighting;
using TextMateSharp.Grammars;

namespace DataUi.App.Views;

/// <summary>A definition tab's content: read-only source, highlighted in its connection's dialect.</summary>
public sealed partial class DefinitionView : UserControl
{
    private TextMate.Installation? textMate;

    public DefinitionView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => ApplyGrammar();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeVariantChanged;
        Install();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeVariantChanged;
        textMate?.Dispose();
        textMate = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e) => Install();

    private void Install()
    {
        textMate?.Dispose();
        textMate = Viewer.InstallTextMate(new SqlRegistryOptions(ActualThemeVariant == ThemeVariant.Dark ? ThemeName.DarkPlus : ThemeName.LightPlus));
        ApplyGrammar();
    }

    private void ApplyGrammar()
    {
        if (DataContext is DefinitionTabViewModel tab)
        {
            textMate?.SetGrammar(SqlGrammars.ScopeFor(tab.Platform));
        }
    }
}
