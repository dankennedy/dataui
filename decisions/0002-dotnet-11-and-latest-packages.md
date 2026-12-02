# 0002: .NET 11 and the latest stable packages

- **Status:** Accepted
- **Date:** 2026-12-02 (owner)

## Context

The owner asked for C# on .NET 11 with the latest versions of all libraries.

## Decision

- Target `net11.0`, C# `latest`. The SDK is pinned in `global.json` and rolls forward within
  feature bands.
- Every package uses its latest stable version, set only in `Directory.Packages.props`.
- A package may be held below latest only with a comment beside its version saying why and what
  unblocks it.

## Holds in force

| Package | Held at | Latest | Why | Unblocked when |
|---|---|---|---|---|
| xunit.v3 | 3.2.2 | 4.0.3 | Avalonia.Headless.XUnit 12.2.1 is compiled against xunit v3 3.x; on 4.x test discovery throws `MissingMethodException` | An Avalonia.Headless.XUnit release built against xunit v3 4.x |
| BenchmarkDotNet | 0.16.0-preview.2 (ahead of stable) | 0.15.8 | 0.15.8 fails at startup on .NET 11 ("GetRuntimeVersion not implemented for NotRecognized") | A stable release that recognises .NET 11 |

## Consequences

Upgrades are routine work: bump in one file, build (warnings are errors), run the headless tests.
