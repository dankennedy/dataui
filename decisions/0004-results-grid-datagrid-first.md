# 0004: Results grid: DataGrid first, benchmark gate

- **Status:** Superseded by [0016](./0016-custom-results-grid.md) on 2026-12-02
- **Date:** 2026-12-02

## Context

Performance is a primary feature and the results grid is the largest performance risk.
Avalonia's free options are `Avalonia.Controls.DataGrid` (MIT) and a custom control.
`TreeDataGrid` requires a paid Avalonia Accelerate licence from 11.2 onwards and is excluded.

## Decision

Use `Avalonia.Controls.DataGrid` (read-only, virtualised, columns built at run time and bound to
row-array indexes) for phases 0 and 1. In phase 1, benchmark it against the performance budget
in plan 001 §6. If it misses, replace it with a custom virtualised grid that draws visible cells
directly.

## Benchmark gate result (2026-12-02)

`dotnet run -c Release --project benchmarks/DataUi.Benchmarks -- grid`, 100,000 rows x 20
columns, headless Skia (CPU) at 1400x500:

| Measure | Result | Budget (plan 001 §6) |
|---|---:|---|
| Page down 40 rows + render, median | 15.4 ms | 16 ms frame |
| Page down, p95 | 38.0 ms | no frame over 33 ms: **missed** |
| Of which layout (DataGrid realising rows and cells), median / p95 | 11.6 / 37.5 ms | |
| Stream a 500-row batch into the grid + render, median / p95 | 20.6 / 40.3 ms | |

About 75% of the time is the DataGrid creating and laying out row and cell controls, not drawing,
so a faster GPU would not fix it. The fallback this decision names, a custom grid that draws only
the visible cells, is now justified; it awaits the owner's go-ahead.

## Consequences

The grid sits behind `ResultsGridView` so a replacement does not touch the rest of the UI.
