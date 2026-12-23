using Microsoft.Data.Sqlite;

namespace DataUi.Storage;

/// <summary>
/// Ordered schema upgrades tracked with <c>PRAGMA user_version</c>. Append new steps; never edit
/// a step that has shipped.
/// </summary>
internal static class LocalStoreSchema
{
    private static readonly string[] Steps =
    [
        """
        CREATE TABLE IF NOT EXISTS connection (
            id TEXT NOT NULL PRIMARY KEY,
            name TEXT NOT NULL,
            folder TEXT NULL,
            profile_json TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS cached_database_list (
            connection_id TEXT NOT NULL PRIMARY KEY,
            names_json TEXT NOT NULL,
            loaded_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS cached_schema (
            connection_id TEXT NOT NULL,
            database TEXT NOT NULL,
            loaded_at TEXT NOT NULL,
            PRIMARY KEY (connection_id, database)
        );

        CREATE TABLE IF NOT EXISTS cached_object (
            connection_id TEXT NOT NULL,
            database TEXT NOT NULL,
            schema_name TEXT NOT NULL,
            name TEXT NOT NULL,
            kind INTEGER NOT NULL,
            PRIMARY KEY (connection_id, database, schema_name, name)
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS cached_column (
            connection_id TEXT NOT NULL,
            database TEXT NOT NULL,
            schema_name TEXT NOT NULL,
            object_name TEXT NOT NULL,
            name TEXT NOT NULL,
            data_type TEXT NOT NULL,
            is_nullable INTEGER NOT NULL,
            ordinal INTEGER NOT NULL,
            PRIMARY KEY (connection_id, database, schema_name, object_name, name)
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS query_history (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            connection_id TEXT NOT NULL,
            database TEXT NULL,
            sql TEXT NOT NULL,
            started_at TEXT NOT NULL,
            duration_ms INTEGER NOT NULL,
            rows_fetched INTEGER NOT NULL,
            status INTEGER NOT NULL,
            error TEXT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_query_history_connection ON query_history (connection_id, id);
        """,

        // Keys and relationships (2026-12-03). Cached schemas lack them, so they are dropped and
        // re-read from the server when next expanded.
        """
        ALTER TABLE cached_column ADD COLUMN is_primary_key INTEGER NOT NULL DEFAULT 0;

        CREATE TABLE IF NOT EXISTS cached_relationship (
            connection_id TEXT NOT NULL,
            database TEXT NOT NULL,
            name TEXT NOT NULL,
            from_schema TEXT NOT NULL,
            from_table TEXT NOT NULL,
            from_columns_json TEXT NOT NULL,
            to_schema TEXT NOT NULL,
            to_table TEXT NOT NULL,
            to_columns_json TEXT NOT NULL,
            PRIMARY KEY (connection_id, database, from_schema, from_table, name)
        ) WITHOUT ROWID;

        DELETE FROM cached_column;
        DELETE FROM cached_object;
        DELETE FROM cached_schema;
        """,

        // Indexes, keys and constraints (2026-12-23). Cached schemas lack them, so they are dropped
        // and re-read from the server when next expanded.
        """
        CREATE TABLE IF NOT EXISTS cached_table_item (
            connection_id TEXT NOT NULL,
            database TEXT NOT NULL,
            schema_name TEXT NOT NULL,
            table_name TEXT NOT NULL,
            kind INTEGER NOT NULL,
            name TEXT NOT NULL,
            type TEXT NOT NULL,
            columns TEXT NOT NULL,
            detail TEXT NULL,
            PRIMARY KEY (connection_id, database, schema_name, table_name, kind, name)
        ) WITHOUT ROWID;

        DELETE FROM cached_relationship;
        DELETE FROM cached_column;
        DELETE FROM cached_object;
        DELETE FROM cached_schema;
        """,
    ];

    public static async Task UpgradeAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using (var wal = connection.CreateCommand())
        {
            // WAL lets explorer reads proceed while history and cache writes happen.
            wal.CommandText = "PRAGMA journal_mode = WAL;";
            await wal.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        long version;
        await using (var read = connection.CreateCommand())
        {
            read.CommandText = "PRAGMA user_version;";
            version = (long)(await read.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0L);
        }

        for (var step = (int)version; step < Steps.Length; step++)
        {
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"{Steps[step]}\nPRAGMA user_version = {step + 1};";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
