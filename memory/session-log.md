# Session log

Append-only, dated handoff log so continuity travels with the repository across machines.
**Newest entry first.** Each entry: what was done, decisions, what is next, environment notes.
Distil the session; never paste raw transcripts, connection details or real data.

> New machine: clone, then follow `memory/project-state.md` → "▶ Start here".

## 2026-12-28: Cloudflare D1

- **Owner asked** for access to Cloudflare D1, with the sign-in methods Cloudflare has.
- **Built** on `feat/cloudflare-d1`: `DataUi.Platforms.CloudflareD1`, an ADO.NET driver over D1's REST
  API, and `SqliteDialectPlatformBase` in Core, which it shares with SQLite. Decision 0022 (proposed).
- **Found:** D1 refuses `pragma_database_list` and `sqlite_version()`, and has no named parameters.
  The `cf` CLI (1.4) cannot hand its login to another program; Wrangler can.
- **Tests:** canned API replies, plus D1's local engine through `wrangler dev`.
- **Merged** as PR 1 and tagged `v0.4.0`, both at the owner's request.
- **Owner confirmed** the API token against a real D1 database with `v0.4.0`, and accepted decision 0022.
- **Next:** owner answers Q-45; Wrangler login and connection string are untested against Cloudflare.

## 2026-12-23: Table indexes, keys and constraints; Alt+F1

- **Owner asked** for index, key and constraint folders under a table, and SSMS-style Alt+F1.
- **Built** on `feat/object-details` (unmerged): one table-items query and one column-details query
  per platform, a cache table for the items, the explorer folders, and the Alt+F1 output tabs.
- **Real-engine findings:** `sp_helptext` refuses tables; SSMS's Alt+F1 is `sp_help`. SQL Server
  records the column of a single-column check even when it is written as a table constraint.
- **Tests:** object details on SQL Server 2022, PostgreSQL 17 and MySQL 8.4 containers; name
  parsing, tree and Alt+F1 tests on SQLite.
- **Advisory fix:** GHSA-jhxf-6qff-p2jg broke the build (NU1903) through SqlClient's dependency and
  also covers the .NET 11.0.0 runtime; the package and the SDK pin were both raised.
- **Release:** `v0.3.0` tagged from the branch at the owner's request.
- **Merged** to `main` at the owner's request, after the tag.
- **Owner report on 0.3.0:** keys seemed to be missing. They were cached correctly; the likely cause
  is a table with none, whose empty folders were hidden. `v0.3.1` always shows them for tables.
- **Next:** owner confirms keys show on a table that has them.

## 2026-12-04: Explorer folders and filter, execution plans with an AI brief

- **Owner asked** for three additions that keep the app simple: telling procedures from functions
  in the explorer, an explorer filter over the cached schema, and execution plans with analysis
  and AI help.
- **Built, on three stacked branches (unmerged):**
  - `feat/explorer-kind-folders`: per-kind folders and icons. Core already told the kinds apart;
    the explorer had flattened them.
  - `feat/explorer-filter`: filter box searching cached schemas only.
    - First version hid non-matching rows: 1.7 s on 10,000 tables, because every row was built.
      Folders now hold only their matches (51 ms worst), and stay shut past 300 matches.
  - `feat/execution-plans`:
    - Capture on the console session for all four platforms; a common plan model with pure parsers.
    - Platform-neutral checks; table statistics and DDL for the tables a plan reads.
    - The Plan tab; Copy for AI and Save for AI.
- **Owner decisions:**
  - Q-36 is answered, decision 0020.
  - The AI brief is never redacted, and has no redact dialog. Save for AI is a plain Save As.
- **Real-engine findings:**
  - SQL Server puts `LIKE` on a `varchar(max)` column in a separate Filter above the scan, so the
    "scan that filters" rule also handles Filter over Scan (as MySQL always does).
  - PostgreSQL shows `(col)::text` on every varchar comparison; those casts are ignored.
- **Tests:** 194 app tests; 39 integration tests (2 skip without the psql and mysql clients),
  including plan capture on SQL Server 2022, PostgreSQL 17 and MySQL 8.4 containers.
- **Plan comparison** (owner's request, later the same day), on `feat/plan-comparison` (decision
  0021):
  - one app-wide baseline;
  - the verdict comes from the best figure both plans share, then from table access;
  - Copy comparison for AI.
  - SQL Server's `ActualRowsRead` now feeds rows removed by a predicate, which a real-container test
    needed.
- **Merged to `main`** on the owner's instruction (not pushed). A Release build was installed over
  the Start menu install.
- **Next:** the owner checks the installed build; then phase 2 (statement under
  the caret) on top of `SqlStatements.Split`.

## 2026-12-03 (late evening): Laptop feedback, diagram zoom, v0.1.1

- **Owner report:** 0.1.0 works on the Ubuntu 24.04 laptop; the only gap was zooming the diagram.
  Ctrl+wheel existed but is undiscoverable and often unavailable on Linux touchpads.
- **Merged to main and tagged `v0.1.1`** on the owner's instruction:
  - zoom buttons (− / 100% / +) showing the level;
  - Ctrl+=, Ctrl+- and Ctrl+0 on the focused canvas;
  - touchpad pinch, through Avalonia's `PinchGestureRecognizer`, where the platform delivers it;
  - a diagram toolbar that wraps on narrow windows.
- **Release runs:** not checked here, for the same `gh` token reason as before.
- **Local install:** rebuilt as 0.1.1, and the owner reinstalled it into the Start menu.
- **Tests:** 153 app tests. Pinch is not covered, because the harness cannot simulate it.
- **Next:**
  - Confirm the v0.1.1 release and the laptop upgrade.
  - The Azure SQL database list.
  - Phase 2.

## 2026-12-03 (evening): Distribution, connection transfer, v0.1.0

- **Merged to main** on the owner's instruction (decision 0019):
  - a release workflow;
  - packaging and per-user install scripts;
  - `docs/installing.md` (written for Ubuntu 24.04, shipped as `INSTALL.md`);
  - Export and Import connections (JSON, no secrets).
- **Tagged and pushed `v0.1.0`** on the owner's instruction. The run's outcome was not checked:
  the auto-mode classifier blocks reading the owner's personal `gh` token, and the default `gh`
  login cannot see the private repo.
- **Measured and tested:**
  - Self-contained single file: 57 MB (Linux, 51 MB as `.tar.gz`) and 61 MB (Windows).
  - `install.sh` ran in WSL Ubuntu 22.04: it installed, reported the missing WebKitGTK and
    libsecret, and the app started cleanly without them.
  - The WebView needs `libwebkit2gtk-4.1.so.0`.
- **Local install:** a Release build installed into the Start menu. The owner ran `install.ps1`,
  because auto mode blocks `-ExecutionPolicy Bypass`. Paths given to `!` commands need forward
  slashes, since bash strips backslashes.
- **Environment:** auto mode also blocked pushing a release tag until the owner explicitly said
  "tag and release".
- **Next:**
  - Check the release run.
  - Install on the laptop.
  - The Azure SQL database list.
  - Phase 2.

## 2026-12-03 (later): Diagram, export, editing keys, restore, DDL, formatter

- **Merged to main** on the owner's instruction:
  - the relationship diagram, with "(All tables)" and dragging;
  - Ctrl+E export, Ctrl+R, Ctrl+D (copy, cut and paste across occurrences) and Ctrl+/;
  - Restore database…, with in-app install help;
  - Generate DDL;
  - the SQL formatter.
- **Owner decisions:**
  - Diagram: inferred relationships are dashed; Save image suggests `<database>.<timestamp>.png`
    and copies the path; "(All tables)" shows tables only.
  - Restore: into a new database only. PostgreSQL dumps are mostly plain SQL. Install instructions
    must be in the client.
  - Import and transfer are deferred.
- **Rejected dependencies:**
  - MSAGL (`AutomaticGraphLayout`): no licence metadata and an unverified owner, so we wrote our
    own layered layout.
  - DacFx embedded: Microsoft licence plus a telemetry dependency; we run SqlPackage instead.
  - SQL formatters: ScriptDom (T-SQL only, drops comments) and Poor Man's (AGPL); we wrote our own
    tokenizer and layout with a token-equality safety check.
- **Findings:**
  - SqlPackage response files use `@file`, not `/@:file` as its help suggests.
  - `pg_get_constraintdef` drops the schema of a referenced table on the search path.
  - PostgreSQL 18 stores NOT NULL constraints separately (contype `n`), so they are skipped.
  - SQL Server definitions join with `Environment.NewLine`.
- **Tests:** 152 app tests and 34 integration tests. The PostgreSQL and MySQL restore tests skip
  without their clients. DDL round trips on all three servers produce identical scripts.
- **Next:**
  - The Azure SQL database list.
  - Phase 2 statement splitting.
  - Run the PostgreSQL and MySQL restore tests once the clients are installed.

## 2026-12-03: Editor features, cancel fixes, history, completion, F1 help

- **Merged to main** on the owner's instruction:
  - consoles fixed to their connection;
  - platform logos and the app icon;
  - definitions on double-click;
  - per-dialect highlighting;
  - MySQL zero dates;
  - six-month history trim;
  - refresh after DDL;
  - Ctrl+H history search, same dialect only;
  - history recorded at start;
  - Messages Clear;
  - F1 syntax help (decision 0017);
  - schema-aware completion.
- **Cancel:**
  - Cancel ran SqlClient's cancel on the UI thread and froze the window; it now runs in the
    background, and Ctrl+C cancels.
  - SqlClient's async path cannot cancel a batch that streams `RAISERROR ... WITH NOWAIT`: the
    cancel call blocks until the batch ends (dotnet/SqlClient#2536, unfixed in 8.0.0). SQL Server
    now runs on the synchronous path, where `Cancel()` stops the server at once. Probe results:
    async cancel and connection close both waited for the batch to end; `KILL` works but needs
    permission.
  - SQLite needed `sqlite3_interrupt`.
- **Messages:** SQL Server holds back `PRINT` and `RAISERROR` without `WITH NOWAIT` until the
  batch ends (measured; the same as SSMS). Errors (severity 11 to 16) now arrive as messages, so
  `WITH NOWAIT` errors show live.
- **Help indexes:** built by `tools/help-index/build_help_index.py` from vendor indexes. MySQL comes
  from `mysql.help_topic` in a container because dev.mysql.com blocks scripted downloads.
- **Table functions:** a new `SchemaObjectKind.TableFunction` (SQL Server IF/TF, PostgreSQL
  set-returning). Existing caches need a Refresh to pick it up.
- **Tests:** 101 app tests and 24 integration tests green.
- **Next:**
  - The Azure SQL database list (owner to Refresh and report any warning node).
  - Phase 2 statement splitting.
- **Environment:**
  - The auto-mode classifier blocks reading the running process list and `query_history` directly.
  - The default `gh` login on the development machine cannot see this repo, so merges are local `--no-ff` merges
    pushed to `main`.

## 2026-12-02 (late night): Custom results grid; Azure SQL database list fix

- **Merged** `perf/columnar-results` on the owner's instruction.
- **Owner report:** Entra sign-in works. But connected to Azure SQL without a database, only
  `master` was listed. Cause: `HAS_DBACCESS` run from master on Azure SQL Database (engine edition
  5) does not report the user databases. Fixed on `fix/azure-sql-database-list` (no filter on edition
  5). The cached list needs a Refresh. Not testable in containers, which are edition 3.
- **Custom grid (decision 0016, supersedes 0004):** `ResultGrid` draws visible cells only and the
  DataGrid package is gone. The first version shaped every cell with FormattedText: p95 49 ms from
  about 1.7 MB allocated per page and full GCs. `MonospaceTextRenderer` draws pre-mapped glyph runs
  instead (shaped fallback for glyphs the font lacks): median 5.4 ms, p95 12.6 ms.
- **Harness fix:** the grid measurement captured a full-window bitmap every frame (large object
  heap, spurious gen2 GCs). It now ticks the headless renderer instead and reports GC counts and
  allocation per page.
- **Tests:** 32 + 16 green; new grid tests cover streaming, shift-click range copy, TSV quoting,
  keyboard selection, header-edge resize and the font fallback.
- **Next:** owner merges both branches and tries the grid for real; phase 2.

## 2026-12-02 (night): Measured, then columnar results; grid gate failed

- **AOT:** not pursued. A trimmed publish shows about 85 trim warnings from Microsoft.Data.SqlClient
  (and System.Configuration), none from Npgsql, MySqlConnector, Sqlite or Azure.Identity. Native
  AOT also needs the VS C++ tools, which are not on this machine. Recorded in plan 001 §6.
- **Harness:** `benchmarks/DataUi.Benchmarks` has ingestion benchmarks (row arrays as the
  baseline), plus `memory` and `grid` modes. BenchmarkDotNet is on 0.16.0-preview.2 because 0.15.8
  does not start on .NET 11 (decision 0002).
- **Columnar storage (decision 0015):** retained memory 952 to 444 bytes per row; ingestion 29%
  faster with 38% fewer allocations. The grid reads through cached `ResultRow` handles and a
  `ResultCell` TextBlock, so `ReflectionBinding` is gone.
- **Bug caught by a new test:** Microsoft.Data.Sqlite's typed getter reads the text 'two' in an
  INTEGER column as 0. SQLite now checks each value's type (`ValueTypesVaryByRow`) and mismatching
  columns fall back to boxed storage.
- **Grid gate (decision 0004):** paging median 15 ms, p95 38 ms (budget 33 ms). About 75% is
  DataGrid layout, so the custom drawn grid is justified; that needs the owner's decision.
- **Environment:** the owner had DataUi.exe running from the Debug build, which locks
  `src/DataUi.App/bin/Debug`; tests ran with `--artifacts-path tmp/...` instead.
- **Tests:** 27 + 16 green.

## 2026-12-02 (late evening): Entra for PostgreSQL/MySQL, port default, 500 rows

- **Merged** `feat/postgres-streaming-fira-code` into `main` (fast-forward) on the owner's "yes";
  read that as also answering Q-01 (docs straight to `main`, code via branch).
- **Entra (decision 0014):** `EntraTokenProvider` moved to a new `DataUi.Identity` project behind
  `IAccessTokenSource` (Core). PostgreSQL and MySQL offer Entra interactive and Azure CLI. The token
  for the `ossrdbms-aad` scope is sent as the password with TLS forced, and the username (the
  Entra-mapped database user) is required.
- **Dialog:** port filled with the platform default and kept in step with platform changes until
  edited. A platform change resets authentication to that platform's usual kind (otherwise a new
  MySQL connection inherited SQL Server's Entra default).
- **Row limit:** default 500; options 500 / 1,000 / 10,000 / 100,000 / All.
- **Tests:** 21 + 16 green. The Entra wiring is proven in containers with a fake token: a database
  user whose password is the token, with PostgreSQL TLS enabled via the image's snakeoil
  certificate.
- **Next:** owner merges `feat/entra-oss-port-default`; real Entra checks by hand; grid benchmark;
  phase 2.

## 2026-12-02 (evening): Repo published; PostgreSQL, streaming, Alt+X, Fira Code

- **Repo:** private `dankennedy/dataui` created; baseline committed to `main` with the personal
  identity in local git config (decision 0013). This work is on `feat/postgres-streaming-fira-code`.
- **PostgreSQL (decision 0010):** `DataUi.Platforms.PostgreSql` on Npgsql 11, password auth,
  schemas, notices. Changing database reopens the session with a warning, because Npgsql would
  reopen it silently. A multi-statement run executes as one implicit transaction on PostgreSQL, so
  `CREATE DATABASE` must run alone until phase 2.
- **Streaming (decision 0011):** result tabs appear as soon as the columns are known. Rows are
  published in batches of 500, or every 50 ms. The UI appends them on a 100 ms timer, one
  notification per batch. The DataGrid handles multi-row Add.
- **Alt+X / Fira Code (decision 0012):** Ctrl+Enter removed; Fira Code 6.2 bundled with its OFL.
- **Fixed:** decision 0006 had never been written (its file was missing from the baseline commit,
  though the index linked it); container fixtures turned seed failures into skips, so they now fail.
- **Learned:** PostgreSQL holds small rows in an 8 KB send buffer, so narrow results arrive in
  bursts.
- **Tests:** 15 + 14, all green.
- **Next:** owner merges the branch (and answers Q-01); Entra check by hand; grid benchmark; phase 2.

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
