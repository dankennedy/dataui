# 0014: Entra sign-in for PostgreSQL and MySQL; port shown; 500-row default

- **Status:** Accepted
- **Date:** 2026-12-02 (owner)

## Decision

- **Entra for Azure Database for PostgreSQL and MySQL.** Both platforms offer Entra interactive and
  Azure CLI credential alongside username/password. The access token for
  `https://ossrdbms-aad.database.windows.net/.default` is sent as the password, and TLS is forced
  whatever the connection's encryption setting (MySQL sends it through the cleartext plugin, which
  MySqlConnector only allows over TLS). The username is required: it is the database user the Entra
  identity or group maps to, and doubles as the login hint for interactive sign-in.
- **One token source.** `DataUi.Identity` holds `EntraTokenProvider`, behind
  `IAccessTokenSource` in Core; SQL Server, PostgreSQL and MySQL all use it. One interactive sign-in
  per connection serves every scope; tokens are cached per scope until five minutes before expiry.
- **Port shown with its default.** The connection dialog fills the port with the platform's default
  (1433, 5432, 3306) and follows platform changes until the user types their own.
- **Default row limit is 500** (was 200). The selector offers 500, 1,000, 10,000, 100,000 and All.
- A platform change in the dialog resets authentication to that platform's usual kind.

## Consequences

- Each Entra token yields a distinct connection string, so pooled connections roll over hourly.
- Container tests prove the wiring with a fake token source and a database user whose password is
  the "token"; real Entra sign-in is still checked by hand.
