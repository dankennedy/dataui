# 0019. Distribution: GitHub Releases with self-contained packages

- **Status:** Accepted
- **Date:** 2026-12-03

## Context

The owner wants the smallest, most convenient way to install DataUi on another machine, starting
with an Ubuntu 24.04 laptop.

## Decision

- **Self-contained single file** per platform (.NET runtime included, compressed): about 57 MB,
  51 MB as a Linux `.tar.gz`. Not trimmed: SqlClient reports about 85 trimming warnings, so
  trimming needs its own testing first.
- **GitHub Releases** on the private repository, built by `.github/workflows/release.yml` when a
  `v*` tag is pushed. The app tests run first on Windows; packaging runs on Ubuntu 24.04 so the
  Linux archive keeps its executable bit. A manual run builds the packages without releasing.
- **Per-user install scripts**, no root or administrator rights: `install.sh` (into
  `~/.local/opt/dataui`, a `dataui` command and an applications-menu entry, and it reports any
  missing libraries) and `install.ps1` (into `%LOCALAPPDATA%\Programs\DataUi` with a Start menu
  shortcut). Instructions: `docs/installing.md`, shipped in each package as `INSTALL.md`.
- **Connections move by Export and Import connections** (JSON, no secrets). Secrets are in each
  OS's secure store and never travel.
- **Deferred:** macOS packages (an app bundle and signing), code signing on Windows, and
  automatic updates (Velopack is the candidate).

## Consequences

- Windows SmartScreen warns about the unsigned executable when it is run directly.
- Each release downloads in full; there are no delta updates.
