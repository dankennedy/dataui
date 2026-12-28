using System.Data.Common;
using DataUi.Core.Connections;
using DataUi.Core.Platforms;
using Microsoft.Data.Sqlite;

namespace DataUi.Platforms.Sqlite;

public sealed class SqlitePlatform : SqliteDialectPlatformBase
{
    public override DatabasePlatformKind Kind => DatabasePlatformKind.Sqlite;

    public override string DisplayName => "SQLite";

    public override IReadOnlyList<AuthenticationKind> AuthenticationKinds { get; } = [AuthenticationKind.None];

    public override bool IsFileBased => true;

    protected override string DatabasesSql => "SELECT name FROM pragma_database_list ORDER BY seq";

    public override async Task<DbConnection> OpenAsync(
        ConnectionProfile profile, string? database, string? password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(profile.FilePath))
        {
            throw new InvalidOperationException($"Connection '{profile.Name}' has no SQLite file.");
        }

        if (!File.Exists(profile.FilePath))
        {
            // Opening a mistyped path would otherwise silently create an empty database.
            throw new FileNotFoundException($"SQLite file not found: {profile.FilePath}", profile.FilePath);
        }

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = profile.FilePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = true,
            DefaultTimeout = 0,
        }.ToString());

        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // Microsoft.Data.Sqlite checks its token only between steps, so one long step (a large
    // aggregate) would run to the end; sqlite3_interrupt is safe to call from another thread.
    public override void Interrupt(DbConnection connection)
    {
        if (connection is SqliteConnection { Handle: { } handle })
        {
            SQLitePCL.raw.sqlite3_interrupt(handle);
        }
    }

    public override string DescribeError(Exception exception) =>
        exception is SqliteException sqlite
            ? $"SQLite error {sqlite.SqliteErrorCode}: {sqlite.Message}"
            : base.DescribeError(exception);
}
