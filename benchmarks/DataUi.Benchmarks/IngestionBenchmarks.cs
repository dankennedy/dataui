using BenchmarkDotNet.Attributes;
using DataUi.Core.Results;

namespace DataUi.Benchmarks;

/// <summary>
/// Reading a result from a provider into the app's result storage: the original one boxed
/// <c>object?[]</c> per row (baseline) against the columnar <see cref="ResultSet"/>.
/// </summary>
[MemoryDiagnoser]
public class IngestionBenchmarks
{
    private SyntheticResult source = null!;

    [Params(100_000)]
    public int Rows { get; set; }

    [GlobalSetup]
    public void Setup() => source = new SyntheticResult(Rows);

    [Benchmark(Baseline = true)]
    public int RowArrays() => RowArrayStore.Load(source).Count;

    [Benchmark]
    public int Columnar()
    {
        var result = new ResultSet(0, source.Columns);
        using var reader = source.CreateReader();
        while (reader.Read())
        {
            result.AppendRow(reader);
        }

        result.MarkComplete();
        return result.RowCount;
    }
}

/// <summary>The storage the app used before the columnar result: one boxed array per row.</summary>
public static class RowArrayStore
{
    public static List<object?[]> Load(SyntheticResult source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var rows = new List<object?[]>();
        using var reader = source.CreateReader();
        while (reader.Read())
        {
            var values = new object?[reader.FieldCount];
            reader.GetValues(values!);
            for (var ordinal = 0; ordinal < values.Length; ordinal++)
            {
                if (values[ordinal] is DBNull)
                {
                    values[ordinal] = null;
                }
            }

            rows.Add(values);
        }

        return rows;
    }
}
