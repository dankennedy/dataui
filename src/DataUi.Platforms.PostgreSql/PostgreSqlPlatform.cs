using System.Data.Common;
using System.Globalization;
using System.Text;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Plans;
using DataUi.Core.Platforms;
using DataUi.Core.Restore;
using DataUi.Core.Schema;
using Npgsql;

namespace DataUi.Platforms.PostgreSql;

public sealed class PostgreSqlPlatform(IAccessTokenSource tokens) : DatabasePlatformBase
{
    public override DatabasePlatformKind Kind => DatabasePlatformKind.PostgreSql;

    public override PlanSupport PlanSupport => PlanSupport.Estimated | PlanSupport.Actual;

    private static readonly HashSet<string> Explainable = new(StringComparer.Ordinal)
    {
        "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "VALUES", "EXECUTE", "WITH", "TABLE",
    };

    // VERBOSE names each relation's schema, which the DDL and statistics lookups need.
    public override async Task<ExecutionPlan> ExplainAsync(
        DbConnection connection, string sql, PlanMode mode, Action<ExecutionMessage> onMessage, CancellationToken cancellationToken)
    {
        var options = mode == PlanMode.Actual ? "ANALYZE, BUFFERS, VERBOSE, FORMAT JSON" : "VERBOSE, FORMAT JSON";
        var plans = await ExplainEachAsync(
            connection, sql, mode, Explainable, statement => $"EXPLAIN ({options}) {statement}", ReadTextAsync, onMessage, cancellationToken)
            .ConfigureAwait(false);
        return PostgreSqlPlanParser.Parse([.. plans.Select(plan => (plan.Statement, plan.Plan))], mode);
    }

    private const string StatisticsSql =
        """
        SELECT n.nspname, CASE WHEN c.reltuples < 0 THEN NULL ELSE c.reltuples::float8 END,
               GREATEST(s.last_analyze, s.last_autoanalyze), s.n_live_tup::float8, s.n_mod_since_analyze::float8
        FROM pg_class AS c
        JOIN pg_namespace AS n ON n.oid = c.relnamespace
        LEFT JOIN pg_stat_all_tables AS s ON s.relid = c.oid
        WHERE c.relname = @name AND c.relkind IN ('r', 'p', 'm')
          AND (n.nspname = @schema OR (@schema IS NULL AND pg_table_is_visible(c.oid)))
        LIMIT 1
        """;

    public override async Task<IReadOnlyList<TableStatistics>> GetTableStatisticsAsync(
        DbConnection connection, IReadOnlyList<(string? Schema, string Table)> tables, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tables);
        var result = new List<TableStatistics>();
        foreach (var (schema, table) in tables)
        {
            await using var command = (NpgsqlCommand)CreateCommand(connection, StatisticsSql);
            command.Parameters.Add(new NpgsqlParameter("schema", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)schema ?? DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("name", NpgsqlTypes.NpgsqlDbType.Text) { Value = table });
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            double? Number(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);
            DateTimeOffset? analysed = reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2);
            result.Add(new TableStatistics(reader.GetString(0), table, Number(1),
                [new StatisticsEntry("table (ANALYZE)", null, analysed, Number(3), null, Number(4))]));
        }

        return result;
    }

    public override string DisplayName => "PostgreSQL";

    public override IReadOnlyList<AuthenticationKind> AuthenticationKinds { get; } =
        [AuthenticationKind.Password, AuthenticationKind.EntraInteractive, AuthenticationKind.AzureCli];

    public override int? DefaultPort => 5432;

    public override bool HasSchemas => true;

    // A PostgreSQL connection is bound to one database; Npgsql's ChangeDatabase silently reopens,
    // which would drop session state without telling the user.
    public override bool SupportsChangeDatabase => false;

    protected override string DatabasesSql =>
        """
        SELECT datname FROM pg_catalog.pg_database
        WHERE datallowconn AND NOT datistemplate AND has_database_privilege(datname, 'CONNECT')
        ORDER BY datname
        """;

    // System schemas (pg_*, information_schema), partitions and extension-owned functions are left
    // out so the explorer shows the user's own objects.
    protected override string PrimaryKeysSql =>
        """
        SELECT n.nspname, c.relname, a.attname
        FROM pg_catalog.pg_constraint AS k
        JOIN pg_catalog.pg_class AS c ON c.oid = k.conrelid
        JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
        JOIN LATERAL unnest(k.conkey) AS u(attnum) ON true
        JOIN pg_catalog.pg_attribute AS a ON a.attrelid = c.oid AND a.attnum = u.attnum
        WHERE k.contype = 'p' AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
        """;

    protected override string ForeignKeysSql =>
        """
        SELECT k.conname, n.nspname, c.relname, a.attname, rn.nspname, rc.relname, ra.attname, u.position
        FROM pg_catalog.pg_constraint AS k
        JOIN pg_catalog.pg_class AS c ON c.oid = k.conrelid
        JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
        JOIN pg_catalog.pg_class AS rc ON rc.oid = k.confrelid
        JOIN pg_catalog.pg_namespace AS rn ON rn.oid = rc.relnamespace
        JOIN LATERAL unnest(k.conkey, k.confkey) WITH ORDINALITY AS u(attnum, refnum, position) ON true
        JOIN pg_catalog.pg_attribute AS a ON a.attrelid = c.oid AND a.attnum = u.attnum
        JOIN pg_catalog.pg_attribute AS ra ON ra.attrelid = rc.oid AND ra.attnum = u.refnum
        WHERE k.contype = 'f' AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
        """;

    protected override string TableItemsSql =>
        """
        SELECT n.nspname::text, c.relname::text, 'I', ic.relname::text, CASE WHEN i.indisunique THEN 'unique ' ELSE '' END || am.amname::text,
               pg_catalog.pg_get_indexdef(i.indexrelid, p.position, true)
                   || CASE WHEN p.position <= i.indnkeyatts AND (i.indoption[p.position - 1] & 1) = 1 THEN ' DESC' ELSE '' END,
               NULL::text, p.position > i.indnkeyatts, p.position::bigint, NULL::text,
               'where ' || pg_catalog.pg_get_expr(i.indpred, i.indrelid, true)
        FROM pg_catalog.pg_index AS i
        JOIN pg_catalog.pg_class AS ic ON ic.oid = i.indexrelid
        JOIN pg_catalog.pg_am AS am ON am.oid = ic.relam
        JOIN pg_catalog.pg_class AS c ON c.oid = i.indrelid
        JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
        JOIN LATERAL generate_series(1, i.indnatts::int) AS p(position) ON true
        WHERE c.relkind IN ('r', 'p', 'm') AND NOT c.relispartition
          AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
          AND (@table::text IS NULL OR (n.nspname = @schema::text AND c.relname = @table::text))
        UNION ALL
        SELECT n.nspname::text, c.relname::text,
               CASE k.contype WHEN 'p' THEN 'P' WHEN 'u' THEN 'U' WHEN 'f' THEN 'F' WHEN 'c' THEN 'C' ELSE 'X' END, k.conname::text,
               CASE k.contype WHEN 'p' THEN 'primary key' WHEN 'u' THEN 'unique key' WHEN 'f' THEN 'foreign key' WHEN 'c' THEN 'check' ELSE 'exclusion' END,
               a.attname::text, ra.attname::text, false, coalesce(u.position, 0),
               rn.nspname::text || '.' || rc.relname::text,
               CASE k.contype
                   WHEN 'c' THEN pg_catalog.pg_get_expr(k.conbin, k.conrelid, true)
                   WHEN 'x' THEN pg_catalog.pg_get_constraintdef(k.oid, true)
                   WHEN 'f' THEN CASE k.confdeltype WHEN 'c' THEN 'on delete cascade ' WHEN 'n' THEN 'on delete set null ' WHEN 'd' THEN 'on delete set default ' WHEN 'r' THEN 'on delete restrict ' ELSE '' END
                       || CASE k.confupdtype WHEN 'c' THEN 'on update cascade ' WHEN 'n' THEN 'on update set null ' WHEN 'd' THEN 'on update set default ' WHEN 'r' THEN 'on update restrict ' ELSE '' END
               END
        FROM pg_catalog.pg_constraint AS k
        JOIN pg_catalog.pg_class AS c ON c.oid = k.conrelid
        JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
        LEFT JOIN pg_catalog.pg_class AS rc ON rc.oid = k.confrelid
        LEFT JOIN pg_catalog.pg_namespace AS rn ON rn.oid = rc.relnamespace
        LEFT JOIN LATERAL unnest(k.conkey, k.confkey) WITH ORDINALITY AS u(attnum, refnum, position) ON true
        LEFT JOIN pg_catalog.pg_attribute AS a ON a.attrelid = c.oid AND a.attnum = u.attnum
        LEFT JOIN pg_catalog.pg_attribute AS ra ON ra.attrelid = rc.oid AND ra.attnum = u.refnum
        WHERE k.contype IN ('p', 'u', 'f', 'c', 'x') AND NOT c.relispartition
          AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
          AND (@table::text IS NULL OR (n.nspname = @schema::text AND c.relname = @table::text))
        """;

    protected override string ColumnDetailsSql =>
        """
        SELECT a.attname::text, pg_catalog.format_type(a.atttypid, a.atttypmod), NOT a.attnotnull,
               CASE WHEN a.attgenerated = '' THEN pg_catalog.pg_get_expr(d.adbin, d.adrelid, true) END,
               CASE WHEN a.attidentity = 'a' THEN 'generated always as identity'
                    WHEN a.attidentity = 'd' THEN 'generated by default as identity'
                    WHEN a.attgenerated <> '' THEN 'generated as (' || pg_catalog.pg_get_expr(d.adbin, d.adrelid, true) || ')' END,
               CASE WHEN a.attcollation <> t.typcollation THEN co.collname::text END
        FROM pg_catalog.pg_attribute AS a
        JOIN pg_catalog.pg_class AS c ON c.oid = a.attrelid
        JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
        JOIN pg_catalog.pg_type AS t ON t.oid = a.atttypid
        LEFT JOIN pg_catalog.pg_collation AS co ON co.oid = a.attcollation
        LEFT JOIN pg_catalog.pg_attrdef AS d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
        WHERE n.nspname = @schema AND c.relname = @table AND c.relkind IN ('r', 'p', 'v', 'm', 'f') AND a.attnum > 0 AND NOT a.attisdropped
        ORDER BY a.attnum
        """;

    protected override string ObjectsSql =>
        """
        SELECT n.nspname, c.relname, CASE WHEN c.relkind IN ('v', 'm') THEN 'V' ELSE 'T' END
        FROM pg_catalog.pg_class AS c
        JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p', 'v', 'm', 'f') AND NOT c.relispartition
          AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
        UNION
        SELECT n.nspname, p.proname, CASE WHEN p.prokind = 'p' THEN 'P' WHEN p.proretset THEN 'R' ELSE 'F' END
        FROM pg_catalog.pg_proc AS p
        JOIN pg_catalog.pg_namespace AS n ON n.oid = p.pronamespace
        WHERE p.prokind IN ('f', 'p')
          AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
          AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_depend AS d WHERE d.objid = p.oid AND d.deptype = 'e')
        """;

    protected override string ColumnsSql =>
        """
        SELECT n.nspname, c.relname, a.attname, pg_catalog.format_type(a.atttypid, a.atttypmod), NOT a.attnotnull, a.attnum
        FROM pg_catalog.pg_attribute AS a
        JOIN pg_catalog.pg_class AS c ON c.oid = a.attrelid
        JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
        WHERE a.attnum > 0 AND NOT a.attisdropped
          AND c.relkind IN ('r', 'p', 'v', 'm', 'f') AND NOT c.relispartition
          AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
        """;

    public override async Task<DbConnection> OpenAsync(
        ConnectionProfile profile, string? database, string? password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var entra = EntraScopes.IsEntra(profile.Authentication);
        if (entra)
        {
            // Azure Database for PostgreSQL takes the Entra access token as the password, over TLS.
            password = (await tokens.GetTokenAsync(profile, EntraScopes.OpenSourceDatabases, cancellationToken).ConfigureAwait(false)).Token;
        }

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = profile.Host ?? "localhost",
            Port = profile.Port ?? DefaultPort!.Value,
            Username = profile.Username,
            Password = password,
            Database = database ?? profile.Database ?? "postgres",
            SslMode = profile.Encrypt || entra ? SslMode.Require : SslMode.Prefer,
            Timeout = profile.ConnectTimeoutSeconds,
            CommandTimeout = 0,
            ApplicationName = "DataUi",
            Pooling = true,
        };

        var connection = new NpgsqlConnection(builder.ConnectionString);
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

    // The database is created first (psql and pg_restore restore into an existing one). Ownership
    // and grants are skipped for archives, as the dump's roles rarely exist on another server; a
    // plain dump runs as written, so statements naming missing roles fail and are reported.
    public override async Task<RestorePlan> CreateRestorePlanAsync(RestoreRequest request, string? password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var profile = request.Profile;
        var entra = EntraScopes.IsEntra(profile.Authentication);
        if (entra)
        {
            password = (await tokens.GetTokenAsync(profile, EntraScopes.OpenSourceDatabases, cancellationToken).ConfigureAwait(false)).Token;
        }

        List<string> arguments =
        [
            $"--host={profile.Host ?? "localhost"}",
            $"--port={(profile.Port ?? DefaultPort!.Value).ToString(CultureInfo.InvariantCulture)}",
            $"--username={profile.Username}",
            $"--dbname={request.TargetDatabase}",
        ];
        if (request.Format == DumpFormat.PostgreSqlArchive)
        {
            arguments.AddRange(["--no-owner", "--no-privileges", "--verbose"]);
            if (request.StopOnFirstError)
            {
                arguments.Add("--exit-on-error");
            }

            arguments.Add(request.FilePath);
        }
        else
        {
            arguments.AddRange(["--no-psqlrc", "--echo-errors", $"--file={request.FilePath}"]);
            if (request.StopOnFirstError)
            {
                arguments.AddRange(["--set", "ON_ERROR_STOP=1"]);
            }
        }

        return new RestorePlan(
            request.ToolPath,
            arguments,
            new Dictionary<string, string>
            {
                ["PGPASSWORD"] = password ?? string.Empty,
                ["PGSSLMODE"] = profile.Encrypt || entra ? "require" : "prefer",
                ["PGAPPNAME"] = "DataUi restore",
                ["PGCONNECT_TIMEOUT"] = profile.ConnectTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
            },
            StandardInput: null,
            CreateDatabaseSql: $"CREATE DATABASE \"{request.TargetDatabase.Replace("\"", "\"\"", StringComparison.Ordinal)}\"",
            []);
    }

    // CREATE TABLE with columns and inline primary key, unique, check and exclusion constraints, then
    // foreign keys (so referenced tables can come first), then indexes not behind a constraint.
    // NOT NULL constraints (stored separately from PostgreSQL 18) are written on their columns.
    private const string TableScriptSql =
        """
        WITH t AS (
            SELECT c.oid, pg_catalog.quote_ident(n.nspname) || '.' || pg_catalog.quote_ident(c.relname) AS qualified
            FROM pg_catalog.pg_class AS c JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema AND c.relname = @name AND c.relkind IN ('r', 'p'))
        SELECT t.qualified, pg_catalog.quote_ident(a.attname), pg_catalog.format_type(a.atttypid, a.atttypmod), a.attnotnull,
               a.attidentity::text, a.attgenerated::text, pg_catalog.pg_get_expr(d.adbin, d.adrelid)
        FROM t JOIN pg_catalog.pg_attribute AS a ON a.attrelid = t.oid
        LEFT JOIN pg_catalog.pg_attrdef AS d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
        WHERE a.attnum > 0 AND NOT a.attisdropped
        ORDER BY a.attnum;

        SELECT pg_catalog.quote_ident(k.conname), k.contype::text, pg_catalog.pg_get_constraintdef(k.oid, true)
        FROM pg_catalog.pg_constraint AS k
        JOIN pg_catalog.pg_class AS c ON c.oid = k.conrelid JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
        WHERE n.nspname = @schema AND c.relname = @name AND k.contype IN ('p', 'u', 'c', 'x', 'f')
        ORDER BY k.contype = 'f', k.contype <> 'p', k.conname;

        SELECT pg_catalog.pg_get_indexdef(i.indexrelid) || ';'
        FROM pg_catalog.pg_index AS i
        JOIN pg_catalog.pg_class AS c ON c.oid = i.indrelid JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
        WHERE n.nspname = @schema AND c.relname = @name
          AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_constraint AS k WHERE k.conindid = i.indexrelid AND k.contype IN ('p', 'u', 'x'))
        ORDER BY 1;
        """;

    private static async Task<string?> GetTableScriptAsync(DbConnection connection, SchemaObject table, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, TableScriptSql);
        AddParameter(command, "schema", table.Schema ?? "public");
        AddParameter(command, "name", table.Name);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        string? qualified = null;
        var lines = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            qualified = reader.GetString(0);
            var line = $"{reader.GetString(1)} {reader.GetString(2)}";
            var expression = reader.IsDBNull(6) ? null : reader.GetString(6);
            line += reader.GetString(4) switch
            {
                "a" => " GENERATED ALWAYS AS IDENTITY",
                "d" => " GENERATED BY DEFAULT AS IDENTITY",
                _ => string.Empty,
            };
            line += reader.GetString(5) == "s" ? $" GENERATED ALWAYS AS ({expression}) STORED" : expression is null ? string.Empty : $" DEFAULT {expression}";
            lines.Add(line + (reader.GetBoolean(3) ? " NOT NULL" : string.Empty));
        }

        if (qualified is null)
        {
            return null;
        }

        var after = new System.Text.StringBuilder();
        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var constraint = $"CONSTRAINT {reader.GetString(0)} {reader.GetString(2)}";
            if (reader.GetString(1) == "f")
            {
                after.Append(CultureInfo.InvariantCulture, $"\nALTER TABLE {qualified} ADD {constraint};\n");
            }
            else
            {
                lines.Add(constraint);
            }
        }

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            after.Append('\n').Append(reader.GetString(0)).Append('\n');
        }

        return $"CREATE TABLE {qualified} (\n    {string.Join(",\n    ", lines)}\n);\n{after}";
    }

    public override async Task<string?> GetDefinitionAsync(DbConnection connection, SchemaObject schemaObject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schemaObject);
        if (schemaObject.Kind == SchemaObjectKind.Table)
        {
            return await GetTableScriptAsync(connection, schemaObject, cancellationToken).ConfigureAwait(false);
        }

        var sql = schemaObject.Kind == SchemaObjectKind.View
            ? """
              SELECT CASE c.relkind WHEN 'm' THEN 'CREATE MATERIALIZED VIEW ' ELSE 'CREATE OR REPLACE VIEW ' END
                     || pg_catalog.quote_ident(n.nspname) || '.' || pg_catalog.quote_ident(c.relname)
                     || E' AS\n' || pg_catalog.pg_get_viewdef(c.oid, true)
              FROM pg_catalog.pg_class AS c
              JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
              WHERE n.nspname = @schema AND c.relname = @name AND c.relkind IN ('v', 'm')
              """
            : """
              SELECT pg_catalog.pg_get_functiondef(p.oid) || ';'
              FROM pg_catalog.pg_proc AS p
              JOIN pg_catalog.pg_namespace AS n ON n.oid = p.pronamespace
              WHERE n.nspname = @schema AND p.proname = @name AND p.prokind IN ('f', 'p')
              ORDER BY p.oid
              """;
        await using var command = CreateCommand(connection, sql);
        AddParameter(command, "schema", schemaObject.Schema ?? "public");
        AddParameter(command, "name", schemaObject.Name);
        return await ReadDefinitionsAsync(command, 0, cancellationToken).ConfigureAwait(false);
    }

    public override IDisposable SubscribeToMessages(DbConnection connection, Action<ExecutionMessage> onMessage)
    {
        var postgres = (NpgsqlConnection)connection;
        void Handler(object sender, NpgsqlNoticeEventArgs e)
        {
            var notice = e.Notice;
            var text = $"{notice.Severity}: {notice.MessageText}";
            onMessage(notice.Severity is "WARNING" ? ExecutionMessage.Warning(text) : ExecutionMessage.Info(text));
        }

        postgres.Notice += Handler;
        return new Unsubscriber(() => postgres.Notice -= Handler);
    }

    public override string DescribeError(Exception exception)
    {
        if (exception is not PostgresException postgres)
        {
            return base.DescribeError(exception);
        }

        var text = new StringBuilder().Append(CultureInfo.InvariantCulture, $"{postgres.Severity} {postgres.SqlState}: {postgres.MessageText}");
        if (postgres.Position > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $" (at character {postgres.Position})");
        }

        if (!string.IsNullOrEmpty(postgres.Detail))
        {
            text.AppendLine().Append("Detail: ").Append(postgres.Detail);
        }

        if (!string.IsNullOrEmpty(postgres.Hint))
        {
            text.AppendLine().Append("Hint: ").Append(postgres.Hint);
        }

        return text.ToString();
    }
}
