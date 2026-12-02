# Project state

Machine-portable state of play for humans and agents. Update whenever it changes; use absolute
dates.

**Last updated:** 2026-12-02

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
  - Each console keeps its own session and has connection, database and row-limit pickers (500
    by default, up to All).
  - Results stream into the grid as they arrive, at every size (decision 0011).
  - Alt+X runs the highlighted text (decision 0012).
  - Fira Code is bundled for code.
  - Every run is recorded in the query history.
  - Results are stored by column, unboxed (decision 0015): 444 bytes per row for 100k x 20 mixed
    columns, down from 952.
- **Verified:** 27 unit/SQLite/headless UI tests; 16 integration tests against SQL Server 2022,
  PostgreSQL 17 and MySQL 8.4 containers, including the Entra path for PostgreSQL and MySQL with a
  fake token (token sent as the password, over TLS).
- **Measured:** `benchmarks/DataUi.Benchmarks` (docs/development.md). The grid benchmark gate
  **failed**: paging p95 is 38 ms against a 33 ms ceiling, mostly DataGrid row and cell layout
  (decision 0004).
- **Not yet verified:** real Entra sign-in on any platform (needs Azure databases, by hand); the
  desktop app has not been launched interactively by an agent (only headless renders); Option+X on
  macOS; startup time.
- **Known limits until phase 2 splits statements:**
  - A multi-statement run is one batch.
  - On PostgreSQL that batch is one implicit transaction, so `CREATE DATABASE` and the like must
    run alone.
  - A result that hits the limit still drains its remaining rows.
  - There is no query history viewer yet.

## Branches

- `main`: everything through Entra for PostgreSQL/MySQL.
- `perf/columnar-results`: columnar storage, benchmark harness, grid gate result; pushed, awaiting
  the owner's merge.

## Next

1. Owner: merge `perf/columnar-results`; decide on the custom drawn grid (decision 0004 fallback).
2. Owner: try Entra interactive and Azure CLI against real Azure SQL, Azure Database for PostgreSQL
   and Azure Database for MySQL.
3. Custom grid if approved, then phase 2: statement splitter, run statement under caret, one command
   per statement.

## Environment notes

- Development so far on Windows 11 with .NET SDK 11.0.100; Docker inside WSL2 reached at
  `tcp://$WSL2VM:2375` by the integration tests.
- The development machine's global NuGet config includes a private feed; this repo's `nuget.config` clears it.
- `gh` on this machine has two logins; use `gh auth token --user dankennedy` for this repo.
