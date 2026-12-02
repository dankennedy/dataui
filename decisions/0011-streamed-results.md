# 0011: Results stream as they arrive

- **Status:** Accepted
- **Date:** 2026-12-02 (owner: "stream the results as they arrive for all result sizes")

## Decision

- Every result set streams, whatever the row limit. The session creates the result set as soon as
  the server describes its columns and tells the caller, so its tab appears (and the first result
  is selected) before any rows arrive.
- The reader thread publishes rows in batches of 500, or every 50 ms when rows trickle in.
- The console copies newly published rows into the grid's collection on a 100 ms UI timer, raising
  one change notification per batch. Avalonia's DataGrid accepts these multi-row appends
  (`StreamingGridTests`).
- Tab headers show live counts: `Result 1 (1,500…)` while fetching, `(200+)` when the limit cut it
  short, `(1,500)` when complete. Rows fetched before a cancel or error are kept.

## Consequences

- The UI never waits for a query to finish to show data, and the UI thread does a bounded amount of
  work per tick.
- Servers buffer small rows before sending (PostgreSQL about 8 KB), so very narrow results may still
  arrive in bursts; that is the server, not the app.
