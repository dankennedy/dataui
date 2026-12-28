using Avalonia.Media;
using Avalonia.Media.Immutable;
using DataUi.Core.Connections;

namespace DataUi.App.ViewModels;

/// <summary>The logo resource key and brand colour shown for a connection.</summary>
public sealed record PlatformIcon(string IconKey, IBrush Brush)
{
    // Azure SQL Database endpoints in the public and sovereign clouds.
    private static readonly string[] AzureSqlHostSuffixes =
    [
        ".database.windows.net",
        ".database.usgovcloudapi.net",
        ".database.chinacloudapi.cn",
    ];

    // Brand colours, lightened where the official one is unreadable on a dark background.
    private static readonly PlatformIcon SqlServer = new("IconPlatformSqlServer", new ImmutableSolidColorBrush(Color.FromRgb(0xCC, 0x29, 0x27)));
    private static readonly PlatformIcon AzureSql = new("IconPlatformAzureSql", new ImmutableSolidColorBrush(Color.FromRgb(0x00, 0x89, 0xD6)));
    private static readonly PlatformIcon PostgreSql = new("IconPlatformPostgreSql", new ImmutableSolidColorBrush(Color.FromRgb(0x5A, 0x7F, 0xD8)));
    private static readonly PlatformIcon MySql = new("IconPlatformMySql", new ImmutableSolidColorBrush(Color.FromRgb(0xE4, 0x8E, 0x00)));
    private static readonly PlatformIcon Sqlite = new("IconPlatformSqlite", new ImmutableSolidColorBrush(Color.FromRgb(0x2E, 0x8B, 0xB8)));
    private static readonly PlatformIcon CloudflareD1 = new("IconPlatformCloudflare", new ImmutableSolidColorBrush(Color.FromRgb(0xF3, 0x80, 0x20)));

    public static PlatformIcon For(ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.Platform switch
        {
            DatabasePlatformKind.SqlServer => IsAzureSql(profile.Host) ? AzureSql : SqlServer,
            DatabasePlatformKind.PostgreSql => PostgreSql,
            DatabasePlatformKind.MySql => MySql,
            DatabasePlatformKind.Sqlite => Sqlite,
            DatabasePlatformKind.CloudflareD1 => CloudflareD1,
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile.Platform, "Unknown platform."),
        };
    }

    public static bool IsAzureSql(string? host)
    {
        var name = host?.Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        // "tcp:server.database.windows.net" is a common way to write the host.
        if (name.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
        {
            name = name[4..];
        }

        return AzureSqlHostSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }
}
