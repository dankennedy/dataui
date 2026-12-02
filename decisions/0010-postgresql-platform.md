# 0010: PostgreSQL platform

- **Status:** Accepted
- **Date:** 2026-12-02 (owner: "add postgres support now")

## Decision

PostgreSQL joins the built-in platforms through `DataUi.Platforms.PostgreSql` (Npgsql), with
username/password authentication, schemas in the explorer, and notices (`RAISE NOTICE`) in Messages.

- A PostgreSQL session is bound to one database. Changing a console's database reopens the session
  and warns that its state was reset (`SupportsChangeDatabase = false`), instead of Npgsql's silent
  reopen.
- The explorer leaves out system schemas (`pg_*`, `information_schema`), partitions and functions
  owned by extensions.

## Consequences

- Until statements are split (phase 2), a multi-statement run is sent as one batch, which
  PostgreSQL executes as one implicit transaction: statements that refuse to run inside a
  transaction (`CREATE DATABASE`, `VACUUM`, `CREATE INDEX CONCURRENTLY`) must be run on their own.
- Entra authentication for Azure Database for PostgreSQL was added in decision 0014.
