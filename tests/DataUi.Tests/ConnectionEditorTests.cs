using AwesomeAssertions;
using DataUi.App;
using DataUi.App.Services;
using DataUi.App.ViewModels;
using DataUi.Core.Connections;

namespace DataUi.Tests;

public sealed class ConnectionEditorTests
{
    [Fact]
    public async Task Port_shows_the_platform_default_and_follows_platform_changes_until_edited()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var services = await AppServices.CreateAsync(environment.Directory, environment.Secrets, new NoDialogs());
        var editor = new ConnectionEditorViewModel(services, []);

        editor.PortText.Should().Be("1433");
        editor.SelectedPlatform = services.Platforms.Get(DatabasePlatformKind.PostgreSql);
        editor.PortText.Should().Be("5432");

        editor.PortText = "6543";
        editor.SelectedPlatform = services.Platforms.Get(DatabasePlatformKind.MySql);
        editor.PortText.Should().Be("6543", "a port the user typed is kept");
    }

    [Fact]
    public async Task Existing_connection_without_a_port_shows_the_default()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var services = await AppServices.CreateAsync(environment.Directory, environment.Secrets, new NoDialogs());
        var profile = new ConnectionProfile { Name = "Reporting", Platform = DatabasePlatformKind.MySql, Host = "db.example.test", Username = "reader" };

        new ConnectionEditorViewModel(services, [], profile).PortText.Should().Be("3306");
    }

    [Theory]
    [InlineData(DatabasePlatformKind.PostgreSql, AuthenticationKind.AzureCli, true, "Database user (Entra)")]
    [InlineData(DatabasePlatformKind.MySql, AuthenticationKind.EntraInteractive, true, "Database user (Entra)")]
    [InlineData(DatabasePlatformKind.SqlServer, AuthenticationKind.EntraInteractive, true, "Account (login hint)")]
    [InlineData(DatabasePlatformKind.SqlServer, AuthenticationKind.AzureCli, false, null)]
    public async Task Entra_username_rules_follow_the_platform(
        DatabasePlatformKind platform, AuthenticationKind authentication, bool showsUsername, string? label)
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var services = await AppServices.CreateAsync(environment.Directory, environment.Secrets, new NoDialogs());
        var editor = new ConnectionEditorViewModel(services, []) { Name = "Azure", Host = "server.example.test" };

        editor.SelectedPlatform = services.Platforms.Get(platform);
        editor.SelectedAuthentication = editor.AuthenticationOptions.Single(option => option.Kind == authentication);

        editor.ShowUsername.Should().Be(showsUsername);
        if (label is not null)
        {
            editor.UsernameLabel.Should().Be(label);
        }

        await editor.SaveCommand.ExecuteAsync(null);
        if (platform == DatabasePlatformKind.SqlServer)
        {
            editor.Saved.Should().NotBeNull("SQL Server Entra needs no database user");
        }
        else
        {
            editor.StatusText.Should().Be("Enter the database user the Entra identity maps to.");
        }
    }

    private sealed class NoDialogs : IDialogService
    {
        public Task<bool> EditConnectionAsync(ConnectionEditorViewModel editor) => Task.FromResult(false);

        public Task<bool> ConfirmAsync(string title, string message, string confirmText) => Task.FromResult(false);

        public Func<HistorySearchViewModel, Task<string?>> PickFromHistory { get; set; } = _ => Task.FromResult<string?>(null);

        public Task<string?> PickFromHistoryAsync(HistorySearchViewModel search) => PickFromHistory(search);

        public string? ImageSavePath { get; set; }

        public List<object> Clipboard { get; } = [];

        public Task<string?> PickImageSavePathAsync(string suggestedFileName)
        {
            SuggestedImageName = suggestedFileName;
            return Task.FromResult(ImageSavePath);
        }

        public string? SuggestedImageName { get; private set; }

        public Task CopyImageAsync(Avalonia.Media.Imaging.Bitmap image)
        {
            Clipboard.Add(image.PixelSize);
            return Task.CompletedTask;
        }

        public Func<ExportDialogViewModel, bool> ShowExport { get; set; } = _ => false;

        public Task<bool> ShowExportAsync(ExportDialogViewModel options) => Task.FromResult(ShowExport(options));

        public string? SavePath { get; set; }

        public Task<string?> PickSavePathAsync(string title, string suggestedFileName, string typeName, string extension) => Task.FromResult(SavePath);

        public Func<RestoreDialogViewModel, bool> ShowRestore { get; set; } = _ => false;

        public Task<bool> ShowRestoreAsync(RestoreDialogViewModel restore) => Task.FromResult(ShowRestore(restore));

        public string? OpenPath { get; set; }

        public Task<string?> PickOpenFileAsync(string title, string typeName, IReadOnlyList<string> patterns) => Task.FromResult(OpenPath);

        public Task CopyTextAsync(string text)
        {
            Clipboard.Add(text);
            return Task.CompletedTask;
        }

        public Task<string?> PromptAsync(ConnectionProfile profile, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }
}
