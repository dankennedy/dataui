using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DataUi.App.ViewModels;

namespace DataUi.App.Views;

public sealed partial class ConnectionEditorWindow : Window
{
    public ConnectionEditorWindow()
    {
        InitializeComponent();
        BrowseButton.Click += OnBrowseClick;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is ConnectionEditorViewModel editor)
        {
            editor.CloseRequested = saved => Close(saved);
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        NameBox.Focus();
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ConnectionEditorViewModel editor)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose SQLite database",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("SQLite databases") { Patterns = ["*.db", "*.sqlite", "*.sqlite3", "*.db3"] },
                FilePickerFileTypes.All,
            ],
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            editor.FilePath = path;
        }
    }
}
