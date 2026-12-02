using BenchmarkDotNet.Running;
using DataUi.Benchmarks;

// dotnet run -c Release --project benchmarks/DataUi.Benchmarks -- memory [rows]
// dotnet run -c Release --project benchmarks/DataUi.Benchmarks -- grid [rows]
// dotnet run -c Release --project benchmarks/DataUi.Benchmarks -- --filter "*Ingestion*"
switch (args.FirstOrDefault())
{
    case "memory":
        MemoryMeasurement.Run(RowsArgument(args));
        break;
    case "grid":
        GridMeasurement.Run(RowsArgument(args));
        break;
    default:
        BenchmarkSwitcher.FromAssembly(typeof(IngestionBenchmarks).Assembly).Run(args);
        break;
}

static int RowsArgument(string[] args) =>
    args.Length > 1 && int.TryParse(args[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var rows) ? rows : 100_000;
