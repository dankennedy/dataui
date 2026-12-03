# Restoring databases

DataUi restores a dump into a **new** database on a connection: right-click the connection in the
explorer and choose **Restore database…**. It runs each vendor's own restore tool, signed in with
the connection's credentials. Passwords and tokens go through environment variables or short-lived
files that are deleted afterwards, never on the command line. The tool's output shows in the
dialog, and **Cancel restore** stops it.

DataUi finds each tool on the `PATH` or in its usual install folder. If it cannot, enter the tool's
full path in the dialog.

| Connection | File | Tool |
|---|---|---|
| SQL Server, Azure SQL | `.bacpac` | SqlPackage |
| PostgreSQL | plain SQL dump (`pg_dump` default) | `psql` |
| PostgreSQL | custom, directory or tar archive (`pg_dump -Fc`, `-Fd`, `-Ft`) | `pg_restore` |
| MySQL | `mysqldump` output | `mysql` |

## SQL Server and Azure SQL: SqlPackage

SqlPackage is a .NET tool, the same on every platform:

```sh
dotnet tool install -g microsoft.sqlpackage
# later: dotnet tool update -g microsoft.sqlpackage
```

It installs to `~/.dotnet/tools`, which DataUi checks. SqlPackage creates the database itself. On
Azure SQL it does so at the default service tier, which is billed; change the tier in the portal
afterwards if needed.

## PostgreSQL: psql and pg_restore

The client tools should be at least as new as the `pg_dump` that made the file.

- **Windows:** run the installer interactively and tick only **Command Line Tools** (otherwise it
  also installs a PostgreSQL server):

  ```powershell
  winget install --interactive PostgreSQL.PostgreSQL.18
  ```

  The tools go to `C:\Program Files\PostgreSQL\18\bin`, which DataUi checks.
- **macOS:** `brew install libpq` (DataUi checks `/opt/homebrew/opt/libpq/bin`), or use
  Postgres.app.
- **Linux:** `sudo apt install postgresql-client` (Debian, Ubuntu) or
  `sudo dnf install postgresql` (Fedora, RHEL).

DataUi creates the empty database first. A **plain dump** runs as written, so statements that name
roles missing on this server (`ALTER ... OWNER TO`, `GRANT`) fail and are logged while the rest
restores; tick **Stop at the first error** to stop instead. **Archives** are restored without their
owners and grants (`--no-owner --no-privileges`).

## MySQL: the mysql client

- **Windows:** `winget install Oracle.MySQL` (the client is `mysql.exe` under
  `C:\Program Files\MySQL\MySQL Server <version>\bin`, which DataUi checks).
- **macOS:** `brew install mysql-client` (DataUi checks `/opt/homebrew/opt/mysql-client/bin`).
- **Linux:** `sudo apt install mysql-client` (Ubuntu) or `default-mysql-client` (Debian).

DataUi creates the empty database first and feeds the dump to `mysql`, which understands the
`DELIMITER` lines `mysqldump` writes for procedures and triggers. Errors are logged and the restore
carries on (`--force`) unless **Stop at the first error** is ticked.

## SQLite

A SQLite database is a file: copy it, then add a connection to the copy.
