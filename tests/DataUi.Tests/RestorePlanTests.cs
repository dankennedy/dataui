using System.Text;
using AwesomeAssertions;
using DataUi.Core.Connections;
using DataUi.Core.Restore;
using DataUi.Platforms.MySql;
using DataUi.Platforms.PostgreSql;
using DataUi.Platforms.SqlServer;

namespace DataUi.Tests;

public sealed class RestorePlanTests
{
    private const string Secret = "p@ss \"word\" \\ x";

    [Fact]
    public void Dump_formats_are_detected_from_their_contents()
    {
        using var folder = new TemporaryFolder();
        var bacpac = folder.Write("db.bacpac", [(byte)'P', (byte)'K', 3, 4, 0]);
        var custom = folder.Write("db.dump", Encoding.ASCII.GetBytes("PGDMP\x01\x0e"));
        var plain = folder.Write("db.sql", Encoding.UTF8.GetBytes("-- PostgreSQL database dump\nCREATE TABLE t (id int);"));
        var tar = folder.Write("db.tar", [.. new byte[257], .. Encoding.ASCII.GetBytes("ustar"), .. new byte[10]]);

        DumpFiles.Detect(bacpac, DatabasePlatformKind.SqlServer).Should().Be(DumpFormat.Bacpac);
        DumpFiles.Detect(plain, DatabasePlatformKind.SqlServer).Should().BeNull("only .bacpac files restore to SQL Server");
        DumpFiles.Detect(custom, DatabasePlatformKind.PostgreSql).Should().Be(DumpFormat.PostgreSqlArchive);
        DumpFiles.Detect(tar, DatabasePlatformKind.PostgreSql).Should().Be(DumpFormat.PostgreSqlArchive);
        DumpFiles.Detect(plain, DatabasePlatformKind.PostgreSql).Should().Be(DumpFormat.PostgreSqlPlain);
        DumpFiles.Detect(plain, DatabasePlatformKind.MySql).Should().Be(DumpFormat.MySqlDump);
        DumpFiles.SuggestDatabaseName(Path.Combine("x", "sales.2026-12-03.sql")).Should().Be("sales_2026_12_03");
        DumpFiles.SuggestDatabaseName("2026 backup.bacpac").Should().Be("db_2026_backup");
    }

    [Fact]
    public async Task PostgreSQL_plain_dumps_run_through_psql_with_the_password_in_the_environment()
    {
        var profile = Profile(DatabasePlatformKind.PostgreSql, port: 5433, encrypt: true);
        var plan = await new PostgreSqlPlatform(new NoTokens()).CreateRestorePlanAsync(
            new RestoreRequest(profile, "dump.sql", "sales \"copy\"", DumpFormat.PostgreSqlPlain, "psql", StopOnFirstError: true), Secret, CancellationToken.None);

        plan.Arguments.Should().Equal("--host=db.example.test", "--port=5433", "--username=reader", "--dbname=sales \"copy\"",
            "--no-psqlrc", "--echo-errors", "--file=dump.sql", "--set", "ON_ERROR_STOP=1");
        plan.Environment["PGPASSWORD"].Should().Be(Secret);
        plan.Environment["PGSSLMODE"].Should().Be("require");
        plan.CreateDatabaseSql.Should().Be("CREATE DATABASE \"sales \"\"copy\"\"\"");
        plan.TemporaryFiles.Should().BeEmpty();
    }

    [Fact]
    public async Task PostgreSQL_archives_restore_through_pg_restore_without_owners_or_grants()
    {
        var plan = await new PostgreSqlPlatform(new NoTokens()).CreateRestorePlanAsync(
            new RestoreRequest(Profile(DatabasePlatformKind.PostgreSql), "db.dump", "sales", DumpFormat.PostgreSqlArchive, "pg_restore"), Secret, CancellationToken.None);

        plan.Arguments.Should().ContainInOrder("--no-owner", "--no-privileges", "--verbose", "db.dump").And.NotContain("--exit-on-error");
    }

    [Fact]
    public async Task MySQL_reads_the_dump_on_stdin_with_the_password_in_a_deleted_later_options_file()
    {
        var plan = await new MySqlPlatform(new NoTokens()).CreateRestorePlanAsync(
            new RestoreRequest(Profile(DatabasePlatformKind.MySql), "dump.sql", "sales`x", DumpFormat.MySqlDump, "mysql"), Secret, CancellationToken.None);
        try
        {
            plan.Arguments[0].Should().StartWith("--defaults-extra-file=", "the mysql client requires it first");
            plan.Arguments.Should().Contain(["--database=sales`x", "--force", "--ssl-mode=PREFERRED"]);
            plan.StandardInput.Should().Be("dump.sql");
            plan.CreateDatabaseSql.Should().Be("CREATE DATABASE `sales``x`");
            (await File.ReadAllTextAsync(plan.TemporaryFiles.Single())).Should().Be("[client]\npassword=\"p@ss \\\"word\\\" \\\\ x\"\n");
        }
        finally
        {
            File.Delete(plan.TemporaryFiles.Single());
        }
    }

    [Fact]
    public async Task No_plan_puts_a_secret_on_the_command_line()
    {
        var sqlServer = await new SqlServerPlatform(new NoTokens()).CreateRestorePlanAsync(
            new RestoreRequest(Profile(DatabasePlatformKind.SqlServer), "db.bacpac", "sales", DumpFormat.Bacpac, "sqlpackage"), Secret, CancellationToken.None);
        try
        {
            sqlServer.Arguments.Should().NotContain(argument => argument.Contains("p@ss", StringComparison.Ordinal));
            sqlServer.Arguments[^1].Should().Be("@" + sqlServer.TemporaryFiles.Single(), "SqlPackage reads its credentials from a response file");
            (await File.ReadAllTextAsync(sqlServer.TemporaryFiles.Single())).Should().Contain($"/TargetPassword:{Secret}");
        }
        finally
        {
            File.Delete(sqlServer.TemporaryFiles.Single());
        }
    }

    private static ConnectionProfile Profile(DatabasePlatformKind platform, int? port = null, bool encrypt = false) => new()
    {
        Name = "Test",
        Platform = platform,
        Authentication = AuthenticationKind.Password,
        Host = "db.example.test",
        Port = port,
        Username = "reader",
        Encrypt = encrypt,
    };

    private sealed class NoTokens : IAccessTokenSource
    {
        public Task<AccessTokenResult> GetTokenAsync(ConnectionProfile profile, string scope, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Password profiles need no token.");
    }

    private sealed class TemporaryFolder : IDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), "dataui-tests", Guid.NewGuid().ToString("N"));

        public TemporaryFolder() => Directory.CreateDirectory(path);

        public string Write(string name, byte[] contents)
        {
            var file = Path.Combine(path, name);
            File.WriteAllBytes(file, contents);
            return file;
        }

        public void Dispose() => Directory.Delete(path, recursive: true);
    }
}
