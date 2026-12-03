# 0008: Console sessions and the row limit

- **Status:** Accepted
- **Date:** 2026-12-02 (owner)

## Decision

- **Each console owns one database session** (one open connection), opened on first run and kept
  until the console closes, so temp tables, variables and `SET` options persist between runs.
  Consoles never share a session. Explorer introspection uses separate pooled connections.
- **A console belongs to one connection** for its life (owner, 2026-12-03): it opens on the
  connection or database selected in the explorer and offers only database and row-limit pickers.
  There is no connection picker and no empty console at startup.
- **Row limit:** each result set fetches at most **500 rows by default** (200 until decision 0014). A per-console selector
  offers larger limits and **All**. A result that hit the limit is marked as having more rows.
  Rows stream into the grid as they arrive at every limit (decision 0011).

## Consequences

- Until statement splitting lands (phase 2), a run sends the selection or whole console as one
  batch, and reaching the limit on one result set still reads (and discards) its remaining rows
  so later statements in the batch run. Once statements run individually, reaching the limit
  can cancel the statement instead.
- Changing a console's database uses `ChangeDatabase` on the open session; where the server does
  not allow it (Azure SQL Database), the session is reopened on the new database and the console
  says so.
