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

    public ObservableCollection<QueryDocumentViewModel> Documents { get; } = [];

    [ObservableProperty]
    public partial QueryDocumentViewModel? SelectedDocument { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = "Ready";

    public string DataLocation => services.Store.DatabasePath;

    /// <summary>Loads the explorer and opens the first console; runs once however often it is called.</summary>
    public Task InitialiseAsync() => initialisation ??= InitialiseCoreAsync();

    private async Task InitialiseCoreAsync()
    {
        await Explorer.LoadAsync();
        StatusText = Explorer.Connections.Count == 0
            ? "No connections yet. Use + in the explorer to add one."
            : Explorer.Connections.Count == 1 ? "1 connection" : $"{Explorer.Connections.Count} connections";
        if (Documents.Count == 0)
        {
            OpenConsole();
        }
    }

    /// <summary>Opens a console on the selected node's connection and database (or none).</summary>
    [RelayCommand]
    private void OpenConsole()
    {
        var node = Explorer.SelectedNode;
        var profile = node?.Profile is { } selected ? Explorer.Connections.FirstOrDefault(p => p.Id == selected.Id) : null;
        var document = new QueryDocumentViewModel($"console_{++consoleCounter}", services, Explorer.Connections, profile, node?.Database);
        Documents.Add(document);
        SelectedDocument = document;
    }

    [RelayCommand]
    private async Task CloseConsoleAsync(QueryDocumentViewModel? document)
    {
        if (document is null)
        {
            return;
        }

        var index = Documents.IndexOf(document);
        Documents.Remove(document);
        await document.DisposeAsync();
        if (Documents.Count == 0)
        {
            OpenConsole();
        }
        else if (SelectedDocument is null || SelectedDocument == document)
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

    private bool HasSelectedConnection() => Explorer.SelectedNode?.Profile is not null;

    private void NotifyNodeCommands()
    {
        EditConnectionCommand.NotifyCanExecuteChanged();
        DeleteConnectionCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
    }
}
