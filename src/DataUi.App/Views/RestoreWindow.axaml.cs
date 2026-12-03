using Avalonia.Controls;
using DataUi.App.ViewModels;

namespace DataUi.App.Views;

/// <summary>The restore dialog. Closes with true when a restore succeeded; closing stops one that is running.</summary>
public sealed partial class RestoreWindow : Window
{
    public RestoreWindow()
    {
        InitializeComponent();
        CloseButton.Click += (_, _) => Close((DataContext as RestoreDialogViewModel)?.Succeeded == true);
        Closing += (_, _) => (DataContext as RestoreDialogViewModel)?.Stop();
    }
}
