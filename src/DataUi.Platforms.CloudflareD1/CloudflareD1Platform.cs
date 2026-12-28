using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using DataUi.Core.Connections;
using DataUi.Core.Platforms;

namespace DataUi.Platforms.CloudflareD1;

/// <summary>Cloudflare D1 (hosted SQLite) over Cloudflare's REST API (decision 0022).</summary>
[SuppressMessage("Design", "CA1001", Justification = "One platform, and so one HttpClient, lives as long as the app.")]
public sealed class CloudflareD1Platform : SqliteDialectPlatformBase
{
    private static readonly Uri CloudflareApi = new("https://api.cloudflare.com/client/v4/");

    private readonly ICloudflareLogin login;
    private readonly HttpClient http;
    private readonly Uri baseAddress;

    public CloudflareD1Platform()
        : this(new WranglerLogin(), new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15), AutomaticDecompression = System.Net.DecompressionMethods.All })
    {
    }

    /// <summary>For tests: another sign-in, transport or address (a local D1 has the same API).</summary>
    public CloudflareD1Platform(ICloudflareLogin login, HttpMessageHandler handler, Uri? baseAddress = null)
    {
        this.login = login;
        http = new HttpClient(handler);
        this.baseAddress = baseAddress ?? CloudflareApi;
    }

    public override DatabasePlatformKind Kind => DatabasePlatformKind.CloudflareD1;

    public override string DisplayName => "Cloudflare D1";

    public override IReadOnlyList<AuthenticationKind> AuthenticationKinds { get; } =
        [AuthenticationKind.CloudflareLogin, AuthenticationKind.ApiToken, AuthenticationKind.ConnectionString];

    // D1 keeps its own tables under _cf_ and refuses to describe them.
    protected override string UserObjects => $"""{base.UserObjects} AND m.name NOT LIKE '\_cf\_%' ESCAPE '\'""";

    protected override string DatabasesSql => throw new NotSupportedException("D1 databases are listed by Cloudflare's API, not by SQL.");

    public override async Task<IReadOnlyList<string>> GetDatabasesAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var d1 = (D1Connection)connection;
        var databases = await d1.Client.GetDatabasesAsync(d1.Account, null, cancellationToken).ConfigureAwait(false);
        return [.. databases.Select(database => database.Name)];
    }

    /// <param name="password">The API token or the connection string, whichever the profile uses.</param>
    public override async Task<DbConnection> OpenAsync(
        ConnectionProfile profile, string? database, string? password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var account = profile.AccountId;
        var target = database ?? profile.Database;
        D1TokenProvider tokens;
        switch (profile.Authentication)
        {
            case AuthenticationKind.CloudflareLogin:
                tokens = (refresh, token) => login.GetTokenAsync(profile.LoginProfile, refresh, token);
                break;
            case AuthenticationKind.ApiToken:
                tokens = Fixed(Required(password, "Enter the API token."));
                break;
            case AuthenticationKind.ConnectionString:
                var parsed = D1ConnectionString.Parse(Required(password, "Enter the connection string."));
                account = parsed.AccountId;
                target ??= parsed.Database;
                tokens = Fixed(parsed.ApiToken);
                break;
            default:
                throw new NotSupportedException($"{DisplayName} does not support {profile.Authentication} authentication.");
        }

        var connection = new D1Connection(new D1Client(http, baseAddress, tokens), account, target);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;

        static D1TokenProvider Fixed(string token) => (_, _) => Task.FromResult(token);
    }

    private static string Required(string? secret, string message) =>
        string.IsNullOrWhiteSpace(secret) ? throw new D1Exception(message) : secret.Trim();
}
