# DataUi

A fast, cross-platform desktop SQL client for SQL Server / Azure SQL, PostgreSQL, MySQL,
SQLite and Cloudflare D1, built with C#, .NET 11 and Avalonia. Windows and Linux builds are released; macOS builds
from source.

## Features

- Connections in folders, with password, Microsoft Entra ID, Azure CLI and Cloudflare (Wrangler
  login, API token or connection string) sign-in; see [docs/cloudflare-d1.md](./docs/cloudflare-d1.md). Secrets in
  the operating system's secure store. Export and import connections between machines.
- A database explorer with schemas and folders for tables, views, procedures, functions and
  table functions, and each table's indexes, keys and constraints, cached locally, with a filter
  that searches the cache by name.
- An editor with per-dialect highlighting, schema-aware completion, F1 help from each vendor's
  official documentation, find and replace, multi-occurrence editing (Ctrl+D), comment toggling
  and a SQL formatter.
- Alt+F1 describes the highlighted object, as in SSMS: columns, indexes, keys and constraints of a
  table, or the source of a view, procedure or function.
- Results that stream into a fast grid as they arrive; queries cancel promptly, even on SQL
  Server batches streaming messages.
- Query history with search (Ctrl+H), export to CSV, tab-delimited or JSON Lines with no row
  limit (Ctrl+E), generated DDL for tables, and a relationship diagram with inferred
  relationships, auto arrange and image export.
- Estimated (Ctrl+L) and actual (Ctrl+Shift+L) execution plans, with checks that point out
  likely problems, a comparison against a baseline plan to see whether a change helped, and a
  Markdown brief (query, plan, DDL, statistics) to paste into an AI assistant.
- Restore a `.bacpac`, PostgreSQL dump or MySQL dump into a new database.

## Install

Download a package from the [Releases](../../releases) page and follow
[docs/installing.md](./docs/installing.md) (also included in each package as `INSTALL.md`).

## Build from source

Requires the .NET 11 SDK.

```sh
dotnet run --project src/DataUi.App
dotnet test --project tests/DataUi.Tests
```

More in [docs/development.md](./docs/development.md). Contributors and AI agents: start with
[AGENTS.md](./AGENTS.md).

## Licence

MIT; see [LICENSE](./LICENSE). Bundled fonts, icons and libraries are under their own licences;
see [THIRD-PARTY-NOTICES.md](./THIRD-PARTY-NOTICES.md).
