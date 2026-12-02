using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using DataUi.App.ViewModels;

namespace DataUi.App.Views;

/// <summary>
/// Shows a streaming result. Columns are only known at run time, so they are built in code when
/// the result changes; each binds to an index of the row's value array. Rows keep arriving
/// through <see cref="ResultTabViewModel.Rows"/> while the query runs.
/// </summary>
public sealed partial class ResultsGridView : UserControl
{
    public static readonly StyledProperty<ResultTabViewModel?> ResultProperty =
        AvaloniaProperty.Register<ResultsGridView, ResultTabViewModel?>(nameof(Result));

    private const string NullDisplayText = "<null>";

    public ResultsGridView()
    {
        InitializeComponent();
        Grid.LoadingRow += (_, e) => e.Row.Header = (e.Row.Index + 1).ToString(CultureInfo.CurrentCulture);
    }

    public ResultTabViewModel? Result
    {
        get => GetValue(ResultProperty);
        set => SetValue(ResultProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ResultProperty)
        {
            ShowResult(change.GetNewValue<ResultTabViewModel?>());
        }
    }

    private void ShowResult(ResultTabViewModel? result)
    {
        Grid.ItemsSource = null;
        Grid.Columns.Clear();
        EmptyText.IsVisible = result is null;
        if (result is null)
        {
            return;
        }

        foreach (var column in result.Result.Columns)
        {
            Grid.Columns.Add(new DataGridTextColumn
            {
                Header = column.Name,
                // Reflection binding: the row shape is only known at run time.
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
