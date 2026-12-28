using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Platforms;
using DataUi.Platforms.CloudflareD1;
using DataUi.Storage;

namespace DataUi.Tests;

/// <summary>Sign-in, account and database lookup, and reading results, against canned API replies.</summary>
public sealed class CloudflareD1Tests
{
    private const string Token = "synthetic-token";
    private const string StockId = "11111111-1111-1111-1111-111111111111";

    private static readonly ConnectionProfile TokenProfile = new()
    {
        Name = "Stock", Platform = DatabasePlatformKind.CloudflareD1, Authentication = AuthenticationKind.ApiToken, AccountId = "acc", Database = "stock",
    };

    [Fact]
    public async Task Api_token_is_sent_and_the_database_is_found_by_name()
    {
        var api = new FakeCloudflare();
        await using var connection = await api.Platform.OpenAsync(TokenProfile, null, Token, CancellationToken.None);

        connection.Database.Should().Be("stock");
        api.Requests.Should().ContainSingle().Which.Should().Be((Token, "/client/v4/accounts/acc/d1/database?page=1&per_page=1000&name=stock", null));
    }

    [Fact]
    public async Task Connection_string_supplies_account_database_and_token()
    {
        var api = new FakeCloudflare();
        var profile = TokenProfile with { Authentication = AuthenticationKind.ConnectionString, AccountId = null, Database = null };
        await using var connection = await api.Platform.OpenAsync(profile, null, $"AccountId=acc; Database={StockId}; ApiToken={Token}", CancellationToken.None);

        connection.Database.Should().Be("stock", "an id resolves to the name the explorer shows");
        api.Requests.Should().OnlyContain(request => request.Token == Token && request.Path.Contains("/accounts/acc/"));

        await using var other = await api.Platform.OpenAsync(profile, "archive", $"AccountId=acc;Database=stock;ApiToken={Token}", CancellationToken.None);
        other.Database.Should().Be("archive", "the database a console picked wins");
    }

    [Theory]
    [InlineData("s3cret-value")]
    [InlineData("AccountId=acc;Database=stock;Token=s3cret-value")]
    [InlineData("AccountId=s3cret-value;Database=stock")]
    public void An_unusable_connection_string_is_refused_without_repeating_it(string text)
    {
        var parse = () => D1ConnectionString.Parse(text);
        parse.Should().Throw<D1Exception>().Which.Message.Should().NotContain("s3cret-value").And.Contain("ApiToken=");
    }

    [Fact]
    public async Task Cloudflare_login_renews_a_rejected_token_once()
    {
        var api = new FakeCloudflare { Login = { Tokens = new(["expired", Token]) } };
        var profile = TokenProfile with { Authentication = AuthenticationKind.CloudflareLogin, LoginProfile = "personal" };
        await using var connection = await api.Platform.OpenAsync(profile, null, null, CancellationToken.None);

        api.Requests.Select(request => request.Token).Should().Equal("expired", Token);
        api.Login.Calls.Should().Equal(("personal", false), ("personal", true));
    }

    [Fact]
    public async Task A_rejected_api_token_fails_without_a_second_try()
    {
        var api = new FakeCloudflare();
        var open = () => api.Platform.OpenAsync(TokenProfile, null, "wrong", CancellationToken.None);

        (await open.Should().ThrowAsync<D1Exception>()).Which.Message.Should().Contain("Authentication error (code 10000)");
        api.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Without_an_account_the_only_one_is_used_and_several_are_listed()
    {
        var api = new FakeCloudflare();
        var profile = TokenProfile with { AccountId = null };
        await using (var connection = await api.Platform.OpenAsync(profile, null, Token, CancellationToken.None))
        {
            connection.DataSource.Should().Be("acc");
        }

        api.Accounts = """[{"id":"acc","name":"Personal"},{"id":"work","name":"Work"}]""";
        var open = () => api.Platform.OpenAsync(profile, null, Token, CancellationToken.None);
        (await open.Should().ThrowAsync<D1Exception>()).Which.Message.Should().Contain("Personal (acc), Work (work)");
    }

    [Fact]
    public async Task Without_a_database_the_list_loads_but_a_query_asks_for_one()
    {
        var api = new FakeCloudflare();
        await using var connection = await api.Platform.OpenAsync(TokenProfile with { Database = null }, null, Token, CancellationToken.None);
        (await api.Platform.GetDatabasesAsync(connection, CancellationToken.None)).Should().Equal("stock", "archive");

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        var run = () => command.ExecuteReaderAsync();
        (await run.Should().ThrowAsync<D1Exception>()).Which.Message.Should().Contain("Choose a database");
    }

    [Fact]
    public async Task A_console_shows_each_statements_result_with_types_taken_from_the_values()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var api = new FakeCloudflare
        {
            Results = """
                [{"success":true,"meta":{"changes":0},"results":{"columns":["id","id","price","raw","mixed"],
                  "rows":[[1,2,2,[1,255],"x"],[3,4,2.5,null,7]]}},
                 {"success":true,"meta":{"changes":3},"results":{"columns":[],"rows":[]}}]
                """,
        };
        var connections = new ConnectionFactory(new PlatformRegistry([api.Platform]), environment.Secrets, environment.Prompt);
        await connections.SetPasswordAsync(TokenProfile, Token);
        await using var session = new DatabaseSession(TokenProfile, null, connections, environment.Store);
        var messages = new List<string>();

        const string Sql = "SELECT * FROM t; UPDATE t SET a = @x";
        var result = await session.ExecuteAsync(Sql, ExecutionOptions.Default, message => messages.Add(message.Text), CancellationToken.None);

        result.ErrorMessage.Should().BeNull();
        JsonElement.Parse(api.Requests[^1].Body!).GetProperty("sql").GetString().Should().Be(Sql, "the user's SQL is sent as typed");
        var set = result.ResultSets.Should().ContainSingle().Subject;
        set.Columns.Select(column => column.Name).Should().Equal("id", "id", "price", "raw", "mixed");
        set.Columns.Select(column => column.ClrType).Should().Equal(typeof(long), typeof(long), typeof(double), typeof(byte[]), typeof(string));
        set.GetValue(0, 2).Should().Be(2.0, "a whole number in a REAL column is still REAL");
        set.GetValue(0, 3).Should().BeEquivalentTo(new byte[] { 1, 255 });
        set.GetValue(1, 3).Should().BeNull();
        set.GetValue(1, 4).Should().Be(7L);
        messages.Should().Contain("3 rows affected.");
    }

    [Fact]
    public void Named_parameters_become_numbered_ones_and_nulls_are_written_in()
    {
        D1Parameter[] parameters = [new() { ParameterName = "@table", Value = "it's" }, new() { ParameterName = "@schema", Value = DBNull.Value }];

        var (sql, values) = D1Command.Bind("SELECT '@table', @table -- @table\nWHERE @schema IS NULL OR n = @table", parameters);

        sql.Should().Be("SELECT '@table', ?1 -- @table\nWHERE NULL IS NULL OR n = ?1");
        values.Should().Equal("it's");
    }

    [Fact]
    public void Wrangler_tokens_are_read_and_a_global_key_is_refused_without_repeating_it()
    {
        WranglerLogin.ParseToken("""{"type":"oauth","token":"abc"}""").Should().Be("abc");
        foreach (var output in new[] { """{"type":"api_key","key":"s3cret","email":"a@example.test"}""", "s3cret" })
        {
            var parse = () => WranglerLogin.ParseToken(output);
            parse.Should().Throw<D1Exception>().Which.ToString().Should().NotContain("s3cret");
        }
    }

    [Fact]
    public async Task Wrangler_profile_names_cannot_carry_shell_syntax()
    {
        var read = () => new WranglerLogin().GetTokenAsync("a&calc", refresh: false, CancellationToken.None);
        await read.Should().ThrowAsync<D1Exception>();
    }

    private sealed class FakeLogin : ICloudflareLogin
    {
        public Queue<string> Tokens { get; set; } = new();

        public List<(string? Profile, bool Refresh)> Calls { get; } = [];

        public Task<string> GetTokenAsync(string? loginProfile, bool refresh, CancellationToken cancellationToken)
        {
            Calls.Add((loginProfile, refresh));
            return Task.FromResult(Tokens.Count > 1 ? Tokens.Dequeue() : Tokens.Peek());
        }
    }

    private sealed class FakeCloudflare : HttpMessageHandler
    {
        public FakeCloudflare() => Platform = new CloudflareD1Platform(Login, this);

        public CloudflareD1Platform Platform { get; }

        public FakeLogin Login { get; } = new();

        public List<(string? Token, string Path, string? Body)> Requests { get; } = [];

        public string Accounts { get; set; } = """[{"id":"acc","name":"Personal"}]""";

        public string Results { get; set; } = "[]";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = request.Headers.Authorization?.Parameter;
            var path = request.RequestUri!.PathAndQuery;
            Requests.Add((token, path, request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            if (token != Token)
            {
                return Reply(HttpStatusCode.Unauthorized, """{"success":false,"errors":[{"code":10000,"message":"Authentication error"}],"result":null}""");
            }

            var result = path.EndsWith("/raw", StringComparison.Ordinal) ? Results
                : path.Contains("/d1/database", StringComparison.Ordinal) ? $$"""[{"uuid":"{{StockId}}","name":"stock"},{"uuid":"22222222-2222-2222-2222-222222222222","name":"archive"}]"""
                : Accounts;
            return Reply(HttpStatusCode.OK, $$"""{"success":true,"errors":[],"messages":[],"result":{{result}}}""");
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, string json) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
