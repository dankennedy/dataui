using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using DataUi.App.ViewModels;
using DataUi.App.Views;
using DataUi.Core.Results;

namespace DataUi.Tests;

public sealed class StreamingGridTests
{
    private const double RowHeight = 22;

    [AvaloniaFact]
    public void Grid_shows_rows_appended_in_batches_while_the_result_streams()
    {
        var (window, grid, tab) = ShowGrid(rows: 0);
        var result = tab.Result;

        for (var batch = 0; batch < 20; batch++)
        {
            foreach (var i in Enumerable.Range(batch * 500, 500))
            {
                result.AppendRow(i, $"row {i}", i % 3 == 0 ? null : i * 0.5m);
            }

            result.Publish();
            tab.Sync();
            Dispatcher.UIThread.RunJobs();
            tab.Header.Should().EndWith("…)");
        }

        result.MarkComplete();
        tab.Sync();
        Dispatcher.UIThread.RunJobs();

        grid.RowCount.Should().Be(10_000);
        tab.Header.Should().Be("Result 1 (10,000)");
        grid.ScrollToRow(9_999);
        Dispatcher.UIThread.RunJobs();
        grid.FirstVisibleRow.Should().BeGreaterThan(9_900);
        window.Close();
    }

    [AvaloniaFact]
    public void Shift_click_selects_a_range_and_copies_it_as_tab_separated_text()
    {
        var (window, grid, _) = ShowGrid(rows: 50);

        window.MouseDown(CellPoint(grid, row: 2, column: 0), MouseButton.Left);
        window.MouseUp(CellPoint(grid, row: 2, column: 0), MouseButton.Left);
        window.MouseDown(CellPoint(grid, row: 4, column: 1), MouseButton.Left, RawInputModifiers.Shift);
        window.MouseUp(CellPoint(grid, row: 4, column: 1), MouseButton.Left, RawInputModifiers.Shift);

        grid.GetSelectionText(includeHeaders: true).Should().Be(string.Join(Environment.NewLine,
            "id\tname",
            "2\trow 2",
            "3\trow 3",
            "4\trow 4"));
        window.Close();
    }

    [AvaloniaFact]
    public void Copy_quotes_values_with_tabs_or_line_breaks_and_leaves_nulls_empty()
    {
        var (window, grid, tab) = ShowGrid(rows: 0);
        tab.Result.AppendRow(1, "line one\nline two", null);
        tab.Result.MarkComplete();
        tab.Sync();
        Dispatcher.UIThread.RunJobs();

        grid.SelectAll();

        grid.GetSelectionText(includeHeaders: false).Should().Be("1\t\"line one\nline two\"\t");
        window.Close();
    }

    [AvaloniaFact]
    public void Keyboard_moves_the_active_cell_and_extends_with_shift()
    {
        var (window, grid, _) = ShowGrid(rows: 100);
        grid.Focus();
        grid.Select(0, 0, 0, 0);

        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Shift);

        grid.GetSelectionText(includeHeaders: false).Should().Be($"1\trow 1{Environment.NewLine}2\trow 2");

        window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.Control);
        grid.GetSelectionText(includeHeaders: false).Should().Be("49.5");
        grid.FirstVisibleRow.Should().BeGreaterThan(0, "the active cell is scrolled into view");
        window.Close();
    }

    [AvaloniaFact]
    public void Dragging_a_header_edge_resizes_the_column()
    {
        var (window, grid, _) = ShowGrid(rows: 10);
        var before = grid.GetColumnWidth(0);
        var edge = new Point(RowHeaderWidth(grid) + before, RowHeight / 2);

        window.MouseDown(edge, MouseButton.Left);
        window.MouseMove(edge + new Point(60, 0));
        window.MouseUp(edge + new Point(60, 0), MouseButton.Left);

        grid.GetColumnWidth(0).Should().BeApproximately(before + 60, 0.5);
        window.Close();
    }

    [AvaloniaFact]
    public void Text_the_code_font_cannot_draw_is_still_rendered()
    {
        var (window, grid, tab) = ShowGrid(rows: 0);
        tab.Result.AppendRow(1, "東京 🚕 Zürich", 1.5m);
        tab.Result.MarkComplete();
        tab.Sync();

        using var frame = window.CaptureRenderedFrame();

        frame.Should().NotBeNull();
        grid.RowCount.Should().Be(1);
        window.Close();
    }

    private static (Window Window, ResultGrid Grid, ResultTabViewModel Tab) ShowGrid(int rows)
    {
        var result = new ResultSet(0,
        [
            new ResultColumn(0, "id", "int", typeof(int)),
            new ResultColumn(1, "name", "text", typeof(string)),
            new ResultColumn(2, "amount", "decimal", typeof(decimal)),
        ]);
        for (var i = 0; i < rows; i++)
        {
            result.AppendRow(i, $"row {i}", i * 0.5m);
        }

        if (rows > 0)
        {
            result.MarkComplete();
        }

        var tab = new ResultTabViewModel(result);
        tab.Sync();
        var view = new ResultsGridView { Result = tab };
        var window = new Window { Content = view, Width = 800, Height = 400 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, view.FindControl<ResultGrid>("Grid")!, tab);
    }

    // The horizontal scroll bar starts where the cells start, right of the row numbers.
    private static double RowHeaderWidth(ResultGrid grid) =>
        grid.GetVisualChildren().OfType<ScrollBar>().Single(bar => bar.Orientation == Orientation.Horizontal).Bounds.Left;

    private static Point CellPoint(ResultGrid grid, int row, int column)
    {
        var x = RowHeaderWidth(grid);
        for (var index = 0; index < column; index++)
        {
            x += grid.GetColumnWidth(index);
        }

        return new Point(x + 4, RowHeight + (row * RowHeight) + (RowHeight / 2));
    }
}
