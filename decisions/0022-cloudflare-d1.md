# 0022: Cloudflare D1 over its REST API

- **Status:** Accepted
- **Date:** 2026-12-28 (owner)

## Context

D1 is SQLite hosted by Cloudflare. It has no wire protocol: outside a Worker it is reached only
through Cloudflare's REST API, with a bearer token.

## Decision

- **A small ADO.NET driver** in `DataUi.Platforms.CloudflareD1` over the `/raw` endpoint, so sessions,
  the grid, export, plans and introspection work unchanged. `/raw` is used rather than `/query`
  because it keeps duplicate column names and the columns of an empty result.
- **`SqliteDialectPlatformBase`** in Core holds the introspection SQL and plans SQLite and D1 share.
- **Three ways to sign in:**
  - *Cloudflare login*: the token of `wrangler login`, read with `wrangler auth token --json`, which
    Cloudflare documents for this and which renews it. Kept in memory, and asked for again when
    Cloudflare rejects it. An optional Wrangler profile picks between accounts.
  - *API token*: kept in the OS secure store.
  - *Connection string*: `AccountId=…;Database=…;ApiToken=…`. Cloudflare defines none, so the format
    is ours. It holds the token, so the whole string is stored as the secret.
- The account may be left out when the credential can see only one.

## Not chosen

- **The `cf` CLI's login:** version 1.4 has no command that shares it, and its stored file is
  undocumented and may be encrypted.
- **Our own OAuth sign-in:** Cloudflare supports it for desktop apps, but the owner must register a
  client first (Q-45). It would be another `ICloudflareLogin`.

## Consequences

- Every run is its own request: PRAGMAs and temporary tables do not last to the next, and
  `BEGIN`/`COMMIT` are refused.
- D1 sends a result whole (up to 50 MB), so rows do not stream, and the row limit does not reduce
  what is read or billed.
- Cancelling drops the request; D1 may still finish the statement.
- Integers beyond 2^53 lose precision in D1's own JSON.
