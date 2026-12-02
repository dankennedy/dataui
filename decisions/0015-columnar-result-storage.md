# 0015: Columnar result storage

- **Status:** Accepted
- **Date:** 2026-12-02 (owner asked to optimise memory and performance, measured first)

## Context

Results were stored as one `object?[]` per row, so every number, date and GUID was boxed. Measured
with `benchmarks/DataUi.Benchmarks` on 100,000 rows x 20 mixed columns (ints, longs, decimals,
nullable dates, bool, GUID, repetitive and unique strings), with drivers allocating a fresh string
per read as real ones do:

| Storage | Retained | Bytes per row | Ingest time | Allocated |
|---|---:|---:|---:|---:|
| Row arrays (before) | 90.8 MB | 952 | 132.6 ms | 91.8 MB |
| Columnar (after) | 42.3 MB | 444 | 94.7 ms | 56.5 MB |
| Columnar + a grid handle for every row | 46.1 MB | 484 | | |

At 1,000,000 rows: 911 MB before, 421 MB after.

## Decision

- `ResultSet` stores each column in a typed buffer filled through `GetFieldValue<T>` (no boxing),
  in 4,096-value chunks (no copying on growth, nothing on the large object heap), with a null
  bitmap. Short strings are deduplicated per column until 8,192 distinct values. Other types (e.g.
  `byte[]`, `sql_variant`) are kept as objects.
- If a value does not fit its column's declared type, that column switches to boxed storage for
  the rest of the result; no value is lost. SQLite (`ValueTypesVaryByRow`) checks each value's
  actual type first, because Microsoft.Data.Sqlite otherwise converts silently (the text `'two'`
  in an INTEGER column read as `0`; caught by `ResultSetTests`).
- The grid reads values on demand through lightweight `ResultRow` handles, created lazily and
  cached. Cells are plain `TextBlock`s that format their value when assigned a row; the reflection
  binding is gone, removing our own trimming/AOT warnings.

## Consequences

- What remains per row is mostly the unique strings themselves (UTF-16). Storing strings as UTF-8
  in an arena would roughly halve that again; not done until a real workload says it matters.
- One writer thread appends and publishes; readers only see published rows (`ResultSetTests`
  covers concurrent reading).
