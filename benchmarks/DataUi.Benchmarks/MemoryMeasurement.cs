using System.Globalization;
using DataUi.Core.Results;

namespace DataUi.Benchmarks;

/// <summary>
/// Retained managed memory for one loaded result (what stays on the heap while a result tab is
/// open), for the original row arrays and the columnar result. The grid adds nothing per row: it
/// reads values on demand.
/// </summary>
public static class MemoryMeasurement
{
    public static void Run(int rows)
    {
        var source = new SyntheticResult(rows);
        Console.WriteLine($"Retained memory, {rows:N0} rows x {source.Columns.Length} columns (managed heap after full GC)");
        Console.WriteLine();
        Console.WriteLine("| Storage | Retained | Bytes per row |");
        Console.WriteLine("|---|---:|---:|");
        Report("Row arrays (before)", rows, () => RowArrayStore.Load(source));
        Report("Columnar", rows, () => LoadColumnar(source));
    }

    internal static ResultSet LoadColumnar(SyntheticResult source)
    {
        var result = new ResultSet(0, source.Columns);
        using var reader = source.CreateReader();
        while (reader.Read())
        {
            result.AppendRow(reader);
        }

        result.MarkComplete();
        return result;
    }

    private static void Report(string name, int rows, Func<object> load)
    {
        var retained = Retained(load);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"| {name} | {retained / 1024.0 / 1024.0:N1} MB | {retained / (double)rows:N0} |"));
    }

    private static long Retained(Func<object> load)
    {
        Collect();
        var before = GC.GetTotalMemory(forceFullCollection: true);
        var loaded = load();
        Collect();
        var after = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(loaded);
        return after - before;
    }

    private static void Collect()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
    }
}
