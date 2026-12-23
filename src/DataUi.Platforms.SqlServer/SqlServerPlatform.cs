using System.Data.Common;
using System.Globalization;
using System.Text;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Formatting;
using DataUi.Core.Plans;
using DataUi.Core.Platforms;
using DataUi.Core.Restore;
using DataUi.Core.Schema;
using Microsoft.Data.SqlClient;

namespace DataUi.Platforms.SqlServer;

public sealed class SqlServerPlatform(IAccessTokenSource tokens) : DatabasePlatformBase
{
    public override DatabasePlatformKind Kind => DatabasePlatformKind.SqlServer;

    public override string DisplayName => "SQL Server / Azure SQL";

    public override IReadOnlyList<AuthenticationKind> AuthenticationKinds { get; } =
        [AuthenticationKind.EntraInteractive, AuthenticationKind.AzureCli, AuthenticationKind.Password];

    public override int? DefaultPort => 1433;

    public override bool HasSchemas => true;

    // Azure SQL shows only master and the current database in sys.databases unless connected to master.
    public override string? CatalogDatabase => "master";

    // On Azure SQL Database (engine edition 5) a connection is scoped to one database, so
    // HAS_DBACCESS run from master does not report access to the user databases; list them all
    // there and let opening one decide access. Elsewhere, hide databases the login cannot open.
    protected override string DatabasesSql =>
        """
        SELECT name FROM sys.databases
        WHERE state = 0
          AND (CAST(SERVERPROPERTY('EngineEdition') AS int) = 5 OR HAS_DBACCESS(name) = 1)
        ORDER BY name
        """;

    protected override string ObjectsSql =>
        """
        SELECT s.name, o.name,
               CASE o.type WHEN 'U' THEN 'T' WHEN 'V' THEN 'V' WHEN 'P' THEN 'P' WHEN 'IF' THEN 'R' WHEN 'TF' THEN 'R' ELSE 'F' END
        FROM sys.objects AS o
        JOIN sys.schemas AS s ON s.schema_id = o.schema_id
        WHERE o.is_ms_shipped = 0 AND o.type IN ('U', 'V', 'P', 'FN', 'IF', 'TF')
        """;

    protected override string PrimaryKeysSql =>
        """
        SELECT s.name, t.name, c.name
        FROM sys.indexes AS i
        JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
        JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        JOIN sys.tables AS t ON t.object_id = i.object_id
        JOIN sys.schemas AS s ON s.schema_id = t.schema_id
        WHERE i.is_primary_key = 1 AND t.is_ms_shipped = 0
        """;

    protected override string ForeignKeysSql =>
        """
        SELECT fk.name, ps.name, pt.name, pc.name, rs.name, rt.name, rc.name, fkc.constraint_column_id
        FROM sys.foreign_keys AS fk
        JOIN sys.foreign_key_columns AS fkc ON fkc.constraint_object_id = fk.object_id
        JOIN sys.tables AS pt ON pt.object_id = fkc.parent_object_id
        JOIN sys.schemas AS ps ON ps.schema_id = pt.schema_id
        JOIN sys.columns AS pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
        JOIN sys.tables AS rt ON rt.object_id = fkc.referenced_object_id
        JOIN sys.schemas AS rs ON rs.schema_id = rt.schema_id
        JOIN sys.columns AS rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
        WHERE pt.is_ms_shipped = 0
        """;

    // The display type of sys.columns AS c with sys.types AS t.
    private const string TypeNameSql =
        """
        CASE
            WHEN t.name IN ('varchar', 'char', 'varbinary', 'binary')
                THEN t.name + '(' + CASE WHEN c.max_length = -1 THEN 'max' ELSE CAST(c.max_length AS varchar(10)) END + ')'
            WHEN t.name IN ('nvarchar', 'nchar')
                THEN t.name + '(' + CASE WHEN c.max_length = -1 THEN 'max' ELSE CAST(c.max_length / 2 AS varchar(10)) END + ')'
            WHEN t.name IN ('decimal', 'numeric')
                THEN t.name + '(' + CAST(c.precision AS varchar(3)) + ',' + CAST(c.scale AS varchar(3)) + ')'
            WHEN t.name IN ('datetime2', 'time', 'datetimeoffset')
                THEN t.name + '(' + CAST(c.scale AS varchar(3)) + ')'
            ELSE t.name
        END
        """;

    protected override string TableItemsSql =>
        """
        SELECT s.name, o.name, 'I', i.name,
               CASE WHEN i.is_unique = 1 THEN 'unique ' ELSE '' END + LOWER(i.type_desc COLLATE DATABASE_DEFAULT),
               c.name + CASE WHEN ic.is_descending_key = 1 THEN ' DESC' ELSE '' END, NULL,
               CAST(ISNULL(ic.is_included_column, 0) AS int), ISNULL(ic.key_ordinal * 10000 + ic.index_column_id, 0), NULL,
               'where ' + i.filter_definition
        FROM sys.indexes AS i
        JOIN sys.objects AS o ON o.object_id = i.object_id
        JOIN sys.schemas AS s ON s.schema_id = o.schema_id
        LEFT JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
             AND (ic.key_ordinal > 0 OR ic.is_included_column = 1)
        LEFT JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE o.is_ms_shipped = 0 AND o.type IN ('U', 'V') AND i.type > 0 AND i.is_hypothetical = 0
          AND (@table IS NULL OR (s.name = @schema AND o.name = @table))
        UNION ALL
        SELECT s.name, t.name, CASE k.type WHEN 'PK' THEN 'P' ELSE 'U' END, k.name,
               CASE k.type WHEN 'PK' THEN 'primary key' ELSE 'unique key' END,
               c.name + CASE WHEN ic.is_descending_key = 1 THEN ' DESC' ELSE '' END, NULL, 0, ic.key_ordinal, NULL, NULL
        FROM sys.key_constraints AS k
        JOIN sys.tables AS t ON t.object_id = k.parent_object_id
        JOIN sys.schemas AS s ON s.schema_id = t.schema_id
        JOIN sys.index_columns AS ic ON ic.object_id = k.parent_object_id AND ic.index_id = k.unique_index_id AND ic.key_ordinal > 0
        JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE t.is_ms_shipped = 0 AND (@table IS NULL OR (s.name = @schema AND t.name = @table))
        UNION ALL
        SELECT s.name, t.name, 'F', fk.name, 'foreign key', pc.name, rc.name, 0, fkc.constraint_column_id, rs.name + '.' + rt.name,
               CASE WHEN fk.delete_referential_action = 0 THEN ''
                    ELSE 'on delete ' + LOWER(REPLACE(fk.delete_referential_action_desc COLLATE DATABASE_DEFAULT, '_', ' ')) + ' ' END
               + CASE WHEN fk.update_referential_action = 0 THEN ''
                      ELSE 'on update ' + LOWER(REPLACE(fk.update_referential_action_desc COLLATE DATABASE_DEFAULT, '_', ' ')) + ' ' END
               + CASE WHEN fk.is_disabled = 1 THEN 'disabled' WHEN fk.is_not_trusted = 1 THEN 'not trusted' ELSE '' END
        FROM sys.foreign_keys AS fk
        JOIN sys.foreign_key_columns AS fkc ON fkc.constraint_object_id = fk.object_id
        JOIN sys.tables AS t ON t.object_id = fk.parent_object_id
        JOIN sys.schemas AS s ON s.schema_id = t.schema_id
        JOIN sys.columns AS pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
        JOIN sys.tables AS rt ON rt.object_id = fk.referenced_object_id
        JOIN sys.schemas AS rs ON rs.schema_id = rt.schema_id
        JOIN sys.columns AS rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
        WHERE t.is_ms_shipped = 0 AND (@table IS NULL OR (s.name = @schema AND t.name = @table))
        UNION ALL
        SELECT s.name, t.name, 'C', k.name, 'check', c.name, NULL, 0, 0, NULL,
               k.definition + CASE WHEN k.is_disabled = 1 THEN ' disabled' WHEN k.is_not_trusted = 1 THEN ' not trusted' ELSE '' END
        FROM sys.check_constraints AS k
        JOIN sys.tables AS t ON t.object_id = k.parent_object_id
        JOIN sys.schemas AS s ON s.schema_id = t.schema_id
        LEFT JOIN sys.columns AS c ON c.object_id = k.parent_object_id AND c.column_id = k.parent_column_id
        WHERE t.is_ms_shipped = 0 AND (@table IS NULL OR (s.name = @schema AND t.name = @table))
        UNION ALL
        SELECT s.name, t.name, 'D', k.name, 'default', c.name, NULL, 0, 0, NULL, k.definition
        FROM sys.default_constraints AS k
        JOIN sys.tables AS t ON t.object_id = k.parent_object_id
        JOIN sys.schemas AS s ON s.schema_id = t.schema_id
        JOIN sys.columns AS c ON c.object_id = k.parent_object_id AND c.column_id = k.parent_column_id
        WHERE t.is_ms_shipped = 0 AND (@table IS NULL OR (s.name = @schema AND t.name = @table))
        """;

    protected override string ColumnDetailsSql =>
        $$"""
        SELECT c.name,
               {{TypeNameSql}},
               c.is_nullable, dc.definition,
               CASE WHEN ic.column_id IS NOT NULL
                    THEN 'identity(' + CAST(ic.seed_value AS varchar(40)) + ',' + CAST(ic.increment_value AS varchar(40)) + ')'
                    WHEN cc.column_id IS NOT NULL
                    THEN 'computed ' + cc.definition + CASE WHEN cc.is_persisted = 1 THEN ' persisted' ELSE '' END
                    WHEN c.is_rowguidcol = 1 THEN 'rowguidcol' END,
               c.collation_name
        FROM sys.columns AS c
        JOIN sys.types AS t ON t.user_type_id = c.user_type_id
        LEFT JOIN sys.identity_columns AS ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id
        LEFT JOIN sys.computed_columns AS cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
        LEFT JOIN sys.default_constraints AS dc ON dc.object_id = c.default_object_id
        WHERE c.object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@table))
        ORDER BY c.column_id
        """;

    protected override string ColumnsSql =>
        $$"""
        SELECT s.name, o.name, c.name,
               {{TypeNameSql}},
               c.is_nullable, c.column_id
        FROM sys.columns AS c
        JOIN sys.objects AS o ON o.object_id = c.object_id
        JOIN sys.schemas AS s ON s.schema_id = o.schema_id
        JOIN sys.types AS t ON t.user_type_id = c.user_type_id
        WHERE o.is_ms_shipped = 0 AND o.type IN ('U', 'V', 'IF', 'TF')
        """;

    // SqlPackage creates the database itself (on Azure SQL, at the default service tier). The
    // password or access token goes in a response file, never on the command line.
    public override async Task<RestorePlan> CreateRestorePlanAsync(RestoreRequest request, string? password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var profile = request.Profile;
        var host = profile.Host ?? "localhost";
        var credentials = EntraScopes.IsEntra(profile.Authentication)
            ? $"/AccessToken:{(await tokens.GetTokenAsync(profile, EntraScopes.AzureSql, cancellationToken).ConfigureAwait(false)).Token}"
            : $"/TargetUser:{profile.Username}\n/TargetPassword:{password}";
        var responseFile = WriteSecretFile(credentials + "\n", ".rsp");
        return new RestorePlan(
            request.ToolPath,
            [
                "/Action:Import",
                $"/SourceFile:{request.FilePath}",
                $"/TargetServerName:{(profile.Port is { } port ? $"{host},{port.ToString(CultureInfo.InvariantCulture)}" : host)}",
                $"/TargetDatabaseName:{request.TargetDatabase}",
                $"/TargetEncryptConnection:{(profile.Encrypt ? "Mandatory" : "Optional")}",
                $"/TargetTrustServerCertificate:{profile.TrustServerCertificate}",
                $"@{responseFile}",
            ],
            new Dictionary<string, string>(),
            StandardInput: null,
            CreateDatabaseSql: null,
            [responseFile]);
    }

    public override async Task<DbConnection> OpenAsync(
        ConnectionProfile profile, string? database, string? password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var host = profile.Host ?? "localhost";
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = profile.Port is { } port ? $"{host},{port.ToString(CultureInfo.InvariantCulture)}" : host,
            InitialCatalog = database ?? profile.Database ?? string.Empty,
            Encrypt = profile.Encrypt ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
            TrustServerCertificate = profile.TrustServerCertificate,
            ConnectTimeout = profile.ConnectTimeoutSeconds,
            ApplicationName = "DataUi",
            Pooling = true,
        };

        if (profile.Authentication == AuthenticationKind.Password)
        {
            builder.Authentication = SqlAuthenticationMethod.SqlPassword;
            builder.UserID = profile.Username ?? string.Empty;
            builder.Password = password ?? string.Empty;
        }

        var connection = new SqlConnection(builder.ConnectionString);
        if (EntraScopes.IsEntra(profile.Authentication))
        {
            connection.AccessTokenCallback = async (parameters, cancellationToken) =>
            {
                var scope = string.IsNullOrEmpty(parameters.Resource)
                    ? EntraScopes.AzureSql
                    : parameters.Resource.TrimEnd('/') + "/.default";
                var token = await tokens.GetTokenAsync(profile, scope, cancellationToken).ConfigureAwait(false);
                return new SqlAuthenticationToken(token.Token, token.ExpiresOn);
            };
        }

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

    // The text as created, so it begins CREATE VIEW / PROCEDURE / FUNCTION.
    public override async Task<string?> GetDefinitionAsync(DbConnection connection, SchemaObject schemaObject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schemaObject);
        if (schemaObject.Kind == SchemaObjectKind.Table)
        {
            await using var script = CreateCommand(connection, SqlServerTableScript.Sql);
            AddParameter(script, "@schema", schemaObject.Schema ?? "dbo");
            AddParameter(script, "@name", schemaObject.Name);
            await using var reader = await script.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            return await SqlServerTableScript.ReadAsync(reader, schemaObject.Schema ?? "dbo", schemaObject.Name, cancellationToken).ConfigureAwait(false);
        }

        await using var command = CreateCommand(connection, "SELECT OBJECT_DEFINITION(OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name)))");
        AddParameter(command, "@schema", schemaObject.Schema ?? "dbo");
        AddParameter(command, "@name", schemaObject.Name);
        return await ReadDefinitionsAsync(command, 0, cancellationToken).ConfigureAwait(false);
    }

    // SqlClient's async reads hold a lock while a batch streams messages (RAISERROR ... WITH NOWAIT),
    // and Cancel waits on it until the batch ends (dotnet/SqlClient#2536, unfixed in 8.0). On the
    // synchronous path Cancel stops the server at once. Sessions already run off the UI thread.
    public override bool ExecutesSynchronously => true;

    public override PlanSupport PlanSupport => PlanSupport.Estimated | PlanSupport.Actual;

    // SHOWPLAN_XML compiles each batch without running it; STATISTICS XML runs it and adds a plan
    // result after each statement. Either option must be set in a batch of its own.
    public override async Task<ExecutionPlan> ExplainAsync(
        DbConnection connection, string sql, PlanMode mode, Action<ExecutionMessage> onMessage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onMessage);
        var option = mode == PlanMode.Estimated ? "SHOWPLAN_XML" : "STATISTICS XML";
        await RunAndDiscardAsync(connection, $"SET {option} ON", cancellationToken).ConfigureAwait(false);
        var documents = new List<string>();
        try
        {
            foreach (var batch in SqlStatements.Split(sql, DatabasePlatformKind.SqlServer))
            {
                await using var command = CreateCommand(connection, batch);
                command.CommandTimeout = 0;
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                do
                {
                    if (reader.FieldCount == 0)
                    {
                        continue;
                    }

                    var isPlan = reader.FieldCount == 1 && reader.GetName(0).EndsWith("XML Showplan", StringComparison.OrdinalIgnoreCase);
                    long rows = 0;
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        if (isPlan)
                        {
                            documents.Add(reader.GetString(0));
                        }
                        else
                        {
                            rows++;
                        }
                    }

                    if (!isPlan)
                    {
                        onMessage(ExecutionMessage.Info(string.Create(CultureInfo.InvariantCulture, $"A result of {rows:N0} rows was read and discarded.")));
                    }
                }
                while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));
            }
        }
        finally
        {
            // The session keeps its connection, so the option must be turned off even after a
            // failure or a cancel, or every later run would return plans instead of rows.
            try
            {
                await RunAndDiscardAsync(connection, $"SET {option} OFF", CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is DbException or InvalidOperationException)
            {
                onMessage(ExecutionMessage.Warning($"Could not turn {option} off; reconnect the console if results look wrong: {exception.Message}"));
            }
        }

        return SqlServerPlanParser.Parse(documents, mode);
    }

    private const string StatisticsSql =
        """
        DECLARE @id int = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name));
        SELECT s.name,
               STUFF((SELECT N', ' + c.name
                      FROM sys.stats_columns AS sc
                      JOIN sys.columns AS c ON c.object_id = sc.object_id AND c.column_id = sc.column_id
                      WHERE sc.object_id = s.object_id AND sc.stats_id = s.stats_id
                      ORDER BY sc.stats_column_id
                      FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N''),
               CAST(sp.last_updated AS datetime2), CAST(sp.rows AS float), CAST(sp.rows_sampled AS float), CAST(sp.modification_counter AS float),
               (SELECT CAST(SUM(p.rows) AS float) FROM sys.partitions AS p WHERE p.object_id = @id AND p.index_id IN (0, 1))
        FROM sys.stats AS s
        OUTER APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) AS sp
        WHERE s.object_id = @id
        ORDER BY s.stats_id
        """;

    public override async Task<IReadOnlyList<TableStatistics>> GetTableStatisticsAsync(
        DbConnection connection, IReadOnlyList<(string? Schema, string Table)> tables, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tables);
        var result = new List<TableStatistics>();

        // Temp tables and table variables live in tempdb, out of reach of this database's catalog.
        foreach (var (schema, table) in tables.Where(table => !table.Table.StartsWith('#') && !table.Table.StartsWith('@')))
        {
            await using var command = CreateCommand(connection, StatisticsSql);
            AddParameter(command, "@schema", schema ?? "dbo");
            AddParameter(command, "@name", table);
            var entries = new List<StatisticsEntry>();
            double? rows = null;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows ??= Number(reader, 6);
                entries.Add(new StatisticsEntry(
                    reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    // The server's local wall-clock time; kept as written rather than guessing its zone.
                    reader.IsDBNull(2) ? null : new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc)),
                    Number(reader, 3),
                    Number(reader, 4),
                    Number(reader, 5)));
            }

            if (entries.Count > 0)
            {
                result.Add(new TableStatistics(schema ?? "dbo", table, rows, entries));
            }
        }

        return result;

        static double? Number(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);
    }

    public override IDisposable SubscribeToMessages(DbConnection connection, Action<ExecutionMessage> onMessage)
    {
        var sql = (SqlConnection)connection;

        // Otherwise errors (severity 11 to 16) reach the client only as one exception when the batch
        // ends, so a loop's RAISERROR ... WITH NOWAIT would show nothing until it finished. As
        // messages they arrive when the server sends them, as in SSMS.
        var firedOnUserErrors = sql.FireInfoMessageEventOnUserErrors;
        sql.FireInfoMessageEventOnUserErrors = true;
        void Handler(object sender, SqlInfoMessageEventArgs e)
        {
            foreach (SqlError error in e.Errors)
            {
                onMessage(error.Class > 10 ? ExecutionMessage.Error(Describe(error)) : ExecutionMessage.Info(error.Message));
            }
        }

        sql.InfoMessage += Handler;
        return new Unsubscriber(() =>
        {
            sql.InfoMessage -= Handler;
            sql.FireInfoMessageEventOnUserErrors = firedOnUserErrors;
        });
    }

    private static string Describe(SqlError error) =>
        string.Create(CultureInfo.InvariantCulture, $"Msg {error.Number}, Level {error.Class}, State {error.State}, Line {error.LineNumber}: {error.Message}");

    public override string DescribeError(Exception exception)
    {
        if (exception is not SqlException sql)
        {
            return base.DescribeError(exception);
        }

        var text = new StringBuilder();
        foreach (SqlError error in sql.Errors)
        {
            if (text.Length > 0)
            {
                text.AppendLine();
            }

            text.Append(Describe(error));
        }

        return text.Length > 0 ? text.ToString() : sql.Message;
    }
}
