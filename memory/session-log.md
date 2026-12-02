# Session log

Append-only, dated handoff log so continuity travels with the repository across machines.
**Newest entry first.** Each entry: what was done, decisions, what is next, environment notes.
Distil the session; never paste raw transcripts, connection details or real data.

> New machine: clone, then follow `memory/project-state.md` → "▶ Start here".

## 2026-12-02 (later): Phase 1, first real connections

- **Owner scope (decisions 0006 to 0009):** SQL Server with Entra interactive, Azure CLI credential
  and username/password; MySQL username/password; SQLite. Each console keeps its session. A local
  SQLite database stores introspection results and executed queries. 200 rows by default,
  selectable up to all. Optional, expandable connection folders. No DataGrip import.
- **Built:** `DataUi.Storage` (LocalStore with `PRAGMA user_version` upgrades; OS secret store via
  MSAL extensions, in-memory fallback), `DataUi.Platforms.SqlServer/MySql/Sqlite` on
  `DatabasePlatformBase`, `DatabaseSession`, `SchemaService` (cache first), `ConnectionFactory`
  (session, stored or prompted passwords). UI: explorer with folders and lazy nodes, connection
  dialog with Test, console pickers, per-result tabs. Demo result factory removed.
- **Entra:** tokens from Azure.Identity passed through `SqlConnection.AccessTokenCallback`;
  interactive sign-in persists an authentication record per connection plus the MSAL cache, so
  restarts do not prompt. Azure.Identity 1.21 is now a shim; its types ship in Azure.Core 1.53.
- **Assumed, to confirm:** PostgreSQL deferred rather than dropped (Q-15); secure-store behaviour
  (Q-20 default applied); "All rows" results appear at the end, not streamed (Q-39).
- **Tests:** 13 in `DataUi.Tests` (SQLite end to end, store, headless UI), 9 in
  `DataUi.Platforms.Tests` (SQL Server 2022, MySQL 8.4 via Testcontainers on WSL Docker). Entra
  modes untested.
- **Next:** owner answers Q-01/Q-02/Q-04 so the repo can be committed and pushed; owner tries Entra
  modes; grid benchmark gate; phase 2.

## 2026-12-02: Repository bootstrap and phase 0 shell

- **Context:** owner chose the native Avalonia option from an earlier design discussion (DataGrip
  replacement; options were Avalonia, Photino + Monaco, a VS Code extension, Rust/Tauri).
- **Built:** repo structure (`src/`, `tests/`, `plans/`, `designs/`, `decisions/`, `questions/`,
  `memory/`, `docs/`), `AGENTS.md` with `CLAUDE.md` importing it, `/catch-up` command, central
  package management on .NET 11 with latest packages, warnings as errors.
- **App:** `DataUi.App` (Avalonia 12.2.1, Fluent compact) with explorer tree, console tabs,
  AvaloniaEdit + TextMate SQL, Messages/Results tabs, read-only DataGrid with runtime columns over
  `object?[]` rows; `DataUi.Core` holds `ResultSet` and a demo result factory.
- **Fixed along the way:** styles referencing a resource declared after them (startup crash);
  Ctrl+Enter swallowed by the editor's own Enter handling (now a tunnelling handler); initial focus
  must go to `Editor.TextArea`, not the `TextEditor`.
- **Decisions:** 0001-0005 (Avalonia native; .NET 11 + latest packages with xunit.v3 held at 3.2.2
  for Avalonia.Headless.XUnit; platforms built in behind abstractions; DataGrid first with a
  benchmark gate, TreeDataGrid excluded for licensing; personal repo and nuget.org only).
- **Learned:** a headless test whose app fails in `Initialize` is recorded as a cleanup failure,
  and `dotnet test` may report a pass with a short total; run the test exe directly
  (docs/development.md).
- **Next:** owner answers Q-01/Q-02/Q-04, then create the GitHub repo; write plans 002-004 and
  start phase 1.
