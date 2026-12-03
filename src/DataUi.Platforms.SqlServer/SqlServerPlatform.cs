using System.Data.Common;
using System.Globalization;
using System.Text;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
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

    protected override string ColumnsSql =>
        """
        SELECT s.name, o.name, c.name,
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
               END,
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
