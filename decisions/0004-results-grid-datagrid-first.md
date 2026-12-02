# 0004: Results grid: DataGrid first, benchmark gate

- **Status:** Accepted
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

## Consequences

The grid sits behind `ResultsGridView` so a replacement does not touch the rest of the UI.
