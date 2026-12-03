using System.Diagnostics;
using System.Text;
using DataUi.Core.Connections;

namespace DataUi.Core.Restore;

public enum DumpFormat
{
    /// <summary>A SQL Server .bacpac, imported with SqlPackage.</summary>
    Bacpac,

    /// <summary>A plain-SQL PostgreSQL dump, run with psql.</summary>
    PostgreSqlPlain,

    /// <summary>A pg_dump custom, directory or tar archive, restored with pg_restore.</summary>
    PostgreSqlArchive,

    /// <summary>A mysqldump file, run with the mysql client.</summary>
    MySqlDump,
}

/// <summary>What to restore, and where: always into a new database.</summary>
/// <param name="StopOnFirstError">psql and mysql: stop at the first failing statement rather than carry on and report it.</param>
public sealed record RestoreRequest(ConnectionProfile Profile, string FilePath, string TargetDatabase, DumpFormat Format, string ToolPath, bool StopOnFirstError = false);

/// <summary>
/// How a platform runs its restore tool. Secrets never go in <see cref="Arguments"/>: they are in
/// <see cref="Environment"/> or in <see cref="TemporaryFiles"/>, which are deleted afterwards.
/// </summary>
/// <param name="StandardInput">A file to feed to the tool's standard input (mysql reads the dump that way).</param>
/// <param name="CreateDatabaseSql">Run on the server first when the tool does not create the database itself.</param>
public sealed record RestorePlan(
    string Tool,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    string? StandardInput,
    string? CreateDatabaseSql,
    IReadOnlyList<string> TemporaryFiles);

public static class DumpFiles
{
    /// <summary>The format of a dump for the platform, from its contents; null if the platform cannot restore it.</summary>
    public static DumpFormat? Detect(string path, DatabasePlatformKind platform)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (platform == DatabasePlatformKind.PostgreSql && Directory.Exists(path))
        {
            return File.Exists(Path.Combine(path, "toc.dat")) ? DumpFormat.PostgreSqlArchive : null;
        }

        var header = new byte[512];
        int read;
        using (var file = File.OpenRead(path))
        {
            read = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        }

        var isZip = read >= 4 && header[0] == 'P' && header[1] == 'K' && header[2] == 3 && header[3] == 4;
        return platform switch
        {
            DatabasePlatformKind.SqlServer => isZip ? DumpFormat.Bacpac : null,
            DatabasePlatformKind.PostgreSql =>
                (read >= 5 && Encoding.ASCII.GetString(header, 0, 5) == "PGDMP") || (read >= 262 && Encoding.ASCII.GetString(header, 257, 5) == "ustar")
                    ? DumpFormat.PostgreSqlArchive
                    : DumpFormat.PostgreSqlPlain,
            DatabasePlatformKind.MySql => isZip ? null : DumpFormat.MySqlDump,
            _ => null,
        };
    }

    public static string ToolName(DumpFormat format) => format switch
    {
        DumpFormat.Bacpac => "sqlpackage",
        DumpFormat.PostgreSqlPlain => "psql",
        DumpFormat.PostgreSqlArchive => "pg_restore",
        _ => "mysql",
    };

    /// <summary>A database name from the file name: sales.2026-12-03.sql gives sales_2026_12_03.</summary>
    public static string SuggestDatabaseName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(Path.TrimEndingDirectorySeparator(path));
        var cleaned = new string([.. name.Select(character => char.IsLetterOrDigit(character) ? character : '_')]).Trim('_');
        return cleaned.Length == 0 ? "restored" : char.IsDigit(cleaned[0]) ? "db_" + cleaned : cleaned;
    }

    /// <summary>One line on how to install a missing tool; docs/restoring-databases.md has the detail.</summary>
    public static string InstallHint(DumpFormat format) => format switch
    {
        DumpFormat.Bacpac => "Install SqlPackage: dotnet tool install -g microsoft.sqlpackage",
        DumpFormat.MySqlDump => "Install the MySQL client: winget install Oracle.MySQL (Windows), brew install mysql-client (macOS), apt install mysql-client (Linux)",
        _ => "Install the PostgreSQL client tools: winget install --interactive PostgreSQL.PostgreSQL.18 and choose Command Line Tools (Windows), brew install libpq (macOS), apt install postgresql-client (Linux)",
    };
}

/// <summary>Finds a command-line tool on the PATH or where its installer usually puts it.</summary>
public static class ToolLocator
{
    public static string? Find(string tool)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tool);
        var executable = OperatingSystem.IsWindows() ? tool + ".exe" : tool;
        var path = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries) ?? [];
        return path.Concat(KnownFolders(tool))
            .Select(folder => Path.Combine(folder.Trim('"'), executable))
            .FirstOrDefault(File.Exists);
    }

    private static IEnumerable<string> KnownFolders(string tool)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (tool == "sqlpackage")
        {
            yield return Path.Combine(home, ".dotnet", "tools");
            foreach (var folder in Newest(Path.Combine(programFiles, "Microsoft SQL Server"), "DAC", "bin"))
            {
                yield return folder;
            }

            yield break;
        }

        if (OperatingSystem.IsWindows())
        {
            var vendor = tool == "mysql" ? Path.Combine(programFiles, "MySQL") : Path.Combine(programFiles, "PostgreSQL");
            foreach (var folder in Newest(vendor, "bin"))
            {
                yield return folder;
            }

            yield break;
        }

        foreach (var folder in new[] { "/opt/homebrew/bin", "/opt/homebrew/opt/libpq/bin", "/opt/homebrew/opt/mysql-client/bin", "/usr/local/bin", "/usr/local/mysql/bin", "/Applications/Postgres.app/Contents/Versions/latest/bin", "/usr/bin" })
        {
            yield return folder;
        }

        foreach (var folder in Newest("/usr/lib/postgresql", "bin"))
        {
            yield return folder;
        }
    }

    // Versioned install folders, newest first: PostgreSQL\17\bin, MySQL\MySQL Server 8.4\bin.
    private static IEnumerable<string> Newest(string root, params string[] below)
    {
        if (!Directory.Exists(root))
        {
            return [];
        }

        return Directory.EnumerateDirectories(root)
            .OrderByDescending(folder => Version.TryParse(new string([.. Path.GetFileName(folder).Where(c => char.IsDigit(c) || c == '.')]).Trim('.'), out var version) ? version : new Version())
            .Select(folder => Path.Combine([folder, .. below]));
    }
}

/// <summary>
/// Restores a dump into a new database with the platform's own tool: checks the name is free,
/// creates the database where the tool does not, runs the tool with its output streamed, and
/// always deletes the temporary credential files. Cancelling stops the tool.
/// </summary>
public sealed class RestoreService(ConnectionFactory connections)
{
    /// <summary>Runs the restore; returns the tool's exit code (0 is success).</summary>
    public async Task<int> RestoreAsync(RestoreRequest request, Action<string> onOutput, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(onOutput);
        var profile = request.Profile;
        var platform = connections.Platforms.Get(profile.Platform);
        var catalog = platform.CatalogDatabase ?? profile.Database;

        await using (var connection = await connections.OpenAsync(profile, catalog, cancellationToken).ConfigureAwait(false))
        {
            var existing = await platform.GetDatabasesAsync(connection, cancellationToken).ConfigureAwait(false);
            if (existing.Contains(request.TargetDatabase, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"A database named {request.TargetDatabase} already exists; restores go into a new database.");
            }
        }

        var password = await connections.GetPasswordAsync(profile, cancellationToken).ConfigureAwait(false);
        var plan = await platform.CreateRestorePlanAsync(request, password, cancellationToken).ConfigureAwait(false);
        try
        {
            if (plan.CreateDatabaseSql is { } create)
            {
                onOutput($"Creating database {request.TargetDatabase}…");
                await using var connection = await connections.OpenAsync(profile, catalog, cancellationToken).ConfigureAwait(false);
                await using var command = connection.CreateCommand();
                command.CommandText = create;
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            onOutput($"Running {Path.GetFileName(plan.Tool)}…");
            return await RunAsync(plan, onOutput, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            foreach (var file in plan.TemporaryFiles)
            {
                File.Delete(file);
            }
        }
    }

    private static async Task<int> RunAsync(RestorePlan plan, Action<string> onOutput, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(plan.Tool)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = plan.StandardInput is not null,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in plan.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in plan.Environment)
        {
            start.Environment[name] = value;
        }

        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) { onOutput(e.Data); } };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) { onOutput(e.Data); } };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var stop = cancellationToken.Register(() =>
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // It had already exited.
            }
        });

        if (plan.StandardInput is { } input)
        {
            await using (var source = File.OpenRead(input))
            {
                try
                {
                    await source.CopyToAsync(process.StandardInput.BaseStream, cancellationToken).ConfigureAwait(false);
                }
                catch (IOException) when (process.HasExited)
                {
                    // The tool stopped reading (it failed or was cancelled); its exit code says why.
                }
            }

            process.StandardInput.Close();
        }

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return process.ExitCode;
    }
}
