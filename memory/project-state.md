# Project state

Machine-portable state of play for humans and agents. Update whenever it changes; use absolute
dates.

**Last updated:** 2026-12-03

## ▶ Start here

1. Run `/catch-up`, or read `AGENTS.md`, then this file, then the newest entry of
   [session-log.md](./session-log.md).
2. Build and test: `dotnet build DataUi.slnx`, `dotnet test --project tests/DataUi.Tests`, and with
   Docker available `dotnet test --project tests/DataUi.Platforms.Tests` (needs the .NET 11 SDK).
3. Check [questions/README.md](../questions/README.md) for anything marked *now*.
4. Commit with the personal identity in the repo's local git config (decision 0013). Remote:
   private `dankennedy/dataui`.

## Where things are

- **Platforms:** SQL Server / Azure SQL, PostgreSQL and MySQL, each with Entra interactive, Azure
  CLI credential or username/password; SQLite.
- **App:**
  - Connections live in a local SQLite store, optionally in nested folders; passwords are in the
    OS secure store. The dialog shows the port, filled with the platform default.
  - The explorer loads lazily from a local introspection cache.
  - Each console is fixed to one connection, keeps its own session, and has database and row-limit
    pickers (500 by default, up to All). Platform logos per connection; app icon.
  - Per-dialect syntax highlighting; F1 docks the official documentation page for the keyword at
    the caret (decision 0017, confirmed working by the owner on 2026-12-03).
  - Schema-aware completion from the cached schema: schemas after FROM/JOIN, objects after
    `schema.`, columns after `table.`/`alias.`; Ctrl+Space.
  - Double-clicking a view or routine opens its definition in a console. DDL run in a console
    refreshes the explorer and cache; refreshes keep expanded nodes open.
  - Cancel (button or Ctrl+C) stops the server at once. SQL Server runs on SqlClient's synchronous
    path because its async cancel waits for a batch streaming NOWAIT messages to end
    (dotnet/SqlClient#2536). SQL Server errors arrive as messages while a batch runs.
  - Results stream into the grid as they arrive, at every size (decision 0011).
  - Alt+X runs the highlighted text (decision 0012).
  - Fira Code is bundled for code.
  - Every run is recorded in the query history when it starts and updated when it ends; history
    older than six months is trimmed at startup. Ctrl+H searches it (same dialect only) and
    inserts the chosen SQL at the caret.
  - Results are stored by column, unboxed (decision 0015): 444 bytes per row for 100k x 20 mixed
    columns, down from 952.
  - The results grid is a custom drawn control (decision 0016): selection, keyboard, copy as TSV,
    column resize and auto-fit. Paging 100k rows: median 5.4 ms, p95 12.6 ms.
- **Verified:** 101 unit/SQLite/headless UI tests; 24 integration tests against SQL Server 2022,
  PostgreSQL 17 and MySQL 8.4 containers. **Entra sign-in confirmed working by the owner on
  2026-12-02** (SQL Server; the PostgreSQL/MySQL Entra paths are covered only by the fake-token tests).
- **Not yet verified:** the custom grid in a real window (only headless); Option+X on macOS; startup
  time.
- **Known limits until phase 2 splits statements:**
  - A multi-statement run is one batch.
  - On PostgreSQL that batch is one implicit transaction, so `CREATE DATABASE` and the like must
    run alone.
  - A result that hits the limit still drains its remaining rows.
- **Grid gaps:** no column reorder, sort, filter, value viewer, export, or screen-reader support.

## Branches

- `main`: everything to date, including completion, F1 help, history search and the cancel fixes
  (merged 2026-12-03). No open feature branches.

## Next

1. Owner: Refresh the Azure SQL connection. It still listed only two databases on 2026-12-03; the
   explorer now shows a warning node if opening `master` fails. If it does, find how DataGrip lists
   databases with the same account.
2. Phase 2: statement splitter, run statement under caret, one command per statement.

## Environment notes

- Development so far on Windows 11 with .NET SDK 11.0.100; Docker inside WSL2 reached at
  `tcp://$WSL2VM:2375` by the integration tests.
- The development machine's global NuGet config includes a private feed; this repo's `nuget.config` clears it.
- `gh` on this machine has two logins; use `gh auth token --user dankennedy` for this repo.
