using System.Data.Common;
using System.Globalization;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Platforms;
using DataUi.Core.Restore;
using DataUi.Core.Schema;
using MySqlConnector;

namespace DataUi.Platforms.MySql;

public sealed class MySqlPlatform(IAccessTokenSource tokens) : DatabasePlatformBase
{
    public override DatabasePlatformKind Kind => DatabasePlatformKind.MySql;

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
