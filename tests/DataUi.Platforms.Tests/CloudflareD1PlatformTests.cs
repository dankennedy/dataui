using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Plans;
using DataUi.Core.Platforms;
using DataUi.Core.Schema;
using DataUi.Platforms.CloudflareD1;
using DataUi.Storage;

namespace DataUi.Platforms.Tests;

/// <summary>
/// Runs D1's own engine on this machine through <c>wrangler dev</c>, whose Local Explorer serves the
/// same REST API as Cloudflare. Needs Node.js (npx), not Docker; skipped without it.
/// </summary>
public sealed class CloudflareD1Fixture : IAsyncLifetime
{
    private const string WranglerVersion = "4.177.0";

    private readonly string directory = Path.Combine(Path.GetTempPath(), "dataui-d1-tests", Guid.NewGuid().ToString("N"));
    private readonly HttpClient http = new();
    private Process? wrangler;

    public string? UnavailableReason { get; private set; }

    public ConnectionProfile Profile { get; } = new()
    {
        Name = "Local D1", Platform = DatabasePlatformKind.CloudflareD1, Authentication = AuthenticationKind.ApiToken, AccountId = "local", Database = "DB",
    };

    public CloudflareD1Platform Platform { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var npx = Find(OperatingSystem.IsWindows() ? "npx.cmd" : "npx");
        if (npx is null)
        {
            UnavailableReason = "npx is not on the PATH.";
            return;
        }

        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "worker.js"), "export default { fetch() { return new Response('ok'); } };");
        await File.WriteAllTextAsync(Path.Combine(directory, "wrangler.json"),
            """
            {"name":"d1-tests","main":"worker.js","compatibility_date":"2026-08-01",
             "d1_databases":[{"binding":"DB","database_name":"DB","database_id":"00000000-0000-0000-0000-000000000001"}]}
            """);
        var port = FreePort();
        var start = new ProcessStartInfo(npx) { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        foreach (var argument in new[] { "--yes", $"wrangler@{WranglerVersion}", "dev", "--port", $"{port}", "--log-level", "none" })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["CI"] = "1";
        start.Environment["WRANGLER_SEND_METRICS"] = "false";
        wrangler = Process.Start(start);
        var api = new Uri($"http://127.0.0.1:{port}/cdn-cgi/explorer/api/");
        if (!await WaitAsync(new Uri(api, "d1/database")))
        {
            UnavailableReason = "wrangler dev did not start (npm may be unreachable).";
            return;
        }

        Platform = new CloudflareD1Platform(new WranglerLogin(), new LocalPaths(), api);
        await using var connection = await OpenAsync();
        foreach (var sql in new[]
        {
            "CREATE TABLE tickers (id TEXT PRIMARY KEY, label TEXT NOT NULL, scale REAL NOT NULL DEFAULT 1)",
            "CREATE TABLE prices (ticker_id TEXT NOT NULL REFERENCES tickers(id) ON DELETE CASCADE, date TEXT NOT NULL, close REAL NOT NULL, PRIMARY KEY (ticker_id, date)) WITHOUT ROWID",
            "CREATE INDEX prices_date_idx ON prices (date DESC)",
            "CREATE VIEW latest AS SELECT ticker_id, MAX(date) AS date FROM prices GROUP BY ticker_id",
            "INSERT INTO tickers (id, label) VALUES ('a', 'Alpha'), ('b', 'Beta')",
            "INSERT INTO prices VALUES ('a', '2026-01-01', 1), ('a', '2026-01-02', 1.5)",
        })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    public Task<System.Data.Common.DbConnection> OpenAsync() => Platform.OpenAsync(Profile, null, "local", CancellationToken.None);

    public ValueTask DisposeAsync()
    {
        http.Dispose();
        if (wrangler is { HasExited: false })
        {
            wrangler.Kill(entireProcessTree: true);
            wrangler.WaitForExit(5_000);
        }

        wrangler?.Dispose();
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // The engine may hold its files a moment longer on Windows; the OS temp cleaner gets them.
        }

        return ValueTask.CompletedTask;
    }

    private async Task<bool> WaitAsync(Uri address)
    {
        for (var waited = Stopwatch.StartNew(); waited.Elapsed < TimeSpan.FromMinutes(2) && !wrangler!.HasExited; await Task.Delay(250))
        {
            try
            {
                using var response = await http.GetAsync(address);
                if (response.IsSuccessStatusCode)
                {
                    return true;
                }
            }
            catch (HttpRequestException)
            {
                // Not listening yet.
            }
        }

        return false;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string? Find(string tool) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder.Trim('"'), tool)).FirstOrDefault(File.Exists);

    /// <summary>The local API has no accounts, so its paths lack that part.</summary>
    private sealed class LocalPaths() : DelegatingHandler(new SocketsHttpHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri = new Uri(request.RequestUri!.AbsoluteUri.Replace("accounts/local/", string.Empty, StringComparison.Ordinal));
            return base.SendAsync(request, cancellationToken);
        }
    }
}

public sealed class CloudflareD1PlatformTests(CloudflareD1Fixture fixture) : IClassFixture<CloudflareD1Fixture>
{
    [Fact]
    public async Task Introspects_tables_views_keys_and_indexes()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var connection = await fixture.OpenAsync();

        (await fixture.Platform.GetDatabasesAsync(connection, CancellationToken.None)).Should().Equal("DB");
        var objects = await fixture.Platform.GetSchemaObjectsAsync(connection, CancellationToken.None);
        objects.Select(item => (item.Name, item.Kind)).Should().BeEquivalentTo(
            [("tickers", SchemaObjectKind.Table), ("prices", SchemaObjectKind.Table), ("latest", SchemaObjectKind.View)]);
        objects.Single(item => item.Name == "prices").Columns.Where(column => column.IsPrimaryKey).Select(column => column.Name).Should().Equal("ticker_id", "date");

        var key = (await fixture.Platform.GetRelationshipsAsync(connection, CancellationToken.None)).Should().ContainSingle().Subject;
        (key.FromTable, key.ToTable).Should().Be(("prices", "tickers"));
        (await fixture.Platform.GetTableItemsAsync(connection, CancellationToken.None))
            .Should().Contain(item => item.Table == "prices" && item.Name == "prices_date_idx" && item.Columns == "date DESC");
    }

    [Fact]
    public async Task Describes_and_scripts_one_table()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var connection = await fixture.OpenAsync();
        var prices = new SchemaObject(null, "prices", SchemaObjectKind.Table, []);

        var details = await fixture.Platform.DescribeAsync(connection, prices, CancellationToken.None);
        details.Columns.Select(column => column.Name).Should().Equal("ticker_id", "date", "close");
        details.Items.Should().OnlyContain(item => item.Table == "prices");
        (await fixture.Platform.GetDefinitionAsync(connection, prices, CancellationToken.None))
            .Should().Contain("CREATE TABLE prices").And.Contain("CREATE INDEX prices_date_idx");
    }

    [Fact]
    public async Task Captures_an_estimated_plan()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var connection = await fixture.OpenAsync();

        var plan = await fixture.Platform.ExplainAsync(
            connection, "SELECT * FROM prices WHERE date = '2026-01-01'", PlanMode.Estimated, _ => { }, CancellationToken.None);
        plan.Statements.Should().ContainSingle();
    }

    [Fact]
    public async Task Reads_values_and_reports_errors()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var connection = await fixture.OpenAsync();
        await using var command = connection.CreateCommand();

        command.CommandText = "SELECT date, close, x'01FF' AS raw, NULL AS missing FROM prices ORDER BY date";
        await using (var reader = await command.ExecuteReaderAsync())
        {
            (await reader.ReadAsync()).Should().BeTrue();
            reader.GetValue(1).Should().Be(1.0);
            reader.GetValue(2).Should().BeEquivalentTo(new byte[] { 1, 255 });
            reader.IsDBNull(3).Should().BeTrue();
            reader.RecordsAffected.Should().Be(-1);
        }

        command.CommandText = "SELECT * FROM prices WHERE 1 = 0";
        await using (var reader = await command.ExecuteReaderAsync())
        {
            reader.FieldCount.Should().Be(3, "an empty result still shows its columns");
            reader.HasRows.Should().BeFalse();
        }

        command.CommandText = "SELEC 1";
        var run = () => command.ExecuteReaderAsync();
        (await run.Should().ThrowAsync<D1Exception>()).Which.Message.Should().Contain("syntax error");
    }
}
