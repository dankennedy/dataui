using Avalonia.Controls;
using Avalonia.Input;
using DataUi.App.ViewModels;

namespace DataUi.App.Views;

/// <summary>The query history search (Ctrl+H). Closes with the chosen SQL, or null.</summary>
public sealed partial class HistoryWindow : Window
{
    public HistoryWindow()
    {
        InitializeComponent();
        CancelButton.Click += (_, _) => Close(null);
        InsertButton.Click += (_, _) => Choose();
        ResultsList.DoubleTapped += (_, _) => Choose();
        Opened += (_, _) => SearchBox.Focus();

        // Up and Down move through the results without leaving the search box.
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up && DataContext is HistorySearchViewModel { Items.Count: > 0 } search)
            {
                var index = search.SelectedItem is null ? -1 : search.Items.IndexOf(search.SelectedItem);
                index = Math.Clamp(index + (e.Key == Key.Down ? 1 : -1), 0, search.Items.Count - 1);
                search.SelectedItem = search.Items[index];
                ResultsList.ScrollIntoView(index);
                e.Handled = true;
            }
        };
    }

    private void Choose()
    {
        if (DataContext is HistorySearchViewModel { SelectedItem: { } item })
        {
            Close(item.Sql);
        }
    }
}
