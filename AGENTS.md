# DataUi

> Read by every AI coding agent working in this repository. `CLAUDE.md` imports this file, so
> keep the guidance here and nowhere else. Detail lives in the linked files, not here.

## What this repository is

A fast, cross-platform (Windows, macOS, Linux) desktop SQL client, written in C# on .NET 11 with
Avalonia. It replaces the subset of JetBrains DataGrip the owner actually uses: connect to SQL
Server / Azure SQL, PostgreSQL, MySQL, SQLite and Cloudflare D1 (including Microsoft Entra ID auth), browse
schemas in a tree, edit SQL with schema-aware completion, run the selected or current statement,
and inspect messages and results.

**Performance is a primary feature**, not a polish item: startup time, UI responsiveness while a
query runs, time to first row, and grid scrolling with large result sets are all measured
(see [plans/001-architecture-and-roadmap.md](./plans/001-architecture-and-roadmap.md) §Performance budget).

Personal project of the owner, hosted under the personal GitHub account `dankennedy`.
Organisation conventions that an agent may load from elsewhere on a development machine (on
branches, deployment or cloud access) do not apply here unless this file says so.

## Start here (new session or another machine)

Run `/catch-up` (Claude Code; defined in `.claude/commands/catch-up.md`), or read in order:

1. This file.
2. [memory/project-state.md](./memory/project-state.md): state of play and the next step.
3. [memory/session-log.md](./memory/session-log.md): newest entry first; what the last session did.
4. [decisions/](./decisions/README.md): accepted decisions (ADRs).
5. [questions/README.md](./questions/README.md): open questions, marked by when they block.
6. [plans/](./plans/README.md) and [designs/](./designs/README.md) as the task needs.

## Repository map

| Path | Purpose |
|---|---|
| `src/DataUi.App` | Avalonia desktop app: views, view models, dialogs, composition root (`AppServices`). Assembly name `DataUi`. |
| `src/DataUi.Core` | UI-free core: connection profiles, platform abstractions (`IDatabasePlatform`, `DatabasePlatformBase`), console sessions and execution, schema service. |
| `src/DataUi.Storage` | Local SQLite store (profiles, introspection cache, query history) and the OS secret store. |
| `src/DataUi.Identity` | Microsoft Entra token provider (Azure.Identity) behind `IAccessTokenSource`, shared by all server platforms. |
| `src/DataUi.Platforms.*` | One project per database platform: SqlServer (with Entra tokens), PostgreSql, MySql, Sqlite, CloudflareD1 (its own ADO.NET driver over HTTP). |
| `tests/DataUi.Tests` | Unit, SQLite end-to-end and Avalonia headless UI tests. |
| `benchmarks/DataUi.Benchmarks` | BenchmarkDotNet ingestion benchmarks plus `memory` and `grid` measurement modes; see docs/development.md. |
| `tests/DataUi.Platforms.Tests` | SQL Server, PostgreSQL and MySQL integration tests in Docker containers, and Cloudflare D1 on its local engine (Node.js); skipped when Docker or Node.js is missing. |
| `plans/` | Proposed designs and sequencing, one numbered file per topic. |
| `designs/` | UI and interaction designs: layouts, behaviours, mockups. |
| `decisions/` | Architecture decision records, one numbered file per decision. Accepted ones are binding. |
| `questions/` | Open questions for the owner; answered ones become decisions. |
| `memory/` | Machine-portable continuity: `project-state.md` and the dated `session-log.md`. |
| `docs/` | Developer documentation: building, running, testing, packaging. |
| `packaging/` | Release packaging: `package.sh` builds the Linux and Windows packages that `.github/workflows/release.yml` publishes on a `v*` tag; per-platform install scripts. |
| `tmp/` | Gitignored scratch (logs, query output, experiments). Never committed. |

## Build, run, test

Requires the .NET 11 SDK (pinned in `global.json`).

```sh
dotnet build DataUi.slnx
dotnet run --project src/DataUi.App
dotnet test --project tests/DataUi.Tests
dotnet test --project tests/DataUi.Platforms.Tests   # needs Docker
```

More in [docs/development.md](./docs/development.md).

## Engineering rules

- **Stack:** C# (latest language version), .NET 11, Avalonia 12, CommunityToolkit.Mvvm,
  AvaloniaEdit + TextMate. Use the latest stable version of every package; package versions live
  only in `Directory.Packages.props` (central package management). A package held below latest
  carries a comment saying why ([decision 0002](./decisions/0002-dotnet-11-and-latest-packages.md)).
- **Adding a platform:** a new `src/DataUi.Platforms.<Name>` project deriving from `DatabasePlatformBase`
  (`SqliteDialectPlatformBase` for an engine that runs SQLite)
  (driver, auth, introspection SQL in the documented column shape), registered in `AppServices`,
  with container integration tests in `tests/DataUi.Platforms.Tests`.
- **Database platforms are built in, not plugins** ([decision 0003](./decisions/0003-built-in-platforms-behind-abstractions.md)).
  Each platform implements the same abstractions in `DataUi.Core`, so adding one follows a pattern,
  but there is no plugin loading, discovery or isolation.
- **Never block the UI thread.** All database and file I/O is async; long CPU work runs off the
  UI thread; results stream to the UI in batches. Every user-visible operation is cancellable.
- **Measure, don't guess.** Changes on a hot path (result streaming, grid, editor, completion,
  startup) state their effect against the performance budget; add a benchmark or a test that
  holds the behaviour when practical.
- **Compiled bindings** are on by default (`x:DataType` on every view). Use reflection bindings
  only where the shape is only known at run time (result grid columns), and say so in a comment.
- **Warnings are errors** (`Directory.Build.props`). Fix the cause; suppress a single diagnostic
  in the narrowest scope only with a comment giving the reason.
- **Tests:** prefer tests that exercise real behaviour. UI behaviour gets an Avalonia headless
  test (`[AvaloniaFact]`). Database providers get integration tests against real engines
  (containers) once they exist. Run the test executable directly
  (`tests/DataUi.Tests/bin/Debug/net11.0/DataUi.Tests.exe`) when you need xUnit's full error
  output; see [docs/development.md](./docs/development.md) for why.
- **Secrets:** never commit credentials, connection strings with passwords, tokens, or data
  copied from a real database. Test fixtures use synthetic data only.
- **Comments** explain why, not what; no development history in code.
- **No AI attribution** in commits, PRs or docs.

## Git workflow

- Remote: private `dankennedy/dataui` (decision 0013). Commit with the personal identity in the
  repository's local git config; check `git config user.email` first.
- Default branch `main`. Work on `<type>/<short-description>` branches and merge via PR once a
  remote exists; Conventional Commits (`feat(app): ...`, `docs(plans): ...`).
- Documentation-only commits (`plans/`, `designs/`, `decisions/`, `questions/`, `memory/`,
  `docs/`, and root `*.md`) may go straight to `main`. Anything touching `src/`, `tests/`, build
  files or `.claude/` goes through a branch, merged when the owner says so (Q-01, 2026-12-02).

## Session continuity (works across machines)

Everything needed to resume lives in the repo, never only in a local chat transcript.

- At the **start** of a session: `/catch-up` (or the reading order above).
- At the **end** of a working session: add a dated entry at the top of
  [memory/session-log.md](./memory/session-log.md) (what was done, decisions, what is next,
  environment notes) and update [memory/project-state.md](./memory/project-state.md).
- When a decision is made, add or update a file in `decisions/`. When a question needs the
  owner, add it to `questions/README.md`. Use absolute dates (2026-12-02), never "today".
- Do not commit raw transcripts, connection details, hostnames or data from real servers; distil.
