# Project state

Machine-portable state of play for humans and agents. Update whenever it changes; use absolute
dates.

**Last updated:** 2026-12-28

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
  CLI credential or username/password; SQLite. Cloudflare D1 (decision 0022):
  Wrangler login, API token or connection string. The owner confirmed the
  API token against Cloudflare on 2026-12-28; the other two are untested there.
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
  - Editing:
    - Ctrl+R find and replace.
    - Ctrl+D selects the next occurrence and edits them all; copy, cut and paste work across
      them. It matches whole words only when Ctrl+D picked the word itself.
    - Ctrl+/ toggles `--` comments.
    - Ctrl+Alt+L or Shift+Alt+F formats SQL. The formatter is our own, dialect-aware, and checks
      every token is kept, so it never changes more than whitespace and keyword case.
  - Ctrl+E exports the query to CSV (default), tab-delimited or JSON Lines. There is no row limit:
    rows stream straight to the file, with a live row count.
  - Keys and foreign keys are introspected and cached on all four platforms (cache upgraded on
    2026-12-03), and table-valued functions are their own kind.
  - Explorer folders by kind under each schema: Tables, Views, Procedures, Functions, Table
    functions. A filter box searches the cached schemas by name (`schema.name` too) without
    connecting. Measured on 10,000 tables: at most 31 ms per pass plus 51 ms of layout.
  - Tables show Indexes, Keys and Constraints folders before their columns. Alt+F1 describes the
    highlighted object live from the server, modelled on SSMS's `sp_help` / `sp_helptext`.
    SQLite check constraints are not listed (it exposes them only in the CREATE statement).
  - Execution plans (decision 0020): Ctrl+L estimated, Ctrl+Shift+L actual (asks before SQL that
    changes data), on every platform (SQLite estimated only). The Plan tab shows findings from
    platform-neutral checks and the operator table. Copy for AI / Save for AI produce an
    unredacted Markdown brief: query, findings, tables' DDL and statistics, operators, raw plan.
    Save plan writes `.sqlplan` for SSMS.
  - Plan comparison (decision 0021): Set as baseline on any Plan tab. Later plans in any console
    show the verdict, figures side by side, table access changes and findings resolved or new.
    Copy comparison for AI briefs both plans.
  - Relationship diagram tab (decision 0018):
    - expand foreign keys both ways, with inferred relationships drawn dashed;
    - "(All tables)"; three display modes;
    - our own layered auto arrange; dragging and panning;
    - zoom with − / 100% / + buttons, Ctrl+= / Ctrl+- / Ctrl+0, Ctrl+wheel or pinch (20% to 300%);
    - copy or save as PNG.
  - Generate DDL on a table opens the SQL that creates it, with its constraints and indexes.
  - Export and Import connections (the explorer's ⋯ menu) move connections between machines as
    JSON without secrets.
  - Restore database… on a connection restores into a new database with the vendor's tool:
    SqlPackage, psql, pg_restore or mysql. Credentials never go on the command line, and the
    dialog shows install instructions taken from `docs/restoring-databases.md`.
  - Results are stored by column, unboxed (decision 0015): 444 bytes per row for 100k x 20 mixed
    columns, down from 952.
  - The results grid is a custom drawn control (decision 0016): selection, keyboard, copy as TSV,
    column resize and auto-fit. Paging 100k rows: median 5.4 ms, p95 12.6 ms.
- **Distribution** (decision 0019): pushing a `v*` tag runs `.github/workflows/release.yml`, which
  publishes self-contained single-file packages (Linux x64 `.tar.gz`, Windows x64 `.zip`) with
  per-user install scripts and `docs/installing.md`.
  - **Tags:** `v0.1.0` and `v0.1.1` were pushed on 2026-12-03. The owner ran 0.1.0 on the Ubuntu
    24.04 laptop and reported only the missing diagram zoom, which 0.1.1 adds.
  - **Not checked here:** whether the release runs succeeded.
  - **Local install:** a Release build of 0.1.1 is in the owner's Start menu, installed with
    `packaging/windows/install.ps1`.
- **Verified:** 194 unit/SQLite/headless UI tests; 39 integration tests (2 skip without the psql and
  mysql clients) against SQL Server 2022,
  PostgreSQL 17 and MySQL 8.4 containers. **Entra sign-in confirmed working by the owner on
  2026-12-02** (SQL Server; the PostgreSQL/MySQL Entra paths are covered only by the fake-token tests).
- **Not yet verified:**
  - The custom grid, explorer filter and Plan tab in a real window (only headless).
  - Option+X on macOS.
  - Startup time.
  - Plans against Azure SQL with real workloads.
- **Known limits until phase 2 splits statements:**
  - A multi-statement run is one batch.
  - On PostgreSQL that batch is one implicit transaction, so `CREATE DATABASE` and the like must
    run alone.
  - A result that hits the limit still drains its remaining rows.
- **Grid gaps:** no column reorder, sort, filter, value viewer, export from the grid (exports run
  the query with Ctrl+E), or screen-reader support.
- **Restore not yet run for real on PostgreSQL or MySQL:** their clients are not installed on the
  development machine. Plans are unit-tested, and the integration tests run once the clients are
  installed. SQL Server bacpac restore is tested end to end.

## Branches

- `feat/cloudflare-d1` (2026-12-28, merged as PR 1, tagged `v0.4.0`): Cloudflare D1 platform.
- `fix/show-empty-table-folders` (2026-12-23, merged, tagged `v0.3.1`): tables show empty Indexes,
  Keys and Constraints folders and tabs with a 0.
- `feat/object-details` (2026-12-23, tagged `v0.3.0` from the branch, then merged to `main`
  the same day, both at the owner's request): indexes, keys and constraints in the explorer, Alt+F1, and the advisory fix. Upgrading drops cached schemas, so each database is re-read on its next expand.
- `main`: everything to date, through the diagram zoom controls (merged 2026-12-03, tagged
  `v0.1.1`).
- Merged to `main` on 2026-12-04 at the owner's request, pushed and released as `v0.2.0` (release
  run passed; Linux and Windows packages published): explorer folders
  by kind, the explorer filter, execution plans (decision 0020) and plan comparison (decision 0021).
- Also merged on 2026-12-04: the Plan tab keeps operators and details visible when its inner
  splitter is dragged (`fix/plan-details-splitter`, reported by the owner).
- **Local install:** a Release build including that fix replaced the Start menu install.

## Next

1. Owner: upgrade the Ubuntu laptop to `v0.2.0`. The failed v0.1.0/v0.1.1 runs in Actions were
   reruns that found the release already published; the releases themselves are fine.
2. Owner:
   - Check the `v0.1.1` release run on GitHub Actions.
   - Upgrade the laptop with `bash install.sh` from the new package.
3. Owner: Refresh the Azure SQL connection. It still listed only two databases on 2026-12-03; the
   explorer now shows a warning node if opening `master` fails. If it does, find how DataGrip lists
   databases with the same account.
4. Phase 2: run the statement under the caret, one command per statement. `SqlStatements.Split`
   (added for plans) is the splitter to build on.
5. Deferred:
   - Importing or transferring data between databases (owner, 2026-12-03).
   - macOS packages, code signing, automatic updates (Velopack) and trimming.

## Environment notes

- `Microsoft.Bcl.Cryptography` is referenced directly only to lift SqlClient 8.0.0 past
  GHSA-jhxf-6qff-p2jg; the same advisory covers the .NET 11.0.0 runtime, so `global.json` asks for
  SDK 11.0.101 or later (self-contained packages bundle the SDK's runtime).
- Development so far on Windows 11 with .NET SDK 11.0.100; Docker inside WSL2 reached at
  `tcp://$WSL2VM:2375` by the integration tests.
- The development machine's global NuGet config includes a private feed; this repo's `nuget.config` clears it.
- `gh` on this machine has two logins; use `gh auth token --user dankennedy` for this repo.
