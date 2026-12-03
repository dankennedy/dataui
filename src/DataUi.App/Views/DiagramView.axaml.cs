using Avalonia.Controls;
using Avalonia.Input;
using DataUi.App.ViewModels;

namespace DataUi.App.Views;

/// <summary>The relationship diagram tab: table search, display options and the canvas.</summary>
public sealed partial class DiagramView : UserControl
{
    public DiagramView()
    {
        InitializeComponent();
        ZoomInButton.Click += (_, _) => Canvas.ZoomIn();
        ZoomOutButton.Click += (_, _) => Canvas.ZoomOut();
        ZoomResetButton.Click += (_, _) => Canvas.ResetZoom();
        Canvas.ZoomChanged += (_, _) => ZoomText.Text = Canvas.Zoom.ToString("P0", System.Globalization.CultureInfo.CurrentCulture);

        // Choosing a suggestion, or pressing Enter on a typed name, adds the table and clears the box.
        TableSearch.SelectionChanged += (_, _) =>
        {
            if (TableSearch.SelectedItem is string name)
            {
                Add(name);
            }
        };
        TableSearch.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Add(TableSearch.Text);
                e.Handled = true;
            }
        };
    }

    private void Add(string? name)
    {
        if (DataContext is DiagramDocumentViewModel diagram && diagram.AddTable(name))
        {
            TableSearch.Text = string.Empty;
            TableSearch.SelectedItem = null;
        }
    }
}
