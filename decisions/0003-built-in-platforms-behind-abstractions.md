# 0003: Database platforms built in, behind abstractions

- **Status:** Accepted
- **Date:** 2026-12-02 (owner)

## Context

The owner does not want the database platforms to be pluggable, but does want new platforms to be
addable by following a pattern.

## Decision

- SQL Server/Azure SQL, PostgreSQL, MySQL and SQLite are compiled into the app and registered
  statically in the composition root.
- Each implements the same interfaces and base classes in `DataUi.Core` (platform, dialect,
  introspector, executor; sketched in plan 001 §4). Shared behaviour lives in base classes so a
  platform supplies only what differs.
- No plugin discovery, dynamic loading, versioned plugin contracts or isolation.

## Consequences

- Abstractions can change freely: every implementation is in this repository.
- Platform-specific features (for example SQL Server execution plans) can be exposed through
  optional capability interfaces rather than forcing every platform to stub them.
