# Open questions

Questions for the owner. **Blocks** says when an answer is needed: *now* (before the next step),
or the phase it gates. Each has a recommended default; work proceeds on the default when a
question is not blocking and says so. Answered questions move to the Answered section with the
date, and any resulting decision goes in `decisions/`.

## Repository and workflow

| # | Question | Blocks | Recommended default |
|---|---|---|---|
| Q-01 | May documentation-only commits go straight to `main`, with code via branch + PR? | now | Yes |
| Q-02 | GitHub repository visibility: private or public? | now (repo creation) | Private |
| Q-03 | Open-source licence, if public (MIT, Apache-2.0, none)? | publishing | None while private |
| Q-04 | Commit author identity for this personal repo: which name and email? (The machine's global git identity is the work one.) | first commit push | Personal identity set in the repo's local git config |
| Q-05 | CI: GitHub Actions building and testing on Windows, macOS and Linux on each PR? | phase 1 | Yes, all three OSes |
| Q-06 | Product name: keep "DataUi" (namespace `DataUi.*`, executable `DataUi`)? | packaging | Keep for now; renaming early is cheap |

## Scope and audience

| # | Question | Blocks | Recommended default |
|---|---|---|---|
| Q-10 | Just you, or will others (for example colleagues) use it? Affects installers, signing, docs and support effort. | phase 4 | Just you, built so others could use it |
| Q-11 | Minimum OS versions: Windows 10+, macOS 13+, which Linux distributions/desktops (X11, Wayland)? | phase 4 | Win 10 22H2+, macOS 13+, Ubuntu 24.04 / Fedora current |
| Q-13 | Any further platforms expected later (Oracle, ClickHouse, Cosmos DB SQL, DuckDB)? Influences how general the abstractions must be. | phase 1 | None planned; design for relational ADO.NET engines |
| Q-15 | PostgreSQL was in the original brief but not in the phase 1 list (2026-12-02). Still wanted later, or dropped? | phase 2 | Keep as a later platform |
| Q-16 | Entra modes for MySQL (Azure Database for MySQL), or username/password only for good? | phase 2 | Password only |
| Q-14 | Is editing data in the grid ever wanted, or is the tool read/query-only? | phase 4 | Query-only; writes via SQL |

## Connections, auth and security

| # | Question | Blocks | Recommended default |
|---|---|---|---|
| Q-22 | Several Entra accounts or tenants at once (for example personal and work), chosen per connection? | phase 1 | Yes, account and tenant stored per connection |
| Q-23 | SSH tunnels or bastion hosts needed? | phase 5 | Not needed |
| Q-24 | "Production" safety: coloured consoles, confirm before `UPDATE`/`DELETE` without `WHERE`, read-only connections? Which of these? | phase 4 | Colour + read-only flag; confirmation optional per connection |
| Q-26 | Should connection profiles sync between your machines (for example through a file in a synced folder or this repo-like store)? | phase 4 | Local only; export/import file |
| Q-27 | Azure SQL failover groups / read-only replicas: need `ApplicationIntent=ReadOnly` and multi-subnet options in the UI? | phase 2 | Yes, as advanced options |

## Query execution

| # | Question | Blocks | Recommended default |
|---|---|---|---|
| Q-39 | Should "All rows" stream rows into the grid as they arrive (needs incremental grid work), or is showing them when the fetch finishes acceptable? | phase 2 | Stream; today they appear at the end |
| Q-30 | Run with no selection: statement under the caret (DataGrip) or whole console? | phase 2 | Statement under caret; Shift+Ctrl+Enter runs all |
| Q-34 | Transaction modes: auto-commit only at first, or manual commit/rollback early? | phase 2 | Auto-commit first, manual in phase 4 |
| Q-36 | Execution plans (SQL Server showplan, Postgres `EXPLAIN`)? | phase 5 | Text output only, no graphical plan |
| Q-37 | Parameters / variables in consoles (DataGrip-style `?` or `:name` prompts)? | phase 4 | Not needed |
| Q-38 | Results: one tab per result set (DataGrip) or stacked grids in one tab (SSMS)? | phase 2 | One tab per result set |

## UI

| # | Question | Blocks | Recommended default |
|---|---|---|---|
| Q-40 | Restore open consoles and their text after a restart, and save consoles as `.sql` files on disk? | phase 4 | Restore automatically; explicit Save As for files |
| Q-41 | Keyboard map: mirror DataGrip's defaults where possible? | phase 2 | Yes |
| Q-42 | Explorer depth: down to columns, keys, indexes, triggers, routines? | phase 2 | Tables, views, routines, columns, keys, indexes |
| Q-43 | Fixed theme or follow the OS light/dark setting (current behaviour)? | none | Follow the OS |
| Q-44 | Should the explorer be a dockable/hideable tool window, or fixed panes are fine? | phase 4 | Fixed, collapsible |

## Performance, packaging and updates

| # | Question | Blocks | Recommended default |
|---|---|---|---|
| Q-50 | Confirm the performance budget in plan 001 §6, or adjust the numbers. | phase 1 | As written |
| Q-51 | Is Native AOT a goal (smaller, faster start) if it costs SqlClient feature work, or is ReadyToRun enough? | phase 4 | ReadyToRun; AOT only if cheap |
| Q-52 | Typical worst-case result sizes you need to browse comfortably (rows x columns)? | phase 1 | 1M rows x 30 columns browsable, 100k smooth |
| Q-60 | Distribution: plain zip per OS, or installers (MSIX/winget, signed and notarised `.dmg`, AppImage/Flatpak)? Signing costs money on Windows and macOS. | phase 4 | Zip/tarball for personal use; installers only if others use it |
| Q-61 | Auto-update (for example Velopack)? | phase 4 | Yes if others use it, otherwise no |
| Q-62 | Crash and error reporting: local log files only, or an opt-in remote service? | phase 4 | Local only |

## Answered

| # | Answer (owner, 2026-12-02) | Recorded in |
|---|---|---|
| Q-12 | One project per platform (recommended default, not objected to) | plan 001 §3 |
| Q-20 | OS secure store, in memory for the session where none exists (default applied; not explicitly answered) | decision 0007 |
| Q-21 | SQL Server: Entra interactive, Azure CLI credential, username/password. MySQL: username/password. SQLite | decision 0006 |
| Q-25 | No import; connections are recreated by hand | decision 0009 |
| Q-31 | Each console keeps its own session | decision 0008 |
| Q-32 | 200 rows by default, selectable up to all rows | decision 0008 |
| Q-33 | Introspection results are kept in a local SQLite database | decision 0007 |
| Q-35 | Executed queries are kept in the local SQLite database | decision 0007 |
