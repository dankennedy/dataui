# Connecting to Cloudflare D1

Choose **Cloudflare D1** as the platform, then one of three ways to sign in.

| Authentication | What you need |
|---|---|
| Cloudflare login (Wrangler) | `npm install -g wrangler`, then `wrangler login`. Wrangler must be on the PATH. The `cf` CLI's login is separate and cannot be used. |
| API token | A token from the Cloudflare dashboard (My Profile, API Tokens) with **Account, D1, Read**, or **Edit** to change data. |
| Connection string | `AccountId=<id>;Database=<name or id>;ApiToken=<token>`. The account and database are optional. |

- **Account ID** may be blank when the sign-in can use only one account. A token without permission
  to list accounts needs it.
- **Database** is the database's name (`database_name` in `wrangler.jsonc`). If blank, every database
  in the account is listed, and the only one is chosen when there is just one.
- **Wrangler profile** picks a named Wrangler sign-in, for example to keep personal and work accounts apart.

A read-only API token is the safest choice for a production database.

## Differences from a SQLite file

- Each run stands alone: PRAGMAs and temporary tables do not last, and `BEGIN`/`COMMIT` are refused.
- D1 stops a query after 30 seconds. Cancelling stops waiting for it, but a change may still be made.
- Results arrive whole. The row limit does not reduce the rows Cloudflare reads and bills, so put a
  `LIMIT` in queries on large tables.
