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

- **Platforms:** SQL Server / Azure SQL (Entra interactive, Azure CLI credential,
  username/password), PostgreSQL, MySQL (username/password), SQLite.
- **App:**
  - Connections live in a local SQLite store, optionally in nested folders; passwords are in the
    OS secure store.
  - The explorer loads lazily from a local introspection cache.
  - Each console keeps its own session and has connection, database and row-limit pickers (200
    by default, up to All).
  - Results stream into the grid as they arrive, at every size (decision 0011).
  - Alt+X runs the highlighted text (decision 0012).
  - Fira Code is bundled for code.
  - Every run is recorded in the query history.
- **Verified:** 15 unit/SQLite/headless UI tests; 14 integration tests against SQL Server 2022,
  PostgreSQL 17 and MySQL 8.4 containers.
- **Not yet verified:** both Entra modes (need a real Azure SQL database, by hand); the desktop app
  has not been launched interactively by an agent (only headless renders); Option+X on macOS.
- **Known limits until phase 2 splits statements:**
  - A multi-statement run is one batch.
  - On PostgreSQL that batch is one implicit transaction, so `CREATE DATABASE` and the like must
    run alone.
  - A result that hits the limit still drains its remaining rows.
  - There is no query history viewer yet.

## Branches

- `main`: baseline (phase 1 without PostgreSQL, streaming, Alt+X, Fira Code).
- `feat/postgres-streaming-fira-code`: this session's work, pushed, awaiting the owner's merge
  decision (Q-01 still open).

## Next

1. Owner: Q-01 (doc-only commits straight to `main`?), merge the feature branch.
2. Owner: try Entra interactive and Azure CLI against a real Azure SQL database.
3. Grid benchmark gate (plan 001 §5.5), then phase 2: statement splitter, run statement under caret,
   one command per statement.

## Environment notes

- Development so far on Windows 11 with .NET SDK 11.0.100; Docker inside WSL2 reached at
  `tcp://$WSL2VM:2375` by the integration tests.
- The development machine's global NuGet config includes a private feed; this repo's `nuget.config` clears it.
- `gh` on this machine has two logins; use `gh auth token --user dankennedy` for this repo.
