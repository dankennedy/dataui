using System.Data.Common;
using System.Globalization;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Plans;
using DataUi.Core.Platforms;
using DataUi.Core.Restore;
using DataUi.Core.Schema;
using MySqlConnector;

namespace DataUi.Platforms.MySql;

public sealed class MySqlPlatform(IAccessTokenSource tokens) : DatabasePlatformBase
{
    public override DatabasePlatformKind Kind => DatabasePlatformKind.MySql;

    public override PlanSupport PlanSupport => PlanSupport.Estimated | PlanSupport.Actual;

    private static readonly HashSet<string> Explainable = new(StringComparer.Ordinal)
    {
        "SELECT", "INSERT", "UPDATE", "DELETE", "REPLACE", "TABLE", "WITH",
    };

    // The tree format (8.0.16+) is the one EXPLAIN ANALYZE also prints, so both modes share a parser.
    public override async Task<ExecutionPlan> ExplainAsync(
        DbConnection connection, string sql, PlanMode mode, Action<ExecutionMessage> onMessage, CancellationToken cancellationToken)
    {
        var prefix = mode == PlanMode.Actual ? "EXPLAIN ANALYZE" : "EXPLAIN FORMAT=TREE";
        var plans = await ExplainEachAsync(
            connection, sql, mode, Explainable, statement => $"{prefix} {statement}", ReadTextAsync, onMessage, cancellationToken)
            .ConfigureAwait(false);
        return MySqlPlanParser.Parse([.. plans.Select(plan => (plan.Statement, plan.Plan))], mode);
    }

    private const string TableRowsSql =
        "SELECT CAST(TABLE_ROWS AS DOUBLE) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @name";

    private const string IndexStatisticsSql =
        """
        SELECT INDEX_NAME, GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX SEPARATOR ', '), CAST(MAX(CARDINALITY) AS DOUBLE)
        FROM information_schema.STATISTICS
        WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @name
        GROUP BY INDEX_NAME
        ORDER BY INDEX_NAME = 'PRIMARY' DESC, INDEX_NAME
        """;

    // MySQL does not say when index statistics were last sampled without access to the mysql
    // schema, so entries carry cardinality (distinct values) and no update time.
    public override async Task<IReadOnlyList<TableStatistics>> GetTableStatisticsAsync(
        DbConnection connection, IReadOnlyList<(string? Schema, string Table)> tables, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tables);
        var result = new List<TableStatistics>();
        foreach (var (_, table) in tables)
        {
            double? rows;
            await using (var command = CreateCommand(connection, TableRowsSql))
            {
                AddParameter(command, "@name", table);
                var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (value is null)
                {
                    continue;
                }

                rows = value is DBNull ? null : Convert.ToDouble(value, CultureInfo.InvariantCulture);
            }

            var entries = new List<StatisticsEntry>();
            await using (var command = CreateCommand(connection, IndexStatisticsSql))
            {
                AddParameter(command, "@name", table);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var cardinality = reader.IsDBNull(2) ? null : string.Create(CultureInfo.InvariantCulture, $"; {reader.GetDouble(2):N0} distinct values");
                    entries.Add(new StatisticsEntry(reader.GetString(0), $"{reader.GetString(1)}{cardinality}", null, null, null, null, UpdateTimeKnown: false));
                }
            }

            result.Add(new TableStatistics(null, table, rows, entries));
        }

        return result;
    }

    public override string DisplayName => "MySQL";

    public override IReadOnlyList<AuthenticationKind> AuthenticationKinds { get; } =
        [AuthenticationKind.Password, AuthenticationKind.EntraInteractive, AuthenticationKind.AzureCli];

    public override int? DefaultPort => 3306;

    protected override string DatabasesSql => "SELECT SCHEMA_NAME FROM information_schema.SCHEMATA ORDER BY SCHEMA_NAME";

    protected override string ObjectsSql =>
        """
        SELECT NULL, TABLE_NAME, CASE TABLE_TYPE WHEN 'VIEW' THEN 'V' ELSE 'T' END
        FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE()
        UNION ALL
        SELECT NULL, ROUTINE_NAME, CASE ROUTINE_TYPE WHEN 'PROCEDURE' THEN 'P' ELSE 'F' END
        FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = DATABASE()
        """;

    protected override string PrimaryKeysSql =>
        """
        SELECT NULL, TABLE_NAME, COLUMN_NAME FROM information_schema.KEY_COLUMN_USAGE
        WHERE TABLE_SCHEMA = DATABASE() AND CONSTRAINT_NAME = 'PRIMARY'
        """;

    protected override string ForeignKeysSql =>
        """
        SELECT CONSTRAINT_NAME, NULL, TABLE_NAME, COLUMN_NAME, NULL, REFERENCED_TABLE_NAME, REFERENCED_COLUMN_NAME, ORDINAL_POSITION
        FROM information_schema.KEY_COLUMN_USAGE
        WHERE TABLE_SCHEMA = DATABASE() AND REFERENCED_TABLE_SCHEMA = DATABASE() AND REFERENCED_TABLE_NAME IS NOT NULL
        """;

    // CHECK_CONSTRAINTS arrived in 8.0.16; the versioned comment hides that part from older servers.
    protected override string TableItemsSql =>
        """
        SELECT NULL, i.TABLE_NAME, 'I', i.INDEX_NAME, CONCAT(IF(i.NON_UNIQUE = 0, 'unique ', ''), LOWER(i.INDEX_TYPE)),
               CONCAT(COALESCE(i.COLUMN_NAME, '(expression)'), IF(i.SUB_PART IS NULL, '', CONCAT('(', i.SUB_PART, ')')), IF(i.COLLATION = 'D', ' DESC', '')),
               NULL, 0, i.SEQ_IN_INDEX, NULL, NULL
        FROM information_schema.STATISTICS AS i
        WHERE i.TABLE_SCHEMA = DATABASE() AND (@table IS NULL OR i.TABLE_NAME = @table)
        UNION ALL
        SELECT NULL, c.TABLE_NAME, IF(c.CONSTRAINT_TYPE = 'UNIQUE', 'U', 'P'), c.CONSTRAINT_NAME,
               IF(c.CONSTRAINT_TYPE = 'UNIQUE', 'unique key', 'primary key'), k.COLUMN_NAME, NULL, 0, k.ORDINAL_POSITION, NULL, NULL
        FROM information_schema.TABLE_CONSTRAINTS AS c
        JOIN information_schema.KEY_COLUMN_USAGE AS k
          ON k.TABLE_SCHEMA = c.TABLE_SCHEMA AND k.TABLE_NAME = c.TABLE_NAME AND k.CONSTRAINT_NAME = c.CONSTRAINT_NAME
        WHERE c.TABLE_SCHEMA = DATABASE() AND c.CONSTRAINT_TYPE IN ('PRIMARY KEY', 'UNIQUE') AND (@table IS NULL OR c.TABLE_NAME = @table)
        UNION ALL
        SELECT NULL, r.TABLE_NAME, 'F', r.CONSTRAINT_NAME, 'foreign key', k.COLUMN_NAME, k.REFERENCED_COLUMN_NAME, 0, k.ORDINAL_POSITION,
               IF(k.REFERENCED_TABLE_SCHEMA = DATABASE(), k.REFERENCED_TABLE_NAME, CONCAT(k.REFERENCED_TABLE_SCHEMA, '.', k.REFERENCED_TABLE_NAME)),
               CONCAT(IF(r.DELETE_RULE = 'NO ACTION', '', CONCAT('on delete ', LOWER(r.DELETE_RULE), ' ')), IF(r.UPDATE_RULE = 'NO ACTION', '', CONCAT('on update ', LOWER(r.UPDATE_RULE), ' ')))
        FROM information_schema.REFERENTIAL_CONSTRAINTS AS r
        JOIN information_schema.KEY_COLUMN_USAGE AS k
          ON k.CONSTRAINT_SCHEMA = r.CONSTRAINT_SCHEMA AND k.TABLE_NAME = r.TABLE_NAME AND k.CONSTRAINT_NAME = r.CONSTRAINT_NAME
        WHERE r.CONSTRAINT_SCHEMA = DATABASE() AND (@table IS NULL OR r.TABLE_NAME = @table)
        /*!80016 UNION ALL
        SELECT NULL, c.TABLE_NAME, 'C', c.CONSTRAINT_NAME, 'check', NULL, NULL, 0, 0, NULL, k.CHECK_CLAUSE
        FROM information_schema.TABLE_CONSTRAINTS AS c
        JOIN information_schema.CHECK_CONSTRAINTS AS k ON k.CONSTRAINT_SCHEMA = c.CONSTRAINT_SCHEMA AND k.CONSTRAINT_NAME = c.CONSTRAINT_NAME
        WHERE c.TABLE_SCHEMA = DATABASE() AND c.CONSTRAINT_TYPE = 'CHECK' AND (@table IS NULL OR c.TABLE_NAME = @table) */
        """;

    protected override string ColumnDetailsSql =>
        """
        SELECT COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE = 'YES', COLUMN_DEFAULT,
               NULLIF(CONCAT(LOWER(EXTRA), IF(COALESCE(GENERATION_EXPRESSION, '') = '', '', CONCAT(' as (', GENERATION_EXPRESSION, ')'))), ''),
               COLLATION_NAME
        FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table
        ORDER BY ORDINAL_POSITION
        """;

    protected override string ColumnsSql =>
        """
        SELECT NULL, TABLE_NAME, COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE = 'YES', ORDINAL_POSITION
        FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE()
        """;

    public override async Task<DbConnection> OpenAsync(
        ConnectionProfile profile, string? database, string? password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var entra = EntraScopes.IsEntra(profile.Authentication);
        if (entra)
        {
            // Azure Database for MySQL takes the Entra access token as the password; the server asks
            // for it through the cleartext plugin, which MySqlConnector only allows over TLS.
            password = (await tokens.GetTokenAsync(profile, EntraScopes.OpenSourceDatabases, cancellationToken).ConfigureAwait(false)).Token;
        }

        var builder = new MySqlConnectionStringBuilder
        {
            Server = profile.Host ?? "localhost",
            Port = (uint)(profile.Port ?? DefaultPort!.Value),
            UserID = profile.Username ?? string.Empty,
            Password = password ?? string.Empty,
            Database = database ?? profile.Database ?? string.Empty,
            SslMode = profile.Encrypt || entra ? MySqlSslMode.Required : MySqlSslMode.Preferred,
            ConnectionTimeout = (uint)profile.ConnectTimeoutSeconds,
            DefaultCommandTimeout = 0,
            ApplicationName = "DataUi",
            // Consoles use @variables freely; without this MySqlConnector treats them as parameters.
            AllowUserVariables = true,

            // Zero dates are legal in MySQL; without this the driver throws on reading them.
            AllowZeroDateTime = true,
            Pooling = true,
        };

        var connection = new MySqlConnection(builder.ConnectionString);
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

    // With AllowZeroDateTime the driver types date columns as MySqlDateTime. Storing them as DateTime
    // keeps them in typed buffers; a column moves to boxed values only once it meets a zero date.
    public override Type GetFieldType(DbDataReader reader, int ordinal)
    {
        var type = reader.GetFieldType(ordinal);
        return type == typeof(MySqlDateTime) ? typeof(DateTime) : type;
    }

    // MySQL stores zero dates ('0000-00-00') and dates with a zero month or day, which DateTime
    // cannot hold, so they show as MySQL writes them.
    public override bool TryReadValue(DbDataReader reader, int ordinal, out object? value)
    {
        if (reader.GetFieldType(ordinal) != typeof(MySqlDateTime))
        {
            value = null;
            return false;
        }

        var date = reader.GetFieldValue<MySqlDateTime>(ordinal);
        if (date.IsValidDateTime)
        {
            value = date.GetDateTime();
            return true;
        }

        var text = string.Create(CultureInfo.InvariantCulture, $"{date.Year:0000}-{date.Month:00}-{date.Day:00}");
        if (!string.Equals(reader.GetDataTypeName(ordinal), "DATE", StringComparison.OrdinalIgnoreCase))
        {
            text += string.Create(CultureInfo.InvariantCulture, $" {date.Hour:00}:{date.Minute:00}:{date.Second:00}");
            if (date.Microsecond != 0)
            {
                text += string.Create(CultureInfo.InvariantCulture, $".{date.Microsecond:000000}").TrimEnd('0');
            }
        }

        value = text;
        return true;
    }

    // The mysql client must be given its options file first. It stops at the first error unless
    // told to carry on (--force); the dump is fed to its standard input.
    public override async Task<RestorePlan> CreateRestorePlanAsync(RestoreRequest request, string? password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var profile = request.Profile;
        var entra = EntraScopes.IsEntra(profile.Authentication);
        if (entra)
        {
            password = (await tokens.GetTokenAsync(profile, EntraScopes.OpenSourceDatabases, cancellationToken).ConfigureAwait(false)).Token;
        }

        var escaped = (password ?? string.Empty).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        var options = WriteSecretFile($"[client]\npassword=\"{escaped}\"\n", ".cnf");
        List<string> arguments =
        [
            $"--defaults-extra-file={options}",
            $"--host={profile.Host ?? "localhost"}",
            $"--port={(profile.Port ?? DefaultPort!.Value).ToString(CultureInfo.InvariantCulture)}",
            $"--user={profile.Username}",
            $"--database={request.TargetDatabase}",
            "--default-character-set=utf8mb4",
            $"--ssl-mode={(profile.Encrypt || entra ? "REQUIRED" : "PREFERRED")}",
        ];
        if (entra)
        {
            arguments.Add("--enable-cleartext-plugin");
        }

        if (!request.StopOnFirstError)
        {
            arguments.Add("--force");
        }

        return new RestorePlan(
            request.ToolPath,
            arguments,
            new Dictionary<string, string>(),
            StandardInput: request.FilePath,
            CreateDatabaseSql: $"CREATE DATABASE `{request.TargetDatabase.Replace("`", "``", StringComparison.Ordinal)}`",
            [options]);
    }

    // SHOW CREATE takes no parameters, so the name is quoted as an identifier. The statement column
    // is the second for views and the third for routines, and is NULL without permission to see it.
    public override async Task<string?> GetDefinitionAsync(DbConnection connection, SchemaObject schemaObject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schemaObject);
        var (keyword, ordinal) = schemaObject.Kind switch
        {
            SchemaObjectKind.View => ("VIEW", 1),
            SchemaObjectKind.Table => ("TABLE", 1),
            SchemaObjectKind.Procedure => ("PROCEDURE", 2),
            _ => ("FUNCTION", 2),
        };
        await using var command = CreateCommand(connection, $"SHOW CREATE {keyword} `{schemaObject.Name.Replace("`", "``", StringComparison.Ordinal)}`");
        var definition = await ReadDefinitionsAsync(command, ordinal, cancellationToken).ConfigureAwait(false);
        return definition is null ? null : definition + ";";
    }

    public override IDisposable SubscribeToMessages(DbConnection connection, Action<ExecutionMessage> onMessage)
    {
        var mySql = (MySqlConnection)connection;
        void Handler(object sender, MySqlInfoMessageEventArgs e)
        {
            foreach (var error in e.Errors)
            {
                onMessage(ExecutionMessage.Warning($"{error.Level} {error.ErrorCode}: {error.Message}"));
            }
        }

        mySql.InfoMessage += Handler;
        return new Unsubscriber(() => mySql.InfoMessage -= Handler);
    }

    public override string DescribeError(Exception exception) =>
        exception is MySqlException mySql
            ? $"Error {mySql.Number} ({mySql.SqlState}): {mySql.Message}"
            : base.DescribeError(exception);
}
