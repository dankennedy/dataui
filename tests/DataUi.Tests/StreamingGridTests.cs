using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using AwesomeAssertions;
using DataUi.App.ViewModels;
using DataUi.App.Views;
using DataUi.Core.Results;

namespace DataUi.Tests;

public sealed class StreamingGridTests
{
    [AvaloniaFact]
    public void Grid_shows_rows_appended_in_batches_while_the_result_streams()
    {
        var result = new ResultSet(0, [new ResultColumn(0, "id", "int", typeof(int)), new ResultColumn(1, "name", "text", typeof(string))]);
        var tab = new ResultTabViewModel(result);
        var view = new ResultsGridView { Result = tab };
        var window = new Window { Content = view, Width = 800, Height = 600 };
        window.Show();
        var grid = (DataGrid)view.FindControl<DataGrid>("Grid")!;

        for (var batch = 0; batch < 20; batch++)
        {
            foreach (var i in Enumerable.Range(batch * 500, 500))
            {
                result.AppendRow(i, $"row {i}");
            }

            result.Publish();
            tab.Sync();
            Dispatcher.UIThread.RunJobs();
            tab.Header.Should().EndWith("…)");
        }

        result.MarkComplete();
        tab.Sync();
        Dispatcher.UIThread.RunJobs();

        tab.Rows.Count.Should().Be(10_000);
        grid.CollectionView.Cast<object>().Count().Should().Be(10_000);
        grid.ScrollIntoView(tab.Rows[tab.Rows.Count - 1], null);
        Dispatcher.UIThread.RunJobs();
        tab.Header.Should().Be("Result 1 (10,000)");
        window.Close();
    }
}
