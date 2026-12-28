using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataUi.App.Services;
using DataUi.Core.Storage;

namespace DataUi.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly AppServices services;
    private readonly IDialogService dialogs;
    private int consoleCounter;
    private Task? initialisation;

    public MainWindowViewModel(AppServices services, IDialogService dialogs)
    {
        ArgumentNullException.ThrowIfNull(services);
        this.services = services;
        this.dialogs = dialogs;
        Explorer = new ExplorerViewModel(services);
        Explorer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ExplorerViewModel.SelectedNode))
            {
                NotifyNodeCommands();
            }
        };
    }

    public ExplorerViewModel Explorer { get; }

    public ObservableCollection<DocumentViewModel> Documents { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedConsole))]
    public partial DocumentViewModel? SelectedDocument { get; set; }

    /// <summary>The selected tab when it is a console.</summary>
    public QueryDocumentViewModel? SelectedConsole => SelectedDocument as QueryDocumentViewModel;

    [ObservableProperty]
    public partial string StatusText { get; private set; } = "Ready";

    public string DataLocation => services.Store.DatabasePath;

    /// <summary>Loads the explorer; runs once however often it is called.</summary>
    public Task InitialiseAsync() => initialisation ??= InitialiseCoreAsync();

    private async Task InitialiseCoreAsync()
    {
        await Explorer.LoadAsync();
        StatusText = Explorer.Connections.Count == 0
            ? "No connections yet. Use + in the explorer to add one."
            : Explorer.Connections.Count == 1 ? "1 connection" : $"{Explorer.Connections.Count} connections";
    }

    /// <summary>Opens a console on the selected node's connection, and its database if it is below one.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedConnection))]
    private void OpenConsole()
    {
        var node = Explorer.SelectedNode;
        if (node?.Profile is not { } selected || Explorer.Connections.FirstOrDefault(p => p.Id == selected.Id) is not { } profile)
        {
            return;
        }

        var document = new QueryDocumentViewModel($"console_{++consoleCounter}", services, dialogs, profile, node.Database);
        AddDocument(document);
        SelectedDocument = document;
    }

    /// <summary>
    /// Opens a console on the selected view or routine's database holding its source, as DataGrip
    /// does on double-click.
    /// </summary>
    [RelayCommand]
    private async Task OpenDefinitionAsync()
    {
        if (Explorer.SelectedNode is ObjectNodeViewModel { HasDefinition: true } node)
        {
            await OpenScriptAsync(node);
        }
    }

    /// <summary>Opens the SQL that creates the selected object (a table with its constraints and indexes) in a new console.</summary>
    [RelayCommand(CanExecute = nameof(IsObjectSelected))]
    private Task GenerateDdlAsync() =>
        Explorer.SelectedNode is ObjectNodeViewModel node ? OpenScriptAsync(node) : Task.CompletedTask;

    private bool IsObjectSelected() => Explorer.SelectedNode is ObjectNodeViewModel;

    private async Task OpenScriptAsync(ObjectNodeViewModel node)
    {
        if (node is not { Profile: { } profile, Database: { } database })
        {
            return;
        }

        var item = node.SchemaObject;
        var name = item.Schema is null ? item.Name : $"{item.Schema}.{item.Name}";
        StatusText = $"Loading the definition of {name}…";
        try
        {
            var definition = await Task.Run(() => services.Schema.GetDefinitionAsync(profile, database, item, CancellationToken.None));
            if (definition is null)
            {
                StatusText = $"The server did not return a definition for {name}; it may be encrypted, or you may lack permission to view it.";
                return;
            }

            var document = new QueryDocumentViewModel(name, services, dialogs, profile, database, definition);
            AddDocument(document);
            SelectedDocument = document;
            StatusText = $"Opened the definition of {name}.";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            StatusText = $"Could not load the definition of {name}: {services.Platforms.Get(profile.Platform).DescribeError(exception)}";
        }
    }

    [RelayCommand]
    private async Task CloseConsoleAsync(DocumentViewModel? document)
    {
        if (document is null)
        {
            return;
        }

        var index = Documents.IndexOf(document);
        if (document is QueryDocumentViewModel console)
        {
            console.SchemaChanged -= OnSchemaChanged;
            console.ExportRequested -= OnExportRequested;
        }

        Documents.Remove(document);
        await document.DisposeAsync();
        if (Documents.Count > 0 && (SelectedDocument is null || SelectedDocument == document))
        {
            SelectedDocument = Documents[Math.Min(index, Documents.Count - 1)];
        }
    }

    [RelayCommand]
    private async Task NewConnectionAsync()
    {
        var editor = new ConnectionEditorViewModel(services, Explorer.Folders)
        {
            Folder = Explorer.SelectedNode is FolderNodeViewModel folder ? folder.Path : Explorer.SelectedNode?.Profile?.Folder,
        };
        if (await dialogs.EditConnectionAsync(editor))
        {
            await Explorer.LoadAsync();
            StatusText = $"Saved connection {editor.Saved!.Name}.";
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedConnection))]
    private async Task EditConnectionAsync()
    {
        if (Explorer.SelectedNode?.Profile is not { } selected)
        {
            return;
        }

        var hasPassword = await services.Secrets.GetAsync(SecretKeys.Password(selected.Id)) is not null;
        var editor = new ConnectionEditorViewModel(services, Explorer.Folders, selected, hasPassword);
        if (await dialogs.EditConnectionAsync(editor))
        {
            await Explorer.LoadAsync();
            StatusText = $"Saved connection {editor.Saved!.Name}. Open consoles keep their settings until reconnected.";
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedConnection))]
    private async Task DeleteConnectionAsync()
    {
        if (Explorer.SelectedNode?.Profile is not { } selected
            || !await dialogs.ConfirmAsync("Delete connection", $"Delete '{selected.Name}', its saved password and its cached schema?", "Delete"))
        {
            return;
        }

        await services.Store.DeleteConnectionAsync(selected.Id);
        await services.Connections.ForgetAsync(selected.Id);
        await Explorer.LoadAsync();
        StatusText = $"Deleted connection {selected.Name}.";
    }

    /// <summary>Opens a relationship diagram on the selected database, starting from the selected table if one is.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedDatabase))]
    private void OpenRelationships()
    {
        if (Explorer.SelectedNode is not { Profile: { } selected, Database: { } database } node
            || Explorer.Connections.FirstOrDefault(profile => profile.Id == selected.Id) is not { } profile)
        {
            return;
        }

        var start = node is ObjectNodeViewModel { SchemaObject.Kind: Core.Schema.SchemaObjectKind.Table or Core.Schema.SchemaObjectKind.View } table
            ? DiagramDocumentViewModel.NameOf(table.SchemaObject)
            : null;
        var diagram = new DiagramDocumentViewModel(services, dialogs, profile, database, start);
        Documents.Add(diagram);
        SelectedDocument = diagram;
    }

    /// <summary>Saves every connection to a JSON file, without passwords, to import on another machine.</summary>
    [RelayCommand]
    private async Task ExportConnectionsAsync()
    {
        var connections = Explorer.Connections.ToList();
        if (connections.Count == 0)
        {
            StatusText = "There are no connections to export.";
            return;
        }

        if (await dialogs.PickSavePathAsync("Export connections", "dataui-connections.json", "DataUi connections", ".json") is not { } path)
        {
            return;
        }

        await DataUi.Storage.ConnectionFile.WriteAsync(path, connections);
        StatusText = $"Exported {connections.Count} connections to {path}. Passwords are not included.";
    }

    /// <summary>Adds the connections in an exported file; one already here (same id) is updated.</summary>
    [RelayCommand]
    private async Task ImportConnectionsAsync()
    {
        if (await dialogs.PickOpenFileAsync("Import connections", "DataUi connections", ["*.json"]) is not { } path)
        {
            return;
        }

        IReadOnlyList<Core.Connections.ConnectionProfile> imported;
        try
        {
            imported = await DataUi.Storage.ConnectionFile.ReadAsync(path);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            StatusText = $"Could not import {Path.GetFileName(path)}: {exception.Message}";
            return;
        }

        var existing = Explorer.Connections.Select(profile => profile.Id).ToHashSet();
        foreach (var profile in imported)
        {
            await services.Store.SaveConnectionAsync(profile);
        }

        await Explorer.LoadAsync();
        var added = imported.Count(profile => !existing.Contains(profile.Id));
        StatusText = $"Imported {imported.Count} connections ({added} new, {imported.Count - added} updated). Passwords are asked for on first use.";
    }

    /// <summary>Restores a dump into a new database on the selected connection.</summary>
    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreDatabaseAsync()
    {
        if (Explorer.SelectedNode?.Profile is not { } selected
            || Explorer.Connections.FirstOrDefault(profile => profile.Id == selected.Id) is not { } profile)
        {
            return;
        }

        if (await dialogs.ShowRestoreAsync(new RestoreDialogViewModel(services, dialogs, profile)))
        {
            // The new database appears in the explorer and the consoles' pickers.
            await RefreshAfterSchemaChangeAsync(new SchemaChangedEventArgs(profile, [], databaseListChanged: true));
        }
    }

    private bool CanRestore() => Explorer.SelectedNode?.Profile is { } profile && !Core.Connections.DatabasePlatformKinds.IsSqliteDialect(profile.Platform);

    private bool HasSelectedDatabase() => Explorer.SelectedNode is { Profile: not null, Database: not null };

    /// <summary>Searches query history and inserts the chosen SQL into the current console (Ctrl+H).</summary>
    [RelayCommand]
    private async Task ShowHistoryAsync()
    {
        if (SelectedConsole is not { } document)
        {
            StatusText = "Open a console to insert a query from history.";
            return;
        }

        // Only SQL for the console's dialect: Azure SQL and SQL Server share one, the others do not.
        var sameDialect = Explorer.Connections.Where(profile => profile.Platform == document.Connection.Platform).Select(profile => profile.Id).ToArray();
        if (await dialogs.PickFromHistoryAsync(new HistorySearchViewModel(services.Store, sameDialect)) is { } sql)
        {
            document.InsertText(sql);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedConnection))]
    private async Task RefreshAsync()
    {
        if (Explorer.SelectedNode is { } node)
        {
            StatusText = $"Refreshing {node.Name}…";
            await node.RefreshAsync();
            node.IsExpanded = true;
            StatusText = $"Refreshed {node.Name}.";
        }
    }

    private void AddDocument(QueryDocumentViewModel document)
    {
        document.SchemaChanged += OnSchemaChanged;
        document.ExportRequested += OnExportRequested;
        Documents.Add(document);
    }

    private void OnSchemaChanged(object? sender, SchemaChangedEventArgs e) => _ = RefreshAfterSchemaChangeAsync(e);

    private void OnExportRequested(object? sender, string sql) => _ = ExportAsync((QueryDocumentViewModel)sender!, sql);

    /// <summary>Asks how and where to export (Ctrl+E), then runs the export in the console.</summary>
    internal async Task ExportAsync(QueryDocumentViewModel document, string sql)
    {
        var export = new ExportDialogViewModel(dialogs, document.SelectedDatabase ?? document.Connection.Name);
        if (await dialogs.ShowExportAsync(export))
        {
            await document.RunExportAsync(sql, export.FilePath, export.Options);
        }
    }

    /// <summary>
    /// Brings the cache and explorer up to date after a console's DDL. Databases never introspected
    /// have nothing stale, so they are left to load on first expand.
    /// </summary>
    internal async Task RefreshAfterSchemaChangeAsync(SchemaChangedEventArgs change)
    {
        var profile = change.Connection;
        var connectionNode = Explorer.Nodes.SelectMany(Flatten).OfType<ConnectionNodeViewModel>().FirstOrDefault(node => node.Profile.Id == profile.Id);
        StatusText = $"Refreshing {profile.Name} after a schema change…";
        try
        {
            foreach (var database in change.Databases)
            {
                var databaseNode = connectionNode?.Children.OfType<DatabaseNodeViewModel>()
                    .FirstOrDefault(node => string.Equals(node.Name, database, StringComparison.OrdinalIgnoreCase));
                if (databaseNode is { ChildrenLoaded: true })
                {
                    await databaseNode.RefreshAsync();
                }
                else if (await services.Store.GetSchemaAsync(profile.Id, database) is not null)
                {
                    await Task.Run(() => services.Schema.GetSchemaAsync(profile, database, refresh: true, CancellationToken.None));
                }
            }

            if (change.DatabaseListChanged)
            {
                if (connectionNode is { ChildrenLoaded: true })
                {
                    await connectionNode.RefreshAsync();
                }
                else
                {
                    await Task.Run(() => services.Schema.GetDatabasesAsync(profile, refresh: true, CancellationToken.None));
                }

                foreach (var document in Documents.OfType<QueryDocumentViewModel>().Where(document => document.Connection.Id == profile.Id))
                {
                    await document.ReloadDatabasesAsync();
                }
            }

            StatusText = $"Refreshed {profile.Name} after a schema change.";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            StatusText = $"Could not refresh {profile.Name} after a schema change: {services.Platforms.Get(profile.Platform).DescribeError(exception)}";
        }
    }

    private static IEnumerable<ExplorerNodeViewModel> Flatten(ExplorerNodeViewModel node) =>
        node is FolderNodeViewModel ? [node, .. node.Children.SelectMany(Flatten)] : [node];

    private bool HasSelectedConnection() => Explorer.SelectedNode?.Profile is not null;

    private void NotifyNodeCommands()
    {
        OpenConsoleCommand.NotifyCanExecuteChanged();
        EditConnectionCommand.NotifyCanExecuteChanged();
        DeleteConnectionCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        OpenRelationshipsCommand.NotifyCanExecuteChanged();
        GenerateDdlCommand.NotifyCanExecuteChanged();
        RestoreDatabaseCommand.NotifyCanExecuteChanged();
    }
}
