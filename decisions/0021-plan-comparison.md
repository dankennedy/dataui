# 0021. Comparing a plan with a baseline

- **Status:** Accepted
- **Date:** 2026-12-04

## Context

The owner wants to capture a plan, change the query (or its indexes) in another console, and see
whether the new plan is an improvement. Builds on decision 0020.

## Decision

- **One baseline for the whole app.** "Set as baseline" on any Plan tab keeps that plan, and every
  other Plan tab, in any console, compares itself with it until the baseline is cleared or
  replaced. There is no history of baselines.
- **The verdict follows the most telling figure both plans have:** elapsed time, then pages read
  (SQL Server logical reads, PostgreSQL shared buffers), then rows read, then estimated cost.
  Changes under 10% count as about the same. Without any of these (SQLite) it follows how tables
  are reached, weighting scans above lookups above seeks.
- **The comparison also shows:**
  - the figures side by side, including scans, lookups and finding counts;
  - each table's access before and after;
  - findings resolved and new, matched by title. Cost-share notes are left out, since every plan
    has a most expensive operator.
- **Caveats are shown, not hidden:** different engines make costs not comparable, and comparing an
  estimated plan with an actual one compares only estimated figures.
- **Copy comparison for AI** builds one brief: a request to judge the change, the comparison, then
  both full plan briefs. Like decision 0020, it is unredacted.

## Consequences

- Operators are not matched one to one: tree diffs are fragile when a rewrite reshapes the plan,
  and per-table access with totals answers "did it help" more reliably.
- Timings vary between runs and with caching. The 10% threshold absorbs small noise only; the
  brief asks the assistant to consider whether the comparison was fair.
