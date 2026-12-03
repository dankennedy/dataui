using Avalonia.Controls;
using DataUi.App.ViewModels;

namespace DataUi.App.Views;

/// <summary>The export dialog (Ctrl+E). Closes with true when the user exports.</summary>
public sealed partial class ExportWindow : Window
{
    public ExportWindow()
    {
        InitializeComponent();
        CancelButton.Click += (_, _) => Close(false);
        ExportButton.Click += (_, _) =>
        {
            if (DataContext is ExportDialogViewModel export && export.Accept())
            {
                Close(true);
            }
        };
        Opened += (_, _) => ExportButton.Focus();
    }
}
