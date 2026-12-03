using System.Data.Common;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Platforms;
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

    // SHOW CREATE takes no parameters, so the name is quoted as an identifier. The statement column
    // is the second for views and the third for routines, and is NULL without permission to see it.
    public override async Task<string?> GetDefinitionAsync(DbConnection connection, SchemaObject schemaObject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schemaObject);
        var (keyword, ordinal) = schemaObject.Kind switch
        {
            SchemaObjectKind.View => ("VIEW", 1),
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
