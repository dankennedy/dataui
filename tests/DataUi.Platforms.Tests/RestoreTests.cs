using System.Diagnostics;
using System.Globalization;
using AwesomeAssertions;
using DataUi.Core.Restore;

namespace DataUi.Platforms.Tests;

/// <summary>
/// Restores with the vendors' tools against the containers. Each test skips when its tool is not
/// installed (see docs/restoring-databases.md).
/// </summary>
public sealed class SqlServerRestoreTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    [Fact]
    public async Task A_bacpac_restores_into_a_new_database_and_an_existing_name_is_refused()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var tool = ToolLocator.Find("sqlpackage");
        Assert.SkipWhen(tool is null, "SqlPackage is not installed.");
        var profile = fixture.Profile;
        var password = await fixture.Connections.GetPasswordAsync(profile, CancellationToken.None);
        var bacpac = Path.Combine(Path.GetTempPath(), "dataui-tests", $"{Guid.NewGuid():N}.bacpac");
        Directory.CreateDirectory(Path.GetDirectoryName(bacpac)!);
        var server = $"{profile.Host},{profile.Port!.Value.ToString(CultureInfo.InvariantCulture)}";
        await RunAsync(tool!, "/Action:Export", $"/SourceServerName:{server}", "/SourceDatabaseName:sales", $"/SourceUser:{profile.Username}",
            $"/SourcePassword:{password}", "/SourceTrustServerCertificate:True", $"/TargetFile:{bacpac}");

        var target = $"sales_restored_{Guid.NewGuid():N}"[..24];
        var output = new List<string>();
        var service = new RestoreService(fixture.Connections);
        var exitCode = await service.RestoreAsync(new RestoreRequest(profile, bacpac, target, DumpFormat.Bacpac, tool!), output.Add, CancellationToken.None);

        exitCode.Should().Be(0, string.Join(Environment.NewLine, output));
        await using (var connection = await fixture.Connections.OpenAsync(profile, target, CancellationToken.None))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT (SELECT COUNT(*) FROM crm.customer) + (SELECT COUNT(*) FROM dbo.orders)";
            Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture).Should().BeGreaterThan(0);
        }

        var again = () => service.RestoreAsync(new RestoreRequest(profile, bacpac, target, DumpFormat.Bacpac, tool!), _ => { }, CancellationToken.None);
        (await again.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*already exists*");
        Directory.EnumerateFiles(Path.Combine(Path.GetTempPath(), "DataUi"), "*.rsp").Should().BeEmpty("the credential file is deleted");

        await using (var master = await fixture.Connections.OpenAsync(profile, "master", CancellationToken.None))
        await using (var drop = master.CreateCommand())
        {
            drop.CommandText = $"ALTER DATABASE [{target}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{target}];";
            await drop.ExecuteNonQueryAsync();
        }

        File.Delete(bacpac);
    }

    private static async Task RunAsync(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync() + await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        process.ExitCode.Should().Be(0, output);
    }
}

public sealed class PostgreSqlRestoreTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task A_plain_sql_dump_with_copy_data_restores_through_psql()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var tool = ToolLocator.Find("psql");
        Assert.SkipWhen(tool is null, "psql is not installed.");
        var dump = Path.Combine(Path.GetTempPath(), "dataui-tests", $"{Guid.NewGuid():N}.sql");
        Directory.CreateDirectory(Path.GetDirectoryName(dump)!);
        await File.WriteAllTextAsync(dump,
            "CREATE TABLE public.city (id integer PRIMARY KEY, name text);\n" +
            "COPY public.city (id, name) FROM stdin;\n1\tLondon\n2\tLeeds\n\\.\n");
        var target = $"restored_{Guid.NewGuid():N}"[..20];

        var output = new List<string>();
        var exitCode = await new RestoreService(fixture.Connections).RestoreAsync(
            new RestoreRequest(fixture.Profile, dump, target, DumpFormat.PostgreSqlPlain, tool!, StopOnFirstError: true), output.Add, CancellationToken.None);

        exitCode.Should().Be(0, string.Join(Environment.NewLine, output));
        await using var connection = await fixture.Connections.OpenAsync(fixture.Profile, target, CancellationToken.None);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM public.city";
        (await command.ExecuteScalarAsync()).Should().Be(2L);
    }
}

public sealed class MySqlRestoreTests(MySqlFixture fixture) : IClassFixture<MySqlFixture>
{
    [Fact]
    public async Task A_mysqldump_with_a_delimited_procedure_restores_through_the_mysql_client()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var tool = ToolLocator.Find("mysql");
        Assert.SkipWhen(tool is null, "The mysql client is not installed.");
        var dump = Path.Combine(Path.GetTempPath(), "dataui-tests", $"{Guid.NewGuid():N}.sql");
        Directory.CreateDirectory(Path.GetDirectoryName(dump)!);
        await File.WriteAllTextAsync(dump,
            "CREATE TABLE city (id INT PRIMARY KEY, name VARCHAR(20));\nINSERT INTO city VALUES (1,'London'),(2,'Leeds');\n" +
            "DELIMITER ;;\nCREATE PROCEDURE city_count() BEGIN SELECT COUNT(*) FROM city; END ;;\nDELIMITER ;\n");
        var target = $"restored_{Guid.NewGuid():N}"[..20];

        var output = new List<string>();
        var exitCode = await new RestoreService(fixture.Connections).RestoreAsync(
            new RestoreRequest(fixture.Profile, dump, target, DumpFormat.MySqlDump, tool!), output.Add, CancellationToken.None);

        exitCode.Should().Be(0, string.Join(Environment.NewLine, output));
        await using var connection = await fixture.Connections.OpenAsync(fixture.Profile, target, CancellationToken.None);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM city";
        Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture).Should().Be(2);
    }
}
