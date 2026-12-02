# 0005: Repository and package sources

- **Status:** Accepted
- **Date:** 2026-12-02 (owner)

## Context

This is a personal project, and it may be built on machines whose global NuGet configuration
includes private feeds.

## Decision

- The repository belongs to the owner's personal GitHub account (`dankennedy`).
- `nuget.config` clears inherited sources and uses nuget.org only, so builds are reproducible on
  any machine and never depend on, or query, a private feed.

## Consequences

Any package must be on nuget.org.
