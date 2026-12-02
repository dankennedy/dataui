# Development

## Prerequisites

- .NET 11 SDK (`global.json` pins 11.0.100 and rolls forward within the feature band).
- Linux only: the usual Avalonia native dependencies (`libICE`, `libSM`, `libfontconfig`).

Package sources are restricted to nuget.org by `nuget.config`.

## Build and run

```sh
dotnet build DataUi.slnx
dotnet run --project src/DataUi.App
```

## Tests

```sh
dotnet test --project tests/DataUi.Tests
```

Tests use the Microsoft Testing Platform runner (`global.json`). UI tests are `[AvaloniaFact]`
tests that run the real app styles and views headlessly with Skia rendering;
`MainWindowTests` saves `main-window-results.png` beside the test binaries for a visual check.

**Gotcha:** if the app fails during `Application.Initialize` inside a headless test (for example a
XAML resource that cannot be resolved), xUnit records a *test case cleanup failure* rather than a
failed test, and `dotnet test` can report a pass with fewer tests than were discovered. If the
total looks short, run the test executable directly to see the error:

```sh
tests/DataUi.Tests/bin/Debug/net11.0/DataUi.Tests.exe
```

## Integration tests (SQL Server, PostgreSQL, MySQL)

`tests/DataUi.Platforms.Tests` starts `mcr.microsoft.com/mssql/server:2022-latest`, `postgres:17` and `mysql:8.4`
with Testcontainers. Docker is found through `DOCKER_HOST`; on Windows with Docker inside WSL2 and no
`DOCKER_HOST`, the fixture uses `tcp://$WSL2VM:2375`. Without Docker the tests are skipped; a
failure seeding a running container fails them.

```sh
dotnet test --project tests/DataUi.Platforms.Tests
```

Entra sign-in (interactive and Azure CLI) cannot run unattended; check it by hand against a real
Azure SQL database on each OS.

## Local data

The app keeps `dataui.db` (connections, introspection cache, query history) and, on Windows, the
DPAPI-protected `dataui.secrets` in the per-user local app data folder (`%LOCALAPPDATA%/DataUi` on
Windows). Set `DATAUI_HOME` to use another folder, for example a scratch copy while developing.

## Conventions

- Warnings are errors; analyzers run at `latest-recommended`.
- Central package management: versions only in `Directory.Packages.props`.
- Compiled bindings by default; every view declares `x:DataType`.
