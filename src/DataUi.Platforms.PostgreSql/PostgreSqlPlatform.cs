using System.Data.Common;
using System.Globalization;
using System.Text;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Platforms;
using DataUi.Core.Restore;
using DataUi.Core.Schema;
using Npgsql;

namespace DataUi.Platforms.PostgreSql;

public sealed class PostgreSqlPlatform(IAccessTokenSource tokens) : DatabasePlatformBase
{
    public override DatabasePlatformKind Kind => DatabasePlatformKind.PostgreSql;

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

    public override async Task<string?> GetDefinitionAsync(DbConnection connection, SchemaObject schemaObject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schemaObject);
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
