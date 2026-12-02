using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataUi.Core.Connections;
using DataUi.Core.Platforms;
using DataUi.Core.Storage;

namespace DataUi.App.ViewModels;

public sealed record AuthenticationOption(AuthenticationKind Kind, string DisplayName)
{
    public static string NameOf(AuthenticationKind kind) => kind switch
    {
        AuthenticationKind.EntraInteractive => "Microsoft Entra interactive (browser)",
        AuthenticationKind.AzureCli => "Azure CLI credential",
        AuthenticationKind.Password => "Username and password",
        _ => "None",
    };
}

/// <summary>Create or edit a connection profile, test it, and save it with its password.</summary>
public sealed partial class ConnectionEditorViewModel : ObservableObject
{
    private readonly AppServices services;
    private readonly Guid id;
    private readonly bool hasSavedPassword;

    public ConnectionEditorViewModel(AppServices services, IEnumerable<string> existingFolders, ConnectionProfile? existing = null, bool hasSavedPassword = false)
    {
        ArgumentNullException.ThrowIfNull(services);
        this.services = services;
        this.hasSavedPassword = hasSavedPassword;
        ExistingFolders = [.. existingFolders];
        Platforms = services.Platforms.All;
        IsNew = existing is null;
        id = existing?.Id ?? Guid.NewGuid();

        var profile = existing ?? new ConnectionProfile { Name = string.Empty, Platform = DatabasePlatformKind.SqlServer };
        SelectedPlatform = services.Platforms.Get(profile.Platform);
        Name = profile.Name;
        Folder = profile.Folder;
        SelectedAuthentication = AuthenticationOptions.FirstOrDefault(option => option.Kind == profile.Authentication) ?? DefaultAuthentication();
        Host = profile.Host;
        PortText = PortTextFor(profile.Port ?? SelectedPlatform.DefaultPort);
        Database = profile.Database;
        Username = profile.Username;
        SavePassword = profile.SavePassword;
        TenantId = profile.TenantId;
        Encrypt = profile.Encrypt;
        TrustServerCertificate = profile.TrustServerCertificate;
        FilePath = profile.FilePath;
    }

    public bool IsNew { get; }

    public string Title => IsNew ? "New connection" : $"Edit connection: {Name}";

    public IReadOnlyList<IDatabasePlatform> Platforms { get; }

    public IReadOnlyList<string> ExistingFolders { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AuthenticationOptions), nameof(IsServerBased), nameof(IsFileBased), nameof(IsSqlServer), nameof(PortWatermark), nameof(ShowAuthentication), nameof(UsernameLabel), nameof(ShowUsername))]
    public partial IDatabasePlatform SelectedPlatform { get; set; }

    public IReadOnlyList<AuthenticationOption> AuthenticationOptions =>
        [.. SelectedPlatform.AuthenticationKinds.Select(kind => new AuthenticationOption(kind, AuthenticationOption.NameOf(kind)))];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesPassword), nameof(UsesEntra), nameof(UsernameLabel), nameof(ShowUsername))]
    public partial AuthenticationOption? SelectedAuthentication { get; set; }

    [ObservableProperty]
    public partial string? Name { get; set; }

    [ObservableProperty]
    public partial string? Folder { get; set; }

    [ObservableProperty]
    public partial string? Host { get; set; }

    [ObservableProperty]
    public partial string? PortText { get; set; }

    [ObservableProperty]
    public partial string? Database { get; set; }

    [ObservableProperty]
    public partial string? Username { get; set; }

    [ObservableProperty]
    public partial string? Password { get; set; }

    [ObservableProperty]
    public partial bool SavePassword { get; set; }

    [ObservableProperty]
    public partial string? TenantId { get; set; }

    [ObservableProperty]
    public partial bool Encrypt { get; set; }

    [ObservableProperty]
    public partial bool TrustServerCertificate { get; set; }

    [ObservableProperty]
    public partial string? FilePath { get; set; }

    [ObservableProperty]
    public partial string? StatusText { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestCommand), nameof(SaveCommand))]
    public partial bool IsBusy { get; private set; }

    public bool IsServerBased => !SelectedPlatform.IsFileBased;

    public bool IsFileBased => SelectedPlatform.IsFileBased;

    public bool IsSqlServer => SelectedPlatform.Kind == DatabasePlatformKind.SqlServer;

    public bool ShowAuthentication => SelectedPlatform.AuthenticationKinds.Count > 1;

    public bool UsesPassword => SelectedAuthentication?.Kind == AuthenticationKind.Password;

    public bool UsesEntra => SelectedAuthentication?.Kind is AuthenticationKind.EntraInteractive or AuthenticationKind.AzureCli;

    /// <summary>
    /// SQL Server takes the Entra identity from the token, so a username is only a login hint there;
    /// PostgreSQL and MySQL also need the database user the Entra identity maps to.
    /// </summary>
    public bool ShowUsername => SelectedAuthentication?.Kind switch
    {
        AuthenticationKind.Password or AuthenticationKind.EntraInteractive => true,
        AuthenticationKind.AzureCli => !IsSqlServer,
        _ => false,
    };

    private bool RequiresUsername => UsesPassword || (UsesEntra && !IsSqlServer);

    public string UsernameLabel => UsesEntra
        ? IsSqlServer ? "Account (login hint)" : "Database user (Entra)"
        : "Username";

    public string PortWatermark => SelectedPlatform.DefaultPort is { } port ? $"Default {PortTextFor(port)}" : string.Empty;

    public string PasswordWatermark => hasSavedPassword ? "Saved; leave blank to keep" : string.Empty;

    /// <summary>Set by the view: closes the dialog with the save result.</summary>
    public Action<bool>? CloseRequested { get; set; }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task TestAsync()
    {
        if (!TryBuildProfile(out var profile))
        {
            return;
        }

        IsBusy = true;
        SetStatus("Connecting…", isError: false);
        try
        {
            var password = UsesPassword ? await ResolveTestPasswordAsync(profile) : null;
            var platform = services.Platforms.Get(profile.Platform);
            await using var connection = await Task.Run(() => platform.OpenAsync(profile, null, password, CancellationToken.None));
            SetStatus($"Connected. Server version {connection.ServerVersion}.", isError: false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            SetStatus(services.Platforms.Get(profile.Platform).DescribeError(exception), isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task SaveAsync()
    {
        if (!TryBuildProfile(out var profile))
        {
            return;
        }

        IsBusy = true;
        try
        {
            await services.Store.SaveConnectionAsync(profile);
            if (UsesPassword && !string.IsNullOrEmpty(Password))
            {
                await services.Connections.SetPasswordAsync(profile, Password);
            }
            else if (!UsesPassword || !profile.SavePassword)
            {
                await services.Secrets.DeleteAsync(SecretKeys.Password(profile.Id));
            }

            Saved = profile;
            CloseRequested?.Invoke(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            SetStatus(exception.Message, isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(false);

    /// <summary>The profile written by the last successful save.</summary>
    public ConnectionProfile? Saved { get; private set; }

    partial void OnSelectedPlatformChanged(IDatabasePlatform oldValue, IDatabasePlatform newValue)
    {
        // Follow the platform's default port unless the user typed their own.
        if (string.IsNullOrWhiteSpace(PortText) || PortText == PortTextFor(((IDatabasePlatform?)oldValue)?.DefaultPort))
        {
            PortText = PortTextFor(newValue.DefaultPort);
        }

        // Each platform's first authentication kind is its usual one (Entra for SQL Server, a password
        // for PostgreSQL and MySQL), so a platform change starts from that.
        SelectedAuthentication = DefaultAuthentication();
    }

    private bool CanRun() => !IsBusy;

    private AuthenticationOption? DefaultAuthentication() =>
        AuthenticationOptions is [var first, ..] ? first : null;

    private async Task<string?> ResolveTestPasswordAsync(ConnectionProfile profile) =>
        !string.IsNullOrEmpty(Password)
            ? Password
            : await services.Secrets.GetAsync(SecretKeys.Password(profile.Id));

    private bool TryBuildProfile(out ConnectionProfile profile)
    {
        profile = null!;
        var error = Validate(out var port);
        if (error is not null)
        {
            SetStatus(error, isError: true);
            return false;
        }

        profile = new ConnectionProfile
        {
            Id = id,
            Name = Name!.Trim(),
            Folder = ConnectionFolders.Normalise(Folder),
            Platform = SelectedPlatform.Kind,
            Authentication = SelectedAuthentication?.Kind ?? AuthenticationKind.None,
            Host = IsServerBased ? Trimmed(Host) : null,
            Port = IsServerBased ? port : null,
            Database = IsServerBased ? Trimmed(Database) : null,
            Username = ShowUsername ? Trimmed(Username) : null,
            SavePassword = SavePassword,
            TenantId = UsesEntra ? Trimmed(TenantId) : null,
            Encrypt = Encrypt,
            TrustServerCertificate = IsSqlServer && TrustServerCertificate,
            FilePath = IsFileBased ? Trimmed(FilePath) : null,
        };
        return true;
    }

    private string? Validate(out int? port)
    {
        port = null;
        if (string.IsNullOrWhiteSpace(Name))
        {
            return "Enter a name.";
        }

        if (IsFileBased)
        {
            return string.IsNullOrWhiteSpace(FilePath) ? "Choose the SQLite database file." : null;
        }

        if (string.IsNullOrWhiteSpace(Host))
        {
            return "Enter the host.";
        }

        if (!string.IsNullOrWhiteSpace(PortText))
        {
            if (!int.TryParse(PortText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed is < 1 or > 65535)
            {
                return "Port must be a number from 1 to 65535.";
            }

            port = parsed;
        }

        if (RequiresUsername && string.IsNullOrWhiteSpace(Username))
        {
            return UsesEntra ? "Enter the database user the Entra identity maps to." : "Enter the username.";
        }

        return null;
    }

    private void SetStatus(string text, bool isError)
    {
        StatusText = text;
        StatusIsError = isError;
    }

    private static string? PortTextFor(int? port) => port?.ToString(CultureInfo.InvariantCulture);

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
