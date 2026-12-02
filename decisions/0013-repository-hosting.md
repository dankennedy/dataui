# 0013: Repository hosting

- **Status:** Accepted
- **Date:** 2026-12-02 (owner)

## Decision

- Private GitHub repository `dankennedy/dataui`, default branch `main`.
- Commits in this repository use the owner's personal identity, set in the repository's local git
  config (not the machine's global, work identity).

## Consequences

Agents committing here must check `git config user.email` shows the personal address before
committing.
