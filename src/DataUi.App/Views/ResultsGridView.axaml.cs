using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using DataUi.Core.Results;

namespace DataUi.App.Views;

/// <summary>
/// Shows a <see cref="ResultSet"/>. Columns are only known at run time, so they are rebuilt in
/// code whenever the result changes; each binds to an index of the row's value array.
/// </summary>
public sealed partial class ResultsGridView : UserControl
{
    public static readonly StyledProperty<ResultSet?> ResultProperty =
        AvaloniaProperty.Register<ResultsGridView, ResultSet?>(nameof(Result));

    private const string NullDisplayText = "<null>";

    public ResultsGridView()
    {
        InitializeComponent();
        Grid.LoadingRow += (_, e) => e.Row.Header = (e.Row.Index + 1).ToString(CultureInfo.CurrentCulture);
    }

    public ResultSet? Result
    {
        get => GetValue(ResultProperty);
        set => SetValue(ResultProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ResultProperty)
        {
            ShowResult(change.GetNewValue<ResultSet?>());
        }
    }

    private void ShowResult(ResultSet? result)
    {
        Grid.ItemsSource = null;
        Grid.Columns.Clear();
        EmptyText.IsVisible = result is null;
        if (result is null)
        {
            return;
        }

        foreach (var column in result.Columns)
        {
            Grid.Columns.Add(new DataGridTextColumn
            {
                Header = column.Name,
                Binding = new ReflectionBinding($"[{column.Ordinal}]")
                {
                    Mode = BindingMode.OneTime,
                    TargetNullValue = NullDisplayText,
                },
            });
        }

        Grid.ItemsSource = result.Rows;
    }
}
