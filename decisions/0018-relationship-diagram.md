# 0018. Relationship diagram

- **Status:** Accepted
- **Date:** 2026-12-03

## Context

The owner wants to explore table relationships: start from a table, expand its relationships with
+/− toggles, choose how much of each table to show, auto arrange, and export the picture.

## Decision

- **A document tab**, opened from the explorer (toolbar button or "Show relationships"), one
  database per tab. Diagram tabs use the full height; the output pane is for consoles only.
- **Keys are introspected and cached** on all four platforms: primary keys and foreign keys,
  multi-column, in key order. A cache upgrade drops schemas cached without them.
- **Inferred relationships** (owner's choice): `customer_id` / `CustomerId` refers to `customer`
  or `customers` when that table has a single-column primary key of the same base type. Drawn
  dashed; a toggle hides them.
- **Expanding works both ways:** a + on each foreign-key column shows what it references, and a
  "referenced by n tables" + shows what references the table. What is visible is what expanded
  toggles reach from the tables the user added, so collapsing removes only what nothing else
  reaches.
- **Own layered layout** (Core `LayeredLayout`) rather than MSAGL: the `AutomaticGraphLayout`
  package has no licence metadata and an unverified individual owner.
- **Export:** "Copy image" puts the whole diagram on the clipboard; "Save image…" opens a Save As
  dialog suggesting `<database>.<yyyyMMdd-HHmmss>.png` and copies the saved path (owner's choice).

## Consequences

- Diagram layouts are not saved; each tab starts fresh.
- Inference can be wrong; it is shown as dashed and can be switched off.
