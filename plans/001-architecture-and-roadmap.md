# 001: Architecture and roadmap

- **Status:** Proposed (2026-12-02); phase 1 scope accepted 2026-12-02 (decisions 0006 to 0009).
  Sections marked *Decided* are backed by a file in `decisions/`.
- **Scope:** the whole application, at the level needed to sequence work. Topic plans (002+) go
  deeper as each phase starts.

## 1. Goals and non-goals

**Goals (from the owner's brief, 2026-12-02)**

1. One native desktop app on Windows, macOS and Linux.
2. Platforms *(Decided: 0006, 0010)*: SQL Server and Azure SQL, PostgreSQL, MySQL, SQLite.
3. Authentication *(Decided: 0006)*: SQL Server with Entra interactive, Azure CLI credential or
   username/password; PostgreSQL and MySQL with Entra interactive, Azure CLI credential or
   username/password (0014); host, port and TLS settings.
4. Database explorer tree: connections grouped in folders, databases (with a "show N of M"
   filter), schemas, tables, views, routines, columns, keys and indexes.
5. Query consoles: syntax highlighting, run the selection or the statement under the caret,
   multiple statements and result sets, cancellation, messages output.
6. Schema-aware completion.
7. **Performance is a feature** (§6).

**Non-goals (for now)**

- A plugin system or third-party extensibility (decision 0003).
- DataGrip's long tail: result filtering, data editing in the grid, diagrams, schema compare,
  data import, VCS integration, refactoring. Each can be proposed later as its own plan.
- A web or mobile version.

## 2. Stack *(Decided: 0001, 0002)*

| Concern | Choice | Notes |
|---|---|---|
| Runtime | .NET 11, C# latest | SDK pinned in `global.json` (11.0.100, roll forward to latest feature band). |
| UI | Avalonia 12.2 (MIT), Fluent theme, compact density | Skia-rendered, identical on all three OSes. |
| MVVM | CommunityToolkit.Mvvm 8.4 | Source-generated properties and commands; no reflection, AOT-friendly. |
| Editor | AvaloniaEdit 12 + AvaloniaEdit.TextMate | TextMate SQL grammar now; dialect-aware highlighting later (§5.4). |
| Results grid | Custom drawn `ResultGrid` (decision 0016) | Replaced Avalonia.Controls.DataGrid after the benchmark gate (decision 0004). TreeDataGrid is excluded: it needs a paid Avalonia Accelerate licence. |
| SQL Server | Microsoft.Data.SqlClient 8 | Native Entra auth modes. |
| PostgreSQL | Npgsql 11 | Entra via periodic password provider + Azure.Identity. |
| MySQL | MySqlConnector 3 | Entra token as password over TLS. |
| SQLite | Microsoft.Data.Sqlite 11 | |
| Entra tokens | Azure.Identity 1.21 | Shared credential cache across platforms. |
| Tests | xUnit v3 (held on 3.x, decision 0002), Avalonia.Headless.XUnit, AwesomeAssertions | |

## 3. Solution layout

Current:

```
src/DataUi.App        Avalonia app: views, view models, styles
src/DataUi.Core                 UI-free model and logic: profiles, platform abstractions,
                                sessions and execution, schema service
src/DataUi.Storage              local SQLite store (profiles, introspection cache, history), secret store
src/DataUi.Identity             Entra token provider shared by the server platforms
src/DataUi.Platforms.SqlServer  SqlClient + Entra token provider
src/DataUi.Platforms.MySql      MySqlConnector
src/DataUi.Platforms.PostgreSql Npgsql
src/DataUi.Platforms.Sqlite     Microsoft.Data.Sqlite
tests/DataUi.Tests              unit, SQLite end-to-end and headless UI tests
tests/DataUi.Platforms.Tests    SQL Server, PostgreSQL and MySQL in containers (Testcontainers)
```

Still to come (added as each phase needs it, not up front):

```
src/DataUi.App                 views, view models, app composition
src/DataUi.Core                abstractions + shared logic: connection profiles, schema model,
                               execution pipeline, result buffers, settings
src/DataUi.Sql                 tokenizer, statement splitter, completion engine (dialect-aware,
                               no driver references; the hot, heavily unit-tested code)
src/DataUi.Platforms.SqlServer one project per platform: driver, auth, introspection queries,
src/DataUi.Platforms.PostgreSql   dialect definition. Referenced directly by the app (not loaded
src/DataUi.Platforms.MySql        dynamically) so each driver's dependencies stay isolated and
src/DataUi.Platforms.Sqlite       trimming works per platform.
src/DataUi.Security            secret storage (OS keychain) and Entra token acquisition
tests/DataUi.Tests             unit + headless UI
tests/DataUi.Platforms.Tests   integration tests against real engines in containers
benchmarks/DataUi.Benchmarks   BenchmarkDotNet: splitter, completion, result buffering, grid model
```

Open: one project per platform versus one `DataUi.Platforms` project with a folder per platform
(Q-12). Separate projects are recommended: they make the dependency boundary explicit and stop
one driver's transitive packages leaking into another platform's code.

## 4. Platform abstraction *(Decided in principle: 0003; shape below is proposed)*

Built in, behind interfaces, so a fifth platform follows the same pattern. Sketch:

```csharp
public interface IDatabasePlatform
{
    PlatformId Id { get; }                          // SqlServer, PostgreSql, MySql, Sqlite
    string DisplayName { get; }
    ISqlDialect Dialect { get; }                    // quoting, batch separators, keywords, splitter rules
    IReadOnlyList<AuthenticationMethod> AuthenticationMethods { get; }
    ValueTask<DbConnection> OpenAsync(ConnectionProfile profile, ICredentialSource credentials, CancellationToken ct);
    ISchemaIntrospector CreateIntrospector(DbConnection connection);
    IQueryExecutor CreateExecutor(DbConnection connection);
}

public interface ISchemaIntrospector
{
    ValueTask<IReadOnlyList<DatabaseInfo>> GetDatabasesAsync(CancellationToken ct);
    ValueTask<SchemaSnapshot> GetSchemaAsync(string database, SchemaScope scope, CancellationToken ct);
}

public interface IQueryExecutor
{
    // Streams messages, result-set starts, row batches and completion; never buffers a whole result.
    IAsyncEnumerable<ExecutionEvent> ExecuteAsync(SqlBatch batch, ExecutionOptions options, CancellationToken ct);
}
```

Shared behaviour (batching rows, mapping `DbDataReader` values, timing, cancellation, error
mapping) lives in abstract base classes in `DataUi.Core`, so each platform supplies only what
differs: the driver, auth, introspection SQL and dialect rules. Platform registration is a
static list in the app's composition root.

## 5. Subsystems

### 5.1 Connections and authentication

- **Profiles** are stored as JSON in the per-user app data directory (`%APPDATA%/DataUi`,
  `~/Library/Application Support/DataUi`, `~/.config/DataUi`), with folders for grouping
  (Azure / Prod / UAT ...). Secrets are never in the JSON.
- **Secrets** (passwords, client secrets) go in the OS store: Windows Credential Manager / DPAPI,
  macOS Keychain, libsecret on Linux. Candidate: the MSAL extensions cache storage abstraction
  (already cross-platform and maintained) or a small P/Invoke layer. Spike in phase 1 (Q-20).
- **Entra ID**
  - SQL Server: SqlClient's own `Authentication=` modes (ActiveDirectoryInteractive, Default,
    DeviceCodeFlow, ServicePrincipal, ManagedIdentity). Interactive must open the system
    browser on macOS and Linux; verify (Q-21).
  - PostgreSQL / MySQL: Azure.Identity token for `https://ossrdbms-aad.database.windows.net/.default`
    passed as the password; Npgsql's periodic password provider refreshes it. MySQL needs TLS
    and the cleartext auth plugin enabled.
  - One shared, persisted token cache so one sign-in serves all connections for the account.
- **Other:** SSH tunnels (Q-23), per-connection colour and a "production" flag that makes the
  console visually distinct and can require confirmation for writes (Q-24), connection timeout,
  read-only intent, application name.

### 5.2 Explorer tree

- Lazy: children load on expand, off the UI thread, with a loading placeholder and per-node
  cancellation. The tree never triggers a full-schema load.
- "Show N of M databases" filter per connection, as DataGrip does.
- Virtualised `TreeView` (Avalonia virtualises the item containers). If very large schemas
  (tens of thousands of objects) stutter, flatten the tree into a virtualised list of visible
  rows; benchmark first.
- Context actions (later): open console on database, script object, copy name, refresh.

### 5.3 Query execution pipeline

1. Determine the text: selection, else the statement under the caret (via the splitter, §5.4),
   else the whole console (configurable; Q-30).
2. Split into batches/statements with the dialect's splitter (handles `GO`, `DELIMITER`, `$$`,
   strings, comments).
3. Execute on a dedicated connection per console (consoles do not share a session unless the
   user picks that; Q-31). Transaction mode: auto-commit by default, manual mode later.
4. Stream `ExecutionEvent`s: info/print messages (`InfoMessage`, notices), result-set start
   (columns), row batches (e.g. 500 rows or 50 ms, whichever first), rows affected, errors with
   position, completion with timings.
5. The UI consumes events on the UI thread in coalesced batches (at most one UI update per frame).
6. **Fetch limit:** stop reading after the first N rows (default 500, like DataGrip) and fetch
   more on demand or by scrolling to the end; the reader is kept open until the user moves on
   (Q-32).
7. Cancellation: `CancellationToken` → `DbCommand.Cancel()`; the UI stays responsive throughout.

### 5.4 SQL language services (tokenizer, splitter, completion)

- **One hand-written, span-based tokenizer** parameterised by dialect (identifier quoting,
  string forms, comment forms, `$tag$`, batch separators). Incremental: re-tokenise from the
  changed line, since every keystroke runs it.
- **Statement splitter** on top of the tokenizer. This is what "run statement under caret"
  depends on, so it ships before completion. Large fixture-based test suite per dialect.
- **Completion**, staged:
  1. Keywords + schema object names from the cache.
  2. Columns of tables referenced in the current statement's `FROM`/`JOIN`, with alias
     resolution (`o.` after `FROM Orders o`).
  3. CTEs, subquery aliases, `INSERT` column lists, function signatures.
  A tolerant, partial parser over the token stream, not a full grammar: it must cope with
  half-typed SQL. Microsoft's ScriptDom (T-SQL only, heavy) was considered and is not planned
  as the base, so all four dialects share one engine.
- **Schema cache** per connection/database, loaded in the background on first console use,
  persisted to disk so completion works immediately on the next start, refreshed on demand or
  on DDL execution (Q-33).
- **Highlighting:** TextMate's generic SQL grammar to start; dialect-specific keyword sets
  later, possibly via our own tokenizer driving a colouriser instead of TextMate (one lexer,
  fewer surprises, and faster).

### 5.5 Results grid

The biggest performance risk. Plan:

1. **Now:** Avalonia DataGrid, read-only, row virtualisation, columns bound to row-array
   indexes. Measured with the demo result (100k rows x 8 columns).
2. **Phase 1 benchmark gate:** scroll frame time, memory per 100k rows, and time to first paint
   against §6. If DataGrid misses the budget, build a **custom virtualised grid control** that
   draws visible cells directly with `DrawingContext` (no control per cell), which is how
   DataGrip-class grids behave. This is roughly a week of focused work but removes the ceiling.
3. **Storage:** begin with `object?[]` per row; move to typed columnar buffers (one array per
   column, strings pooled) if profiling shows boxing or GC pressure. Formatting for display is
   lazy and cached per visible cell.
4. Features in order: copy (TSV/CSV/JSON/SQL INSERT), column resize/reorder, sort of fetched
   rows, value viewer for long text/XML/JSON/binary, export, row count and timing in the tab.

### 5.6 Shell, layout and state

- Main window: explorer | consoles (tabs) over output (Messages, Results 1..n). Implemented in
  phase 0; see [designs/001-main-window.md](../designs/001-main-window.md).
- Persist window and pane sizes, open consoles (text and the connection each targets), and
  last-used database per connection across restarts (Q-40).
- Keyboard first: run (Ctrl/Cmd+Enter), cancel, new console, switch console, focus explorer.
- Light/dark follow the OS; the editor theme switches with it (implemented).

### 5.7 Diagnostics

- Microsoft.Extensions.Logging to a rolling local file; no telemetry leaves the machine.
- A hidden "performance HUD" showing frame time and the last query's timings, for development.

## 6. Performance budget *(proposed; Q-50 to confirm the numbers)*

| Measure | Target | How measured |
|---|---|---|
| Cold start to interactive window | < 600 ms (Windows, SSD) | Stopwatch from `Main` to first frame; ReadyToRun build |
| UI frame time during query execution | < 16 ms p99 | Performance HUD / dispatcher timing |
| Time to first row painted after the server returns it | < 50 ms | Execution event timestamps |
| Grid scroll, 100k rows x 20 cols | 60 fps, no frame > 33 ms | Headless render benchmark + manual check |
| Memory for 100k rows x 20 cols of mixed data | < 200 MB working set | dotnet-counters |
| Keystroke to completion popup (schema of 5k tables) | < 50 ms | BenchmarkDotNet on the engine |
| Splitter on a 10k-line script | < 20 ms | BenchmarkDotNet |

**Measured 2026-12-02** (`benchmarks/DataUi.Benchmarks`, decisions 0004 and 0015): 100k x 20 mixed
columns retain 42 MB (was 91 MB) and ingest in 95 ms (was 133 ms). The DataGrid missed the
paging budget (p95 38 ms); the custom grid (decision 0016) pages at a 5.4 ms median and 12.6 ms
p95. Startup and
time-to-first-row on real servers are not measured yet.

AOT assessment (2026-12-02): a trimmed publish shows about 85 trim warnings from
Microsoft.Data.SqlClient and its configuration dependency, a few from Avalonia, none from Npgsql,
MySqlConnector, Microsoft.Data.Sqlite or Azure.Identity; ours are gone since decision 0015.
Native AOT also needs a native toolchain per OS. Not pursued until SqlClient supports it.

Publishing: self-contained per runtime identifier with ReadyToRun first; Native AOT evaluated
in phase 4 (Avalonia supports it; SqlClient's trimming/AOT support is the likely blocker; Q-51).

## 7. Roadmap

| Phase | Outcome | Main work |
|---|---|---|
| **0. Shell** *(done 2026-12-02)* | Window, resizable panes, explorer tree, editor tabs, Messages/Results, demo results, headless UI tests | This scaffold |
| **1. First real connections** *(built 2026-12-02; Entra modes not yet tried by hand; grid benchmark gate outstanding)* | SQL Server (Entra interactive, Azure CLI, password), MySQL and SQLite; connection folders; lazy explorer from a local introspection cache; per-console sessions; 200-row default limit; query history | Decisions 0006 to 0009 |
| **2. Statements** | Run statement under caret, one command per statement (cancel after the limit; PostgreSQL statements outside a transaction), grid benchmark | Tokenizer, splitter. Streaming landed early (decision 0011) |
| **3. Completion** | Schema-aware completion, persisted schema cache | Completion engine stages 1-2, cache |
| **4. Daily-driver polish** | Persisted session state, copy/export, value viewer, production safety, packaging and auto-update | Installers per OS, signing, Native AOT evaluation |
| **5. Beyond** | Completion stage 3, transactions UI, SSH tunnels, anything else the owner asks for | |

Next: check the Entra modes by hand on each OS, run the grid benchmark gate (§5.5), then phase 2.

## 8. Risks

| Risk | Mitigation |
|---|---|
| DataGrid too slow for large results | Benchmark gate in phase 1; custom drawn grid as the fallback (§5.5) |
| Entra interactive auth differs across OSes | Spike on all three OSes in phase 1; device code as the universal fallback |
| Completion quality is a long tail | Staged engine; fixture tests from real-world queries (synthetic, not copied data) |
| Avalonia 12 / AvaloniaEdit API churn | Pin versions centrally; headless tests catch regressions on upgrade |
| macOS signing and notarisation cost/effort | Decide distribution scope early (Q-60) |
