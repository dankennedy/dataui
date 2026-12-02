using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using DataUi.App.ViewModels;

namespace DataUi.App.Views;

/// <summary>
/// Shows a streaming result. Columns are only known at run time, so they are built in code; each
/// cell reads its value straight from the columnar result (no binding), formatting only the cells
/// the grid has realised.
/// </summary>
public sealed partial class ResultsGridView : UserControl
{
    public static readonly StyledProperty<ResultTabViewModel?> ResultProperty =
        AvaloniaProperty.Register<ResultsGridView, ResultTabViewModel?>(nameof(Result));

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
            var ordinal = column.Ordinal;
            Grid.Columns.Add(new DataGridTemplateColumn
            {
                Header = column.Name,
                IsReadOnly = true,
                CellTemplate = new FuncDataTemplate<ResultRow>((_, _) => new ResultCell(ordinal), supportsRecycling: true),
            });
        }

        Grid.ItemsSource = result.Rows;
    }
}

/// <summary>A result cell: formats its row's value when the grid (re)assigns the row.</summary>
internal sealed class ResultCell : TextBlock
{
    private const int MaxDisplayLength = 1_000;
    private const int MaxBinaryBytes = 32;

    private readonly int ordinal;

    public ResultCell(int ordinal)
    {
        this.ordinal = ordinal;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        Margin = new Thickness(6, 0);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        var value = DataContext is ResultRow row ? row[ordinal] : null;
        Text = Format(value);
        Classes.Set("null", DataContext is ResultRow && value is null);
    }

    internal static string Format(object? value) => value switch
    {
        null => "<null>",
        string text => Truncate(text),
        byte[] bytes => FormatBinary(bytes),
        bool flag => flag ? "true" : "false",
        IFormattable formattable => formattable.ToString(null, CultureInfo.CurrentCulture),
        _ => Truncate(value.ToString() ?? string.Empty),
    };

    private static string Truncate(string text) =>
        text.Length <= MaxDisplayLength ? text : string.Concat(text.AsSpan(0, MaxDisplayLength), "…");

    private static string FormatBinary(byte[] bytes)
    {
        var hex = Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, MaxBinaryBytes));
        return bytes.Length > MaxBinaryBytes ? $"0x{hex}… ({bytes.Length:N0} bytes)" : $"0x{hex}";
    }
}
