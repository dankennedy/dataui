using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Schema;
using DataUi.Core.Storage;
using Microsoft.Data.Sqlite;

namespace DataUi.Storage;

/// <summary>
/// The per-user SQLite database holding connection profiles, cached introspection and query
/// history (decision 0007). Each call opens a pooled connection, so the store is safe to use from
/// any thread.
/// </summary>
/// <summary>A history entry with the name of its connection, or null if the connection was deleted.</summary>
public sealed record HistorySearchResult(QueryHistoryEntry Entry, string? ConnectionName);

public sealed class LocalStore : IConnectionStore, ISchemaCache, IQueryHistoryStore
{
    // Stored instead of NULL so (connection, database, schema, name) can be a primary key.
    private const string NoSchema = "";

    private readonly string connectionString;

    private LocalStore(string databasePath)
    {
        DatabasePath = databasePath;
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
        }.ToString();
    }

    public string DatabasePath { get; }

    public static async Task<LocalStore> OpenAsync(string databasePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        var store = new LocalStore(databasePath);
        await LocalStoreSchema.UpgradeAsync(store.connectionString, cancellationToken).ConfigureAwait(false);
        return store;
    }

    public async Task<IReadOnlyList<ConnectionProfile>> GetConnectionsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(connection, "SELECT profile_json FROM connection ORDER BY folder, name COLLATE NOCASE");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var profiles = new List<ConnectionProfile>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (JsonSerializer.Deserialize(reader.GetString(0), StoreJsonContext.Default.ConnectionProfile) is { } profile)
            {
                profiles.Add(profile);
            }
        }

        return profiles;
    }

    public async Task SaveConnectionAsync(ConnectionProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            """
            INSERT INTO connection (id, name, folder, profile_json, updated_at)
            VALUES ($id, $name, $folder, $json, $updated)
            ON CONFLICT (id) DO UPDATE SET
                name = excluded.name, folder = excluded.folder,
                profile_json = excluded.profile_json, updated_at = excluded.updated_at
            """);
        command.Parameters.AddWithValue("$id", Key(profile.Id));
        command.Parameters.AddWithValue("$name", profile.Name);
        command.Parameters.AddWithValue("$folder", (object?)profile.Folder ?? DBNull.Value);
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(profile, StoreJsonContext.Default.ConnectionProfile));
        command.Parameters.AddWithValue("$updated", Timestamp(DateTimeOffset.Now));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteConnectionAsync(Guid connectionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var table in new[] { "cached_table_item", "cached_relationship", "cached_column", "cached_object", "cached_schema", "cached_database_list", "connection" })
        {
            var keyColumn = table == "connection" ? "id" : "connection_id";
            await using var command = Command(connection, $"DELETE FROM {table} WHERE {keyColumn} = $id", transaction);
            command.Parameters.AddWithValue("$id", Key(connectionId));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<DatabaseList?> GetDatabasesAsync(Guid connectionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(connection, "SELECT names_json, loaded_at FROM cached_database_list WHERE connection_id = $id");
        command.Parameters.AddWithValue("$id", Key(connectionId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var names = JsonSerializer.Deserialize(reader.GetString(0), StoreJsonContext.Default.StringArray) ?? [];
        return new DatabaseList(names, ParseTimestamp(reader.GetString(1)));
    }

    public async Task SaveDatabasesAsync(Guid connectionId, DatabaseList databases, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(databases);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            """
            INSERT INTO cached_database_list (connection_id, names_json, loaded_at) VALUES ($id, $names, $loaded)
            ON CONFLICT (connection_id) DO UPDATE SET names_json = excluded.names_json, loaded_at = excluded.loaded_at
            """);
        command.Parameters.AddWithValue("$id", Key(connectionId));
        command.Parameters.AddWithValue("$names", JsonSerializer.Serialize([.. databases.Databases], StoreJsonContext.Default.StringArray));
        command.Parameters.AddWithValue("$loaded", Timestamp(databases.LoadedAt));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<DatabaseSchema?> GetSchemaAsync(Guid connectionId, string database, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        DateTimeOffset loadedAt;
        await using (var command = Command(connection, "SELECT loaded_at FROM cached_schema WHERE connection_id = $id AND database = $db"))
        {
            command.Parameters.AddWithValue("$id", Key(connectionId));
            command.Parameters.AddWithValue("$db", database);
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not string loaded)
            {
                return null;
            }

            loadedAt = ParseTimestamp(loaded);
        }

        var columns = new Dictionary<(string Schema, string Name), List<SchemaColumn>>();
        await using (var command = Command(
            connection,
            """
            SELECT schema_name, object_name, name, data_type, is_nullable, ordinal, is_primary_key FROM cached_column
            WHERE connection_id = $id AND database = $db ORDER BY schema_name, object_name, ordinal
            """))
        {
            command.Parameters.AddWithValue("$id", Key(connectionId));
            command.Parameters.AddWithValue("$db", database);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var key = (reader.GetString(0), reader.GetString(1));
                if (!columns.TryGetValue(key, out var list))
                {
                    list = [];
                    columns.Add(key, list);
                }

                list.Add(new SchemaColumn(reader.GetString(2), reader.GetString(3), reader.GetBoolean(4), reader.GetInt32(5)) { IsPrimaryKey = reader.GetBoolean(6) });
            }
        }

        var objects = new List<SchemaObject>();
        await using (var command = Command(
            connection,
            "SELECT schema_name, name, kind FROM cached_object WHERE connection_id = $id AND database = $db ORDER BY schema_name, name COLLATE NOCASE"))
        {
            command.Parameters.AddWithValue("$id", Key(connectionId));
            command.Parameters.AddWithValue("$db", database);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var schema = reader.GetString(0);
                var name = reader.GetString(1);
                objects.Add(new SchemaObject(
                    schema == NoSchema ? null : schema,
                    name,
                    (SchemaObjectKind)reader.GetInt32(2),
                    columns.TryGetValue((schema, name), out var list) ? list : []));
            }
        }

        var relationships = new List<SchemaRelationship>();
        await using (var command = Command(
            connection,
            """
            SELECT name, from_schema, from_table, from_columns_json, to_schema, to_table, to_columns_json
            FROM cached_relationship WHERE connection_id = $id AND database = $db
            """))
        {
            command.Parameters.AddWithValue("$id", Key(connectionId));
            command.Parameters.AddWithValue("$db", database);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                relationships.Add(new SchemaRelationship(
                    reader.GetString(0),
                    NullIfNoSchema(reader.GetString(1)),
                    reader.GetString(2),
                    JsonSerializer.Deserialize(reader.GetString(3), StoreJsonContext.Default.StringArray) ?? [],
                    NullIfNoSchema(reader.GetString(4)),
                    reader.GetString(5),
                    JsonSerializer.Deserialize(reader.GetString(6), StoreJsonContext.Default.StringArray) ?? []));
            }
        }

        var tableItems = new List<TableItem>();
        await using (var command = Command(
            connection,
            """
            SELECT schema_name, table_name, name, kind, type, columns, detail FROM cached_table_item
            WHERE connection_id = $id AND database = $db ORDER BY kind, name COLLATE NOCASE
            """))
        {
            command.Parameters.AddWithValue("$id", Key(connectionId));
            command.Parameters.AddWithValue("$db", database);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                tableItems.Add(new TableItem(
                    NullIfNoSchema(reader.GetString(0)), reader.GetString(1), reader.GetString(2), (TableItemKind)reader.GetInt32(3),
                    reader.GetString(4), reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
            }
        }

        return new DatabaseSchema(database, objects, loadedAt) { Relationships = relationships, TableItems = tableItems };
    }

    private static string? NullIfNoSchema(string schema) => schema == NoSchema ? null : schema;

    public async Task SaveSchemaAsync(Guid connectionId, DatabaseSchema schema, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var id = Key(connectionId);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        foreach (var table in new[] { "cached_table_item", "cached_relationship", "cached_column", "cached_object", "cached_schema" })
        {
            await using var delete = Command(connection, $"DELETE FROM {table} WHERE connection_id = $id AND database = $db", transaction);
            delete.Parameters.AddWithValue("$id", id);
            delete.Parameters.AddWithValue("$db", schema.Database);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var insert = Command(connection, "INSERT INTO cached_schema (connection_id, database, loaded_at) VALUES ($id, $db, $loaded)", transaction))
        {
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$db", schema.Database);
            insert.Parameters.AddWithValue("$loaded", Timestamp(schema.LoadedAt));
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // One prepared command per table, re-bound per row: large schemas insert in milliseconds.
        await using var insertObject = Command(
            connection,
            "INSERT OR REPLACE INTO cached_object (connection_id, database, schema_name, name, kind) VALUES ($id, $db, $schema, $name, $kind)",
            transaction);
        var objectSchema = insertObject.Parameters.Add("$schema", SqliteType.Text);
        var objectName = insertObject.Parameters.Add("$name", SqliteType.Text);
        var objectKind = insertObject.Parameters.Add("$kind", SqliteType.Integer);
        insertObject.Parameters.AddWithValue("$id", id);
        insertObject.Parameters.AddWithValue("$db", schema.Database);

        await using var insertColumn = Command(
            connection,
            """
            INSERT OR REPLACE INTO cached_column (connection_id, database, schema_name, object_name, name, data_type, is_nullable, ordinal, is_primary_key)
            VALUES ($id, $db, $schema, $object, $name, $type, $nullable, $ordinal, $primary)
            """,
            transaction);
        var columnSchema = insertColumn.Parameters.Add("$schema", SqliteType.Text);
        var columnObject = insertColumn.Parameters.Add("$object", SqliteType.Text);
        var columnName = insertColumn.Parameters.Add("$name", SqliteType.Text);
        var columnType = insertColumn.Parameters.Add("$type", SqliteType.Text);
        var columnNullable = insertColumn.Parameters.Add("$nullable", SqliteType.Integer);
        var columnOrdinal = insertColumn.Parameters.Add("$ordinal", SqliteType.Integer);
        var columnPrimary = insertColumn.Parameters.Add("$primary", SqliteType.Integer);
        insertColumn.Parameters.AddWithValue("$id", id);
        insertColumn.Parameters.AddWithValue("$db", schema.Database);

        foreach (var item in schema.Objects)
        {
            objectSchema.Value = item.Schema ?? NoSchema;
            objectName.Value = item.Name;
            objectKind.Value = (int)item.Kind;
            await insertObject.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            foreach (var column in item.Columns)
            {
                columnSchema.Value = item.Schema ?? NoSchema;
                columnObject.Value = item.Name;
                columnName.Value = column.Name;
                columnType.Value = column.DataType;
                columnNullable.Value = column.IsNullable ? 1 : 0;
                columnOrdinal.Value = column.Ordinal;
                columnPrimary.Value = column.IsPrimaryKey ? 1 : 0;
                await insertColumn.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await using var insertRelationship = Command(
            connection,
            """
            INSERT OR REPLACE INTO cached_relationship
                (connection_id, database, name, from_schema, from_table, from_columns_json, to_schema, to_table, to_columns_json)
            VALUES ($id, $db, $name, $fromSchema, $fromTable, $fromColumns, $toSchema, $toTable, $toColumns)
            """,
            transaction);
        insertRelationship.Parameters.AddWithValue("$id", id);
        insertRelationship.Parameters.AddWithValue("$db", schema.Database);
        var relationshipName = insertRelationship.Parameters.Add("$name", SqliteType.Text);
        var fromSchema = insertRelationship.Parameters.Add("$fromSchema", SqliteType.Text);
        var fromTable = insertRelationship.Parameters.Add("$fromTable", SqliteType.Text);
        var fromColumns = insertRelationship.Parameters.Add("$fromColumns", SqliteType.Text);
        var toSchema = insertRelationship.Parameters.Add("$toSchema", SqliteType.Text);
        var toTable = insertRelationship.Parameters.Add("$toTable", SqliteType.Text);
        var toColumns = insertRelationship.Parameters.Add("$toColumns", SqliteType.Text);
        foreach (var relationship in schema.Relationships.Where(relationship => !relationship.IsInferred))
        {
            relationshipName.Value = relationship.Name;
            fromSchema.Value = relationship.FromSchema ?? NoSchema;
            fromTable.Value = relationship.FromTable;
            fromColumns.Value = JsonSerializer.Serialize([.. relationship.FromColumns], StoreJsonContext.Default.StringArray);
            toSchema.Value = relationship.ToSchema ?? NoSchema;
            toTable.Value = relationship.ToTable;
            toColumns.Value = JsonSerializer.Serialize([.. relationship.ToColumns], StoreJsonContext.Default.StringArray);
            await insertRelationship.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var insertItem = Command(
            connection,
            """
            INSERT OR REPLACE INTO cached_table_item (connection_id, database, schema_name, table_name, kind, name, type, columns, detail)
            VALUES ($id, $db, $schema, $table, $kind, $name, $type, $columns, $detail)
            """,
            transaction);
        insertItem.Parameters.AddWithValue("$id", id);
        insertItem.Parameters.AddWithValue("$db", schema.Database);
        var itemSchema = insertItem.Parameters.Add("$schema", SqliteType.Text);
        var itemTable = insertItem.Parameters.Add("$table", SqliteType.Text);
        var itemKind = insertItem.Parameters.Add("$kind", SqliteType.Integer);
        var itemName = insertItem.Parameters.Add("$name", SqliteType.Text);
        var itemType = insertItem.Parameters.Add("$type", SqliteType.Text);
        var itemColumns = insertItem.Parameters.Add("$columns", SqliteType.Text);
        var itemDetail = insertItem.Parameters.Add("$detail", SqliteType.Text);
        foreach (var item in schema.TableItems)
        {
            itemSchema.Value = item.Schema ?? NoSchema;
            itemTable.Value = item.Table;
            itemKind.Value = (int)item.Kind;
            itemName.Value = item.Name;
            itemType.Value = item.Type;
            itemColumns.Value = item.Columns;
            itemDetail.Value = item.Detail ?? (object)DBNull.Value;
            await insertItem.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<long> AddAsync(QueryHistoryEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            """
            INSERT INTO query_history (connection_id, database, sql, started_at, duration_ms, rows_fetched, status, error)
            VALUES ($connection, $db, $sql, $started, $duration, $rows, $status, $error)
            RETURNING id
            """);
        command.Parameters.AddWithValue("$connection", Key(entry.ConnectionId));
        command.Parameters.AddWithValue("$db", (object?)entry.Database ?? DBNull.Value);
        command.Parameters.AddWithValue("$sql", entry.Sql);
        command.Parameters.AddWithValue("$started", Timestamp(entry.StartedAt));
        command.Parameters.AddWithValue("$duration", (long)entry.Duration.TotalMilliseconds);
        command.Parameters.AddWithValue("$rows", entry.RowsFetched);
        command.Parameters.AddWithValue("$status", (int)entry.Status);
        command.Parameters.AddWithValue("$error", (object?)entry.ErrorMessage ?? DBNull.Value);
        return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async Task CompleteAsync(
        long id, string? database, TimeSpan duration, long rowsFetched, ExecutionStatus status, string? errorMessage, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            """
            UPDATE query_history
            SET database = coalesce($db, database), duration_ms = $duration, rows_fetched = $rows, status = $status, error = $error
            WHERE id = $id
            """);
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$db", (object?)database ?? DBNull.Value);
        command.Parameters.AddWithValue("$duration", (long)duration.TotalMilliseconds);
        command.Parameters.AddWithValue("$rows", rowsFetched);
        command.Parameters.AddWithValue("$status", (int)status);
        command.Parameters.AddWithValue("$error", (object?)errorMessage ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<QueryHistoryEntry>> GetRecentAsync(int count, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            """
            SELECT id, connection_id, database, sql, started_at, duration_ms, rows_fetched, status, error
            FROM query_history ORDER BY id DESC LIMIT $count
            """);
        command.Parameters.AddWithValue("$count", count);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var entries = new List<QueryHistoryEntry>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            entries.Add(new QueryHistoryEntry(
                Guid.ParseExact(reader.GetString(1), "N"),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                ParseTimestamp(reader.GetString(4)),
                TimeSpan.FromMilliseconds(reader.GetInt64(5)),
                reader.GetInt64(6),
                (ExecutionStatus)reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetString(8))
            {
                Id = reader.GetInt64(0),
            });
        }

        return entries;
    }

    /// <summary>
    /// History started in [<paramref name="from"/>, <paramref name="to"/>), newest first, with the
    /// connection's current name (null once deleted). Every word of <paramref name="text"/> must
    /// appear in the SQL or the connection name. A query run again on the same connection is listed
    /// once, at its latest run. With <paramref name="connectionIds"/>, only those connections' history.
    /// </summary>
    public async Task<IReadOnlyList<HistorySearchResult>> SearchHistoryAsync(
        string? text, DateTimeOffset from, DateTimeOffset to, int limit,
        IReadOnlyCollection<Guid>? connectionIds = null, CancellationToken cancellationToken = default)
    {
        var words = (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var connections = connectionIds?.Select(Key).ToArray();
        var filter = new StringBuilder("julianday(h.started_at) >= julianday($from) AND julianday(h.started_at) < julianday($to)");
        if (connections is not null)
        {
            filter.Append(connections.Length == 0
                ? " AND 0"
                : $" AND h.connection_id IN ({string.Join(", ", connections.Select((_, index) => $"$c{index}"))})");
        }

        for (var index = 0; index < words.Length; index++)
        {
            filter.Append(CultureInfo.InvariantCulture, $" AND (h.sql LIKE $w{index} ESCAPE '\\' OR c.name LIKE $w{index} ESCAPE '\\')");
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            $"""
            SELECT h.id, h.connection_id, h.database, h.sql, h.started_at, h.duration_ms, h.rows_fetched, h.status, h.error, c.name
            FROM query_history h LEFT JOIN connection c ON c.id = h.connection_id
            WHERE h.id IN (
                SELECT MAX(h.id) FROM query_history h LEFT JOIN connection c ON c.id = h.connection_id
                WHERE {filter}
                GROUP BY h.connection_id, h.sql)
            ORDER BY h.id DESC
            LIMIT $limit
            """);
        command.Parameters.AddWithValue("$from", Timestamp(from));
        command.Parameters.AddWithValue("$to", Timestamp(to));
        command.Parameters.AddWithValue("$limit", limit);
        for (var index = 0; index < (connections?.Length ?? 0); index++)
        {
            command.Parameters.AddWithValue($"$c{index}", connections![index]);
        }

        for (var index = 0; index < words.Length; index++)
        {
            var escaped = words[index].Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
            command.Parameters.AddWithValue($"$w{index}", $"%{escaped}%");
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<HistorySearchResult>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var entry = new QueryHistoryEntry(
                Guid.ParseExact(reader.GetString(1), "N"),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                ParseTimestamp(reader.GetString(4)),
                TimeSpan.FromMilliseconds(reader.GetInt64(5)),
                reader.GetInt64(6),
                (ExecutionStatus)reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetString(8))
            {
                Id = reader.GetInt64(0),
            };
            results.Add(new HistorySearchResult(entry, reader.IsDBNull(9) ? null : reader.GetString(9)));
        }

        return results;
    }

    public async Task<int> DeleteHistoryBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        // started_at keeps the local offset it was recorded with, so compare instants, not text.
        await using var command = Command(connection, "DELETE FROM query_history WHERE julianday(started_at) < julianday($cutoff)");
        command.Parameters.AddWithValue("$cutoff", Timestamp(cutoff));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }

    private static string Key(Guid id) => id.ToString("N");

    private static string Timestamp(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}

[JsonSourceGenerationOptions(WriteIndented = false, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ConnectionProfile))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class StoreJsonContext : JsonSerializerContext;
