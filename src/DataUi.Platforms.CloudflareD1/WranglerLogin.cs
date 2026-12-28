using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DataUi.Platforms.CloudflareD1;

/// <summary>Tokens from a Cloudflare sign-in that something else keeps, so they can be renewed.</summary>
public interface ICloudflareLogin
{
    /// <param name="loginProfile">The named sign-in to use; null for the default.</param>
    /// <param name="refresh">True when the last token was rejected, so a cached one must not be returned.</param>
    Task<string> GetTokenAsync(string? loginProfile, bool refresh, CancellationToken cancellationToken);
}

/// <summary>
/// The account signed in with <c>wrangler login</c>, read through <c>wrangler auth token</c>, which is
/// Wrangler's documented way to share it and renews an expired token first.
/// </summary>
public sealed partial class WranglerLogin : ICloudflareLogin
{
    private const string SignInHint = "Run \"wrangler login\" in a terminal, then try again.";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    // Starting Wrangler takes a second or more, so tokens are kept until Cloudflare rejects one.
    private readonly ConcurrentDictionary<string, string> tokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> gates = new(StringComparer.Ordinal);

    public async Task<string> GetTokenAsync(string? loginProfile, bool refresh, CancellationToken cancellationToken)
    {
        var key = loginProfile ?? string.Empty;

        // npm installs Wrangler on Windows as a .cmd file, whose arguments cmd.exe interprets.
        if (key.Length > 0 && !ProfileName().IsMatch(key))
        {
            throw new D1Exception("A Wrangler profile name may only hold letters, digits, '-' and '_'.");
        }

        tokens.TryGetValue(key, out var rejected);
        var gate = gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another caller may have renewed it while this one waited.
            if (tokens.TryGetValue(key, out var cached) && (!refresh || cached != rejected))
            {
                return cached;
            }

            return tokens[key] = await RunAsync(loginProfile, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The token in the output of <c>wrangler auth token --json</c>.</summary>
    /// <exception cref="D1Exception">Wrangler holds a kind of credential that is not a token.</exception>
    public static string ParseToken(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        try
        {
            using var document = JsonDocument.Parse(output);
            if (document.RootElement.TryGetProperty("token", out var token) && token.GetString() is { Length: > 0 } value)
            {
                return value;
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // Not chained: the output may hold the credential.
            throw new D1Exception("Wrangler's sign-in could not be read. Update it with \"npm install -g wrangler\".");
        }

        throw new D1Exception("Wrangler is set up with a global API key, which DataUi does not use. " + SignInHint);
    }

    private static async Task<string> RunAsync(string? loginProfile, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(Find())
        {
            // Wrangler reads .env and its configuration from the working directory.
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "auth", "token", "--json" })
        {
            start.ArgumentList.Add(argument);
        }

        if (loginProfile is not null)
        {
            start.ArgumentList.Add("--profile");
            start.ArgumentList.Add(loginProfile);
        }

        start.Environment["NO_COLOR"] = "1";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception exception)
        {
            throw new D1Exception($"Wrangler could not be started: {exception.Message}", exception);
        }

        try
        {
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var text = await output.ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            return process.ExitCode == 0
                ? ParseToken(text)
                : throw new D1Exception($"Wrangler is not signed in to Cloudflare{(loginProfile is null ? string.Empty : $" with the profile '{loginProfile}'")}. {SignInHint}");
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // It ended by itself in the meantime.
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new D1Exception($"Wrangler did not answer within {Timeout.TotalSeconds:0} seconds.");
        }
    }

    private static string Find()
    {
        string[] names = OperatingSystem.IsWindows() ? ["wrangler.exe", "wrangler.cmd"] : ["wrangler"];
        var folders = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries) ?? [];
        return folders.SelectMany(folder => names.Select(name => Path.Combine(folder.Trim('"'), name))).FirstOrDefault(File.Exists)
            ?? throw new D1Exception("Wrangler was not found on the PATH. Install it with \"npm install -g wrangler\" and run \"wrangler login\", or use an API token.");
    }

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex ProfileName();
}
