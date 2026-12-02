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

## Where things are

- **Phase 1 (first real connections) is built**, decisions 0006 to 0009:
  - SQL Server / Azure SQL (Entra interactive, Azure CLI credential, username/password), MySQL
    (username/password), SQLite.
  - Connections saved in a local SQLite store, optionally in nested folders; passwords in the OS
    secure store.
  - Explorer loads databases, schemas, objects and columns lazily from a local introspection
    cache (server on first load or Refresh).
  - Each console keeps its own session; connection, database and row-limit pickers (200 by
    default, up to All); one result tab per result set; every run recorded in query history.
- **Verified:** 13 unit/SQLite/headless UI tests, and 9 integration tests against SQL Server 2022
  and MySQL 8.4 containers.
- **Not yet verified:** both Entra modes (need a real Azure SQL database, by hand, on each OS); the
  desktop app has not been launched interactively by an agent (only headless renders).
- Known limits: "All rows" results appear when the fetch finishes (no streaming yet, Q-39); a
  result that hits the limit still drains its remaining rows so later statements in the batch run
  (fixed by per-statement execution in phase 2); no query history viewer yet.

## Next

1. Owner: Q-01, Q-02, Q-04 (repo policy, visibility, commit identity), then create the GitHub repo
   under `dankennedy` and push. Nothing is committed yet.
2. Owner: try Entra interactive and Azure CLI against a real Azure SQL database.
3. Grid benchmark gate (plan 001 §5.5), then phase 2: statement splitter, run statement under
   caret, streamed results.

## Environment notes

- Development so far on Windows 11 with .NET SDK 11.0.100; Docker inside WSL2 reached at
  `tcp://$WSL2VM:2375` by the integration tests.
- The development machine's global NuGet config includes a private feed; this repo's `nuget.config` clears it.
