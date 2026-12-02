# 0009: Connection folders

- **Status:** Accepted
- **Date:** 2026-12-02 (owner)

## Decision

A connection may optionally be placed in a folder, shown as an expandable node in the explorer.
Folders nest: a connection's folder is a path such as `Azure/Prod`, and each segment is a folder
node. Connections without a folder sit at the root. Folders exist while they contain a
connection; there is no separate folder entity to manage.

No import from DataGrip: the owner recreates connections by hand (Q-25 answered).

## Consequences

Renaming or moving a folder means editing the folder field of the connections in it; a bulk
rename can come later if needed.
