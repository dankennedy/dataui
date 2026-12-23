# 001: Main window

- **Status:** Phase 0 implemented 2026-12-02; later elements proposed.
- **Reference:** the owner's DataGrip layout (Database Explorer left, console tabs right, Database
  Output below). The reference screenshot is deliberately not stored in the repo because it shows
  real server data.

## Layout

```
┌──────────────────────┬─┬─────────────────────────────────────────────────────────────┐
│ Database Explorer +⟳ │ │ console_1 × │ console_2 × │                              +  │
│ ▾ Examples           │ │ ▶ ■ [Tx: Auto] [Database ▾] [Schema ▾]           (later)    │
│   ▾ Sample conn 1/3  │ ├─────────────────────────────────────────────────────────────┤
│     ▾ SampleDb       │ │ 1  select * from dbo.Orders where OrderId = 42;             │
│       ▾ dbo  2       │ │ 2                                                           │
│         ▸ Orders     │ │                      (AvaloniaEdit, TextMate SQL)           │
│           Customers  │ │                                                             │
│                      │ ├═════════════════════ row splitter ══════════════════════════┤
│                      │ │ Messages │ Results (later: Result 1, Result 2 ... per set)  │
│                      │ │    │ id │ session_id │ login_name │ ...                     │
│                      │ │  1 │ 1  │ 50         │ ...        │                         │
│                      │ │  2 │ 2  │ 51         │ ...        │   (virtualised grid)    │
├──────────────────────┴─┴─────────────────────────────────────────────────────────────┤
│ status: connection · database · last run timings                                     │
└──────────────────────────────────────────────────────────────────────────────────────┘
          ↑ column splitter
```

## Behaviour (phase 0, implemented)

- Explorer and work area are separated by a column splitter (explorer starts at 320 px); the
  editor and output are separated by a row splitter (3:2).
- Console tabs: `+` adds a console; `×` closes one; closing the last opens a fresh one.
- Each console owns its own messages and result; the output panel shows the selected console's.
- Run: toolbar ▶ or Alt+X (Option+X on macOS) runs the highlighted text, else the whole console
  (Ctrl+Enter until 2026-12-02; decision 0012).
- On success the output switches to Results; Messages logs each run with a timestamp and timing.
- Results: row numbers in the row header, monospace cells, `<null>` for nulls, resizable and
  reorderable columns, extended selection.
- Light and dark themes follow the OS; the editor's highlighting theme follows.

## Phase 1 (implemented 2026-12-02)

- Explorer: optional nested folders (`Azure/Prod`), then connections; databases, schemas (SQL
  Server), tables/views/routines and columns load on expand from the local cache, or from the
  server the first time. Badges show counts; tooltips show when the cache was loaded. Errors
  appear as a node in place. Toolbar and context menu: new, edit, delete, refresh (from the
  server), open console. Double-click on a database or anything below it opens a console there.
- Connection dialog: name, folder (suggests existing ones), platform, authentication, host and
  port (filled with the platform default), default database, username, login hint or Entra
  database user, password with "save in OS secure store",
  tenant ID, encryption options, SQLite file with Browse; Test connection; Save.
- Console toolbar: run, cancel, connection picker, database picker, row limit (500 by default,
  up to All rows). The tab header shows the connection.
- Output: Messages plus one tab per result set. Results stream in: the first result tab is selected
  as soon as its columns are known and rows appear while the query runs. Headers read
  `Result 1 (1,500…)` while fetching, `(500+)` when the limit cut it short. Errors in red, warnings
  in amber.
- Code font: bundled Fira Code in the editor, result cells and messages.

## Results grid (implemented 2026-12-02, decision 0016)

- Frozen header row and row numbers; scroll bars always shown; mouse wheel scrolls 3 rows, with
  Shift held it scrolls sideways.
- Numbers right-aligned; `<null>` dimmed; one line per value (`↵` marks line breaks, `…` marks
  trimmed text).
- Columns fit the header and the first 200 rows (max 480 px). Drag a header edge to resize, and
  double-click the edge to fit the visible rows.
- Selection: click a cell, row number or column header; Shift+click or drag extends; the corner
  selects all. Keys: arrows, Page Up/Down, Home/End; Ctrl/Cmd jumps to the edge; Shift extends;
  Ctrl/Cmd+A selects all.
- Ctrl/Cmd+C copies tab-separated text; Ctrl/Cmd+Shift+C includes headers. The right-click menu
  has Copy, Copy with headers and Select all.
- Not yet: column reorder, sort, filter, value viewer, export.

## Explorer folders and filter (implemented 2026-12-04)

- Under each schema (or a database without schemas), objects sit in folders by kind: Tables,
  Views, Procedures, Functions (scalar) and Table functions. Each folder shows a count, and each
  kind has its own icon. Empty kinds get no folder; a lone folder opens by itself.
- A filter box above the tree shows only objects whose name contains the text; with a dot it
  also matches `schema.name`. Only cached schemas are searched, so filtering never connects.
  Containers with matches open and show "N of M". Folders with more than 300 matches in total
  stay shut. Esc or × clears the filter and restores which nodes were open.

## Execution plans (implemented 2026-12-04, decision 0020)

- The console toolbar's plan button offers Estimated plan (Ctrl+L) and Actual plan
  (Ctrl+Shift+L, runs the SQL; asks first if it changes data). Neither is offered where the
  platform has no plans; SQLite has no actual plans.
- The Plan output tab shows:
  - a summary;
  - Copy for AI, Save for AI…, Save plan… and Copy plan;
  - findings, most severe first, where choosing one selects its operator;
  - the operator table, indented by depth: cost share with a bar, estimated rows, actual rows,
    executions and time. Costly or warned operators are bold, and warned ones carry ⚠;
  - a details pane for the selected operator.
- Set as baseline / Clear baseline (decision 0021). With a baseline from any console, other Plan
  tabs show a comparison above the findings:
  - the verdict, in green when better and red when worse, and which plan it is against;
  - figures as Baseline, This plan and Change;
  - table access changes, and findings resolved or new.

  Copy comparison for AI copies the comparison with both plans.

## Proposed next

- Transaction mode on the console toolbar; schema picker for SQL Server.
- Closable result tabs.
- Inline "605 ms" execution marker in the editor gutter for the statement that ran (as DataGrip).
- Explorer: per-connection colour, production marker.
- Remember splitter positions and open consoles across restarts.

## Object details (implemented 2026-12-23)

- A table in the explorer opens to Indexes, Keys (primary, unique, foreign) and Constraints (check,
  default, exclusion) folders, then its columns. Tables show empty folders and tabs with a 0, so
  "has none" is visible (except SQLite constraints, which it does not report). The badge gives the
  type and columns; the tooltip adds referenced columns, included columns, filter or expression.
- Alt+F1 describes the highlighted name, or the name at the caret, modelled on `sp_help` and
  `sp_helptext`. Tables open Columns, Indexes, Keys, Constraints and Referenced by tabs; routines
  open a read-only Definition tab; views open Columns and Definition.
- Details are read live on a separate connection. The cached schema only resolves the name, and is
  re-read once when it does not know it.
