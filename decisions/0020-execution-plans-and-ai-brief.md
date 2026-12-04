# 0020. Execution plans, plan checks and an AI brief

- **Status:** Accepted
- **Date:** 2026-12-04

## Context

The owner finds an AI assistant a great help with slow queries, given the execution plan. They
asked for estimated and actual plans and for a way to analyse them: table statistics, expensive
operators, data type mismatches, SARGability. The app must stay simple and not grow DataGrip's
feature set. This answers Q-36, whose default was "text output only".

## Decision

- **Capture on the console's own session**, so temp tables and SET options apply. Ctrl+L shows
  the estimated plan and Ctrl+Shift+L the actual plan, of the highlighted text or the whole
  console. A toolbar menu offers both.
  - SQL Server: `SET SHOWPLAN_XML` / `SET STATISTICS XML`, turned off again even after a failure.
  - PostgreSQL: `EXPLAIN (VERBOSE, FORMAT JSON)`, plus `ANALYZE, BUFFERS` for the actual plan.
  - MySQL: `EXPLAIN FORMAT=TREE` / `EXPLAIN ANALYZE`.
  - SQLite: `EXPLAIN QUERY PLAN`, estimated only.
  - Engines whose EXPLAIN takes one statement explain each statement. An actual plan runs
    statements without a plan (SET, CREATE TEMP TABLE); an estimated plan skips them.
- **An actual plan runs the SQL**, so it asks first when a statement changes data or schema.
- **One plan model for every engine** (Core `Plans`). Parsers are pure code, tested with fixtures.
- **Checks, not a plan viewer.** The Plan tab lists findings above an operator table (cost share,
  estimated and actual rows, executions, time), with details for the selected operator. There is
  no graphical plan; Save plan writes `.sqlplan`, which SSMS opens graphically. Platform-neutral
  rules cover:
  - engine warnings (conversions, spills, no join predicate, missing statistics);
  - missing index hints;
  - expensive operators;
  - scans that filter;
  - functions on columns, column casts and leading-wildcard LIKE;
  - repeated key lookups;
  - row estimates that start going wrong;
  - parameters compiled for other values;
  - stale or never-updated statistics.
- **AI help through a brief, not a built-in chat.** Copy for AI and Save for AI produce Markdown:
  - the request;
  - the environment;
  - the query;
  - the findings;
  - each table's DDL and statistics;
  - the operator tree;
  - the raw plan.

  It works with any assistant, and the app holds no API keys.
- **No redaction** (owner's decision, 2026-12-04). Query text, literals and parameter values go
  into the brief as they are. Save for AI is a plain Save As dialog with no redact option.

## Consequences

- Plans are not saved in history; the raw plan can be saved or copied.
- MySQL's tree names aliases, not tables. Tables are resolved through "table AS alias" in the
  statement, so an alias the regex misses loses its DDL and statistics in the brief.
- MySQL does not report when statistics were updated without access to the `mysql` schema. Its
  entries carry cardinality instead, and are never flagged as stale.
- A built-in assistant (an API key, or the app as an MCP server) stays possible later, building on
  the same brief.
