using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using DataUi.App.ViewModels;
using DataUi.App.Views;

namespace DataUi.Benchmarks;

/// <summary>
/// The results grid under load, rendered headlessly with Skia on the CPU: time to first frame,
/// streaming (append a batch, render), and paging down through the result. Absolute numbers are
/// pessimistic next to GPU rendering in the real window; use them to compare grid changes.
/// </summary>
public static class GridMeasurement
{
    private const int StreamBatch = 500;
    private const int PageRows = 40;
    private const int PageSteps = 200;

    public static void Run(int rows)
    {
        AppBuilder.Configure<DataUi.App.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();

        var source = new SyntheticResult(rows);
        var result = MemoryMeasurement.LoadColumnar(source);
        var tab = new ResultTabViewModel(new Core.Results.ResultSet(0, source.Columns));
        Console.WriteLine($"Results grid, {rows:N0} rows x {source.Columns.Length} columns, headless Skia at 1400x500");
        Console.WriteLine();

        // Streaming: copy published rows into the tab's result in batches, as the reader thread does.
        var streamed = tab.Result;
        var view = new ResultsGridView { Result = tab };
        var window = new Window { Content = view, Width = 1400, Height = 500 };
        var first = Stopwatch.StartNew();
        window.Show();
        Render(window);
        var firstFrame = first.Elapsed;

        var streamTimes = new List<double>();
        using (var reader = source.CreateReader())
        {
            while (reader.Read())
            {
                streamed.AppendRow(reader);
                if (streamed.WrittenCount % StreamBatch == 0)
                {
                    streamed.Publish();
                    streamTimes.Add(Time(() => { tab.Sync(); Render(window); }));
                }
            }
        }

        streamed.MarkComplete();
        tab.Sync();
        Render(window);

        var grid = view.FindControl<ResultGrid>("Grid")!;
        var pageTimes = new List<double>();
        var layoutTimes = new List<double>();
        var gen0 = GC.CollectionCount(0);
        var gen1 = GC.CollectionCount(1);
        var gen2 = GC.CollectionCount(2);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var step = 1; step <= PageSteps; step++)
        {
            var target = Math.Min(step * PageRows, tab.RowCount - 1);
            var layout = Time(() => { grid.ScrollToRow(target); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); });
            var render = Time(() => Render(window));
            layoutTimes.Add(layout);
            pageTimes.Add(layout + render);
        }

        var pagingCollections = string.Create(CultureInfo.InvariantCulture, $"gen0 {GC.CollectionCount(0) - gen0}, gen1 {GC.CollectionCount(1) - gen1}, gen2 {GC.CollectionCount(2) - gen2}");
        var pagingAllocated = (GC.GetAllocatedBytesForCurrentThread() - allocated) / (double)PageSteps / 1024;
        var jumpToEnd = Time(() => { grid.ScrollToRow(tab.RowCount - 1); Render(window); });

        Console.WriteLine("| Measure | Value |");
        Console.WriteLine("|---|---:|");
        Line("First frame (empty result, grid built)", $"{firstFrame.TotalMilliseconds:N0} ms");
        Line($"Stream: refresh + render per {StreamBatch}-row batch, median", $"{Percentile(streamTimes, 0.5):N1} ms");
        Line($"Stream: per batch, p95", $"{Percentile(streamTimes, 0.95):N1} ms");
        Line($"Page down {PageRows} rows + render, median", $"{Percentile(pageTimes, 0.5):N1} ms");
        Line("Page down, p95", $"{Percentile(pageTimes, 0.95):N1} ms");
        Line("Page down, layout only, median", $"{Percentile(layoutTimes, 0.5):N1} ms");
        Line("Page down, layout only, p95", $"{Percentile(layoutTimes, 0.95):N1} ms");
        Line("Page down, max", $"{pageTimes.Max():N1} ms");
        Line("Paging: garbage collections", pagingCollections);
        Line("Paging: allocated per page", $"{pagingAllocated:N0} KB");
        Line("Jump to last row + render", $"{jumpToEnd:N1} ms");
        GC.KeepAlive(result);
        window.Close();
    }

    // Ticks the renderer so the frame is drawn, without capturing it: a capture allocates a
    // full-window bitmap on the large object heap every frame, which the real app never does and
    // which would show up here as full garbage collections.
    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        GC.KeepAlive(window);
    }

    private static double Time(Action action)
    {
        var stopwatch = Stopwatch.StartNew();
        action();
        return stopwatch.Elapsed.TotalMilliseconds;
    }

    private static double Percentile(List<double> values, double percentile)
    {
        var sorted = values.Order().ToArray();
        return sorted[(int)Math.Min(sorted.Length - 1, Math.Round(percentile * (sorted.Length - 1)))];
    }

    private static void Line(string measure, string value) =>
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {measure} | {value} |"));
}
