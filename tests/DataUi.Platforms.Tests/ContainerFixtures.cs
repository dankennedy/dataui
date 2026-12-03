using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Storage;
using DataUi.Platforms.MySql;
using DataUi.Platforms.PostgreSql;
using DataUi.Platforms.SqlServer;
using DataUi.Storage;
using DotNet.Testcontainers.Containers;
using Testcontainers.MsSql;
using Testcontainers.MySql;
using Testcontainers.PostgreSql;

namespace DataUi.Platforms.Tests;

/// <summary>
/// Starts one database container per test class. Docker is found through <c>DOCKER_HOST</c>, or,
/// on Windows with Docker inside WSL2, through <c>WSL2VM</c> (daemon on TCP 2375). Without Docker
/// the tests are skipped rather than failed.
/// </summary>
public abstract class ContainerFixture<TContainer> : IAsyncLifetime
    where TContainer : IDatabaseContainer
{
    private TContainer? container;

    public string? UnavailableReason { get; private set; }

    public TContainer Container => container ?? throw new InvalidOperationException(UnavailableReason);

    public InMemorySecretStore Secrets { get; } = new();

    /// <summary>Stands in for Entra: the "token" is a password the seed gives an Entra-style database user.</summary>
    public FakeTokenSource Tokens { get; } = new();

    /// <summary>The profile, switched to Azure CLI auth as the Entra-mapped database user.</summary>
    public ConnectionProfile EntraProfile => Profile with
    {
        Id = Guid.NewGuid(),
        Authentication = AuthenticationKind.AzureCli,
        Username = "entra_user",
    };

    public ConnectionFactory Connections { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_HOST"))
            && Environment.GetEnvironmentVariable("WSL2VM") is { Length: > 0 } wslHost)
        {
            Environment.SetEnvironmentVariable("DOCKER_HOST", $"tcp://{wslHost}:2375");
        }

        Connections = new ConnectionFactory(
            new PlatformRegistry([new SqlServerPlatform(Tokens), new MySqlPlatform(Tokens), new PostgreSqlPlatform(Tokens)]),
            Secrets,
            new NoPrompt());

        try
        {
            container = Build();
            await container.StartAsync();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            UnavailableReason = $"Database container unavailable: {exception.Message}";
            return;
        }

        // Outside the try: a seed failure is a real failure, not a reason to skip.
        await SeedAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (container is not null)
        {
            await container.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    public abstract ConnectionProfile Profile { get; }

    public DatabaseSession NewSession(string? database = null, ConnectionProfile? profile = null) =>
        new(profile ?? Profile, database, Connections, new NullHistory());

    protected abstract TContainer Build();

    protected abstract string Password { get; }

    protected virtual Task SeedAsync() => Connections.SetPasswordAsync(Profile, Password);

    protected async Task RunAsync(string database, string sql)
    {
        await using var session = NewSession(database);
        var result = await session.ExecuteAsync(sql, ExecutionOptions.Default, _ => { }, CancellationToken.None);
        if (result.Status != ExecutionStatus.Succeeded)
        {
            throw new InvalidOperationException($"Seed failed: {result.ErrorMessage}");
        }
    }

    public sealed class FakeTokenSource : IAccessTokenSource
    {
        public const string Token = "fake-entra-token-7f3c9a";

        public List<string> RequestedScopes { get; } = [];

        public Task<AccessTokenResult> GetTokenAsync(ConnectionProfile profile, string scope, CancellationToken cancellationToken)
        {
            RequestedScopes.Add(scope);
            return Task.FromResult(new AccessTokenResult(Token, DateTimeOffset.UtcNow.AddHours(1)));
        }
    }

    private sealed class NoPrompt : IPasswordPrompt
    {
        public Task<string?> PromptAsync(ConnectionProfile profile, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Tests must not prompt for a password.");
    }

    private sealed class NullHistory : IQueryHistoryStore
    {
        public Task<long> AddAsync(QueryHistoryEntry entry, CancellationToken cancellationToken = default) => Task.FromResult(0L);

        public Task CompleteAsync(long id, string? database, TimeSpan duration, long rowsFetched, ExecutionStatus status, string? errorMessage, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<QueryHistoryEntry>> GetRecentAsync(int count, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QueryHistoryEntry>>([]);

        public Task<int> DeleteHistoryBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default) => Task.FromResult(0);
    }
}

public sealed class SqlServerFixture : ContainerFixture<MsSqlContainer>
{
    public override ConnectionProfile Profile => field ??= new ConnectionProfile
    {
        Name = "SQL Server container",
        Platform = DatabasePlatformKind.SqlServer,
        Authentication = AuthenticationKind.Password,
        Host = Container.Hostname,
        Port = Container.GetMappedPublicPort(MsSqlBuilder.MsSqlPort),
        Username = MsSqlBuilder.DefaultUsername,
        Encrypt = false,
        TrustServerCertificate = true,
    };

    protected override string Password => MsSqlBuilder.DefaultPassword;

    protected override MsSqlContainer Build() =>
        new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    protected override async Task SeedAsync()
    {
        await base.SeedAsync();
        await RunAsync("master", "CREATE DATABASE sales;");
        await RunAsync(
            "sales",
            """
            EXEC('CREATE SCHEMA crm');
            CREATE TABLE crm.customer (customer_id int NOT NULL PRIMARY KEY, name nvarchar(50) NOT NULL, balance decimal(10,2) NULL, created datetime2(3) NOT NULL);
            CREATE TABLE dbo.orders (order_id int NOT NULL PRIMARY KEY, note varchar(max) NULL);
            INSERT INTO dbo.orders (order_id, note) SELECT value, CONCAT('note ', value) FROM GENERATE_SERIES(1, 1000);
            EXEC('CREATE VIEW crm.big_customer AS SELECT customer_id, name FROM crm.customer WHERE balance > 1000');
            EXEC('CREATE PROCEDURE dbo.say_hello AS PRINT ''hello''');
            EXEC('CREATE FUNCTION crm.customers_over(@balance decimal(10,2)) RETURNS TABLE AS RETURN SELECT customer_id, name FROM crm.customer WHERE balance > @balance');
            """);
    }
}

public sealed class MySqlFixture : ContainerFixture<MySqlContainer>
{
    public override ConnectionProfile Profile => field ??= new ConnectionProfile
    {
        Name = "MySQL container",
        Platform = DatabasePlatformKind.MySql,
        Authentication = AuthenticationKind.Password,
        Host = Container.Hostname,
        Port = Container.GetMappedPublicPort(MySqlBuilder.MySqlPort),
        Username = "root",
        Database = "sales",
        Encrypt = false,
    };

    protected override string Password => "root-test-password";

    protected override MySqlContainer Build() =>
        new MySqlBuilder("mysql:8.4")
            .WithDatabase("sales")
            .WithUsername("root")
            .WithPassword(Password)
            .Build();

    protected override async Task SeedAsync()
    {
        await base.SeedAsync();
        await RunAsync(
            "sales",
            """
            CREATE TABLE customer (customer_id INT NOT NULL PRIMARY KEY, name VARCHAR(50) NOT NULL, balance DECIMAL(10,2) NULL);
            CREATE TABLE orders (order_id INT NOT NULL PRIMARY KEY, note TEXT NULL);
            INSERT INTO orders (order_id, note)
                WITH RECURSIVE n (i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 1000)
                SELECT i, CONCAT('note ', i) FROM n;
            CREATE VIEW big_customer AS SELECT customer_id, name FROM customer WHERE balance > 1000;
            CREATE PROCEDURE say_hello() SELECT 'hello';
            CREATE USER 'entra_user'@'%' IDENTIFIED BY 'fake-entra-token-7f3c9a';
            GRANT SELECT ON sales.* TO 'entra_user'@'%';
            """);
    }
}

public sealed class PostgreSqlFixture : ContainerFixture<PostgreSqlContainer>
{
    public override ConnectionProfile Profile => field ??= new ConnectionProfile
    {
        Name = "PostgreSQL container",
        Platform = DatabasePlatformKind.PostgreSql,
        Authentication = AuthenticationKind.Password,
        Host = Container.Hostname,
        Port = Container.GetMappedPublicPort(PostgreSqlBuilder.PostgreSqlPort),
        Username = "postgres",
        Database = "sales",
        Encrypt = false,
    };

    protected override string Password => "postgres-test-password";

    protected override PostgreSqlContainer Build() =>
        new PostgreSqlBuilder("postgres:17")
            .WithCommand(
                "-c", "ssl=on",
                "-c", "ssl_cert_file=/etc/ssl/certs/ssl-cert-snakeoil.pem",
                "-c", "ssl_key_file=/etc/ssl/private/ssl-cert-snakeoil.key")
            .WithDatabase("sales")
            .WithUsername("postgres")
            .WithPassword(Password)
            .Build();

    protected override async Task SeedAsync()
    {
        await base.SeedAsync();
        await RunAsync(
            "sales",
            """
            CREATE SCHEMA crm;
            CREATE TABLE crm.customer (customer_id integer PRIMARY KEY, name varchar(50) NOT NULL, balance numeric(10,2), created timestamptz NOT NULL DEFAULT now());
            CREATE TABLE public.orders (order_id integer PRIMARY KEY, note text);
            INSERT INTO public.orders (order_id, note) SELECT i, 'note ' || i FROM generate_series(1, 1000) AS i;
            CREATE VIEW crm.big_customer AS SELECT customer_id, name FROM crm.customer WHERE balance > 1000;
            CREATE FUNCTION public.say_hello() RETURNS void LANGUAGE plpgsql AS $$ BEGIN RAISE NOTICE 'hello'; END $$;
            CREATE ROLE entra_user LOGIN PASSWORD 'fake-entra-token-7f3c9a';
            GRANT USAGE ON SCHEMA crm TO entra_user;
            GRANT SELECT ON ALL TABLES IN SCHEMA public, crm TO entra_user;
            """);

        // PostgreSQL runs a multi-statement batch as one transaction, which CREATE DATABASE refuses.
        await RunAsync("sales", "CREATE DATABASE archive;");
    }
}
