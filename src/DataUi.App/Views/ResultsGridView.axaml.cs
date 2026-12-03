using Avalonia;
using Avalonia.Controls;
using DataUi.App.ViewModels;

namespace DataUi.App.Views;

/// <summary>A result tab's content: the <see cref="ResultGrid"/>, or a hint when there is no result.</summary>
public sealed partial class ResultsGridView : UserControl
{
    public static readonly StyledProperty<ResultTabViewModel?> ResultProperty =
        AvaloniaProperty.Register<ResultsGridView, ResultTabViewModel?>(nameof(Result));

    public ResultsGridView() => InitializeComponent();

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
            var result = change.GetNewValue<ResultTabViewModel?>();
            Grid.Source = result;
            EmptyText.IsVisible = result is null;
        }
    }
}
