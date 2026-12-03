# 0016: Custom drawn results grid

- **Status:** Accepted
- **Date:** 2026-12-02 (owner approved after the decision 0004 benchmark gate failed)
- **Supersedes:** 0004 (Avalonia DataGrid first)

## Decision

`ResultGrid` replaces `Avalonia.Controls.DataGrid`, and the package is removed. It is one
control that draws only the visible cells straight onto the drawing context:

- No control per row or cell. Values are read on demand from the columnar `ResultSet` (decision
  0015), so streamed rows below the viewport cost nothing in the UI.
- Text in the monospace code font is drawn as pre-mapped glyph runs, with no shaping
  (`MonospaceTextRenderer`). Text with characters the font lacks (CJK, emoji) falls back to
  shaped `FormattedText`, which handles font fallback.
- Frozen header row and row numbers; numbers right-aligned; nulls dimmed; long and multi-line
  values on one line with an ellipsis and `↵`.
- Columns auto-size from the header and the first 200 rows; drag a header edge to resize, and
  double-click it to fit the visible rows.
- Selection: click a cell, row number or header; Shift+click or drag to extend; the corner selects
  all. Keyboard: arrows, Page Up/Down, Home/End, Ctrl/Cmd to jump, Shift to extend, Ctrl/Cmd+A.
- Copy: Ctrl/Cmd+C copies tab-separated values, Ctrl/Cmd+Shift+C adds headers. Nulls copy as
  empty, and values holding tabs, line breaks or quotes are quoted. The context menu offers the
  same.

## Measurements

100,000 rows x 20 columns, headless Skia (CPU) at 1400x500, rendered without capturing frames:

| Measure | DataGrid (0004) | ResultGrid | Budget |
|---|---:|---:|---|
| Page down 40 rows + render, median | 15.4 ms | 5.4 ms | 16 ms |
| Page down, p95 | 38.0 ms | 12.6 ms | under 33 ms |
| Page down, max | 47.1 ms | 27.3 ms | under 33 ms |
| Stream a 500-row batch below the viewport | 20.6 ms | under 0.1 ms | |

An intermediate version shaped every cell with `FormattedText`: median 11.5 ms but p95 48.8 ms,
because about 1.7 MB allocated per page drove full garbage collections. That is why cells take the
glyph-run path.

## Consequences

- No column reordering, sorting, filtering or in-place editing yet; each is a feature to add to
  this control, not a setting.
- No screen-reader support yet: a drawn grid exposes nothing to UI Automation. Adding an
  automation peer is future work if needed.
- The headless measurement still sees about 480 KB allocated per page and some gen2 collections,
  partly the headless renderer itself. Real-window profiling would settle it.
