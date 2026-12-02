# 0007: Local SQLite store

- **Status:** Accepted
- **Date:** 2026-12-02 (owner)

## Decision

The app keeps one local SQLite database per user (`dataui.db` in the per-user local app data
folder, overridable with the `DATAUI_HOME` environment variable). It holds:

- connection profiles and their folders (no secrets);
- introspection results (databases, schemas, objects, columns) per connection, so the explorer
  and later completion work immediately and offline, refreshed on demand;
- the history of executed queries (text, connection, database, start time, duration, rows,
  outcome).

Secrets (passwords, Entra authentication records) are kept out of it, in the OS secure store via
the MSAL extensions storage (DPAPI on Windows, Keychain on macOS, libsecret on Linux). Where no
secure store is available, passwords are kept in memory for the session only.

Schema changes use `PRAGMA user_version` with ordered, idempotent upgrade steps. Access is plain
`Microsoft.Data.Sqlite` with hand-written SQL: no ORM, so it stays fast and trimming/AOT friendly.

## Consequences

- Introspection results can be stale until refreshed; the explorer shows when they were loaded.
- Query history may contain sensitive SQL text; it stays local and is never synced.
