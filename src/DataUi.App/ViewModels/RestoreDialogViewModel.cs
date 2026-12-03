using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataUi.App.Services;
using DataUi.Core.Connections;
using DataUi.Core.Restore;

namespace DataUi.App.ViewModels;

/// <summary>
/// Restores a dump into a new database on a connection with the vendor's own tool (SqlPackage,
/// psql, pg_restore or mysql), showing the tool's output as it runs.
/// </summary>
public sealed partial class RestoreDialogViewModel : ObservableObject
{
    public const string InstructionsPath = "docs/restoring-databases.md";

    private readonly AppServices services;
    private readonly IDialogService dialogs;
    private readonly Func<string, string?> findTool;
    private CancellationTokenSource? running;
    private string? suggestedName;

    public RestoreDialogViewModel(AppServices services, IDialogService dialogs, ConnectionProfile connection, Func<string, string?>? findTool = null)
    {
        this.services = services;
        this.dialogs = dialogs;
        this.findTool = findTool ?? ToolLocator.Find;
        Connection = connection;
    }

    public ConnectionProfile Connection { get; }

    public string Title => $"Restore a database to {Connection.Name}";

    /// <summary>On Azure SQL, SqlPackage creates a database at the default service tier, which is billed.</summary>
    public bool IsAzureSql => Connection.Platform == DatabasePlatformKind.SqlServer && PlatformIcon.IsAzureSql(Connection.Host);

    public ObservableCollection<string> Log { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial string? FilePath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormatText), nameof(OffersStopOnError))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial DumpFormat? Format { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial string TargetDatabase { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool StopOnFirstError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolMissing))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial string? ToolPath { get; set; }

    [ObservableProperty]
    public partial string? ToolHint { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand), nameof(CancelCommand))]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    public partial string Status { get; private set; } = "Choose a file to restore.";

    /// <summary>True once a restore has completed successfully, so the explorer can refresh.</summary>
    [ObservableProperty]
    public partial bool Succeeded { get; private set; }

    public bool ToolMissing => string.IsNullOrWhiteSpace(ToolPath) || !File.Exists(ToolPath);

    public bool OffersStopOnError => Format is not null and not DumpFormat.Bacpac;

    public string FormatText => Format switch
    {
        DumpFormat.Bacpac => "SQL Server .bacpac (restored with SqlPackage)",
        DumpFormat.PostgreSqlPlain => "PostgreSQL plain SQL dump (run with psql)",
        DumpFormat.PostgreSqlArchive => "PostgreSQL archive (restored with pg_restore)",
        DumpFormat.MySqlDump => "MySQL dump (run with the mysql client)",
        _ => FilePath is null ? string.Empty : "Not a file this connection can restore.",
    };

    partial void OnFilePathChanged(string? value)
    {
        Format = null;
        if (string.IsNullOrWhiteSpace(value) || (!File.Exists(value) && !Directory.Exists(value)))
        {
            return;
        }

        try
        {
            Format = DumpFiles.Detect(value, Connection.Platform);
        }
        catch (IOException exception)
        {
            Status = $"Cannot read the file: {exception.Message}";
            return;
        }

        // Suggest a name from the file unless the user has typed their own.
        if (string.IsNullOrWhiteSpace(TargetDatabase) || TargetDatabase == suggestedName)
        {
            TargetDatabase = suggestedName = DumpFiles.SuggestDatabaseName(value);
        }

        if (Format is { } format)
        {
            ToolPath = findTool(DumpFiles.ToolName(format));
            ToolHint = ToolPath is null
                ? $"{DumpFiles.ToolName(format)} was not found. {DumpFiles.InstallHint(format)} (see {InstructionsPath}), or enter its path."
                : null;
            Status = ToolPath is null ? "Install the restore tool, or enter its path, to continue." : "Ready to restore into a new database.";
        }
    }

    partial void OnToolPathChanged(string? value)
    {
        if (!ToolMissing)
        {
            ToolHint = null;
            Status = "Ready to restore into a new database.";
        }
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        var (typeName, patterns) = Connection.Platform switch
        {
            DatabasePlatformKind.SqlServer => ("SQL Server bacpac", new[] { "*.bacpac" }),
            DatabasePlatformKind.PostgreSql => ("PostgreSQL dump", new[] { "*.sql", "*.dump", "*.backup", "*.tar" }),
            _ => ("MySQL dump", new[] { "*.sql" }),
        };
        if (await dialogs.PickOpenFileAsync("Choose a file to restore", typeName, patterns) is { } path)
        {
            FilePath = path;
        }
    }

    private bool CanRestore() =>
        !IsRunning && Format is not null && !ToolMissing && !string.IsNullOrWhiteSpace(TargetDatabase) && !string.IsNullOrWhiteSpace(FilePath);

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreAsync()
    {
        using var cancellation = new CancellationTokenSource();
        running = cancellation;
        IsRunning = true;
        Succeeded = false;
        Log.Clear();
        var target = TargetDatabase.Trim();
        Status = $"Restoring into {target}…";
        try
        {
            var request = new RestoreRequest(Connection, FilePath!, target, Format!.Value, ToolPath!, StopOnFirstError);
            var exitCode = await Task.Run(
                () => services.Restore.RestoreAsync(request, line => Dispatcher.UIThread.Post(() => Log.Add(line)), cancellation.Token),
                CancellationToken.None);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Succeeded = exitCode == 0;
            Status = Succeeded
                ? $"Restored into {target}."
                : $"{DumpFiles.ToolName(Format.Value)} finished with exit code {exitCode}; see the log. The database {target} may be partly restored.";
        }
        catch (OperationCanceledException)
        {
            Status = $"Cancelled. The database {target} may be partly restored.";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Status = exception is InvalidOperationException ? exception.Message : services.Platforms.Get(Connection.Platform).DescribeError(exception);
        }
        finally
        {
            running = null;
            IsRunning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Cancel() => running?.Cancel();

    /// <summary>Stops a running restore when the dialog closes.</summary>
    public void Stop() => running?.Cancel();
}
