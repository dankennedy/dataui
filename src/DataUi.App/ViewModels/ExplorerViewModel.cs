using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DataUi.Core.Connections;

namespace DataUi.App.ViewModels;

public sealed partial class ExplorerViewModel(AppServices services) : ObservableObject
{
    public ObservableCollection<ExplorerNodeViewModel> Nodes { get; } = [];

    /// <summary>Saved connections, ordered by folder then name; shared with the console pickers.</summary>
    public ObservableCollection<ConnectionProfile> Connections { get; } = [];

    [ObservableProperty]
    public partial ExplorerNodeViewModel? SelectedNode { get; set; }

    public IEnumerable<string> Folders => Connections
        .Select(profile => profile.Folder)
        .OfType<string>()
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.OrdinalIgnoreCase);

    /// <summary>Rebuilds the tree from the store: folders (nested by path) first, then connections.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var profiles = await services.Store.GetConnectionsAsync(cancellationToken);
        Connections.Clear();
        foreach (var profile in profiles.OrderBy(p => p.Folder ?? string.Empty, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            Connections.Add(profile);
        }

        var expandedFolders = Nodes.SelectMany(FlattenFolders).Where(folder => folder.IsExpanded).Select(folder => folder.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var firstLoad = Nodes.Count == 0;
        Nodes.Clear();

        var folders = new Dictionary<string, FolderNodeViewModel>(StringComparer.OrdinalIgnoreCase);
        var rootConnections = new List<ConnectionNodeViewModel>();
        foreach (var profile in Connections)
        {
            FolderNodeViewModel? folder = null;
            var path = string.Empty;
            foreach (var segment in profile.FolderSegments)
            {
                path = path.Length == 0 ? segment : $"{path}/{segment}";
                if (!folders.TryGetValue(path, out var node))
                {
                    node = new FolderNodeViewModel(segment, path, folder)
                    {
                        IsExpanded = firstLoad || expandedFolders.Contains(path),
                    };
                    folders.Add(path, node);
                    InsertSorted(folder?.Children ?? Nodes, node);
                }

                folder = node;
            }

            var connection = new ConnectionNodeViewModel(profile, services, folder);
            if (folder is null)
            {
                rootConnections.Add(connection);
            }
            else
            {
                folder.Children.Add(connection);
            }
        }

        foreach (var connection in rootConnections)
        {
            Nodes.Add(connection);
        }
    }

    // Folders sort before connections at each level, alphabetically among themselves.
    private static void InsertSorted(ObservableCollection<ExplorerNodeViewModel> siblings, FolderNodeViewModel folder)
    {
        var index = 0;
        while (index < siblings.Count
            && siblings[index] is FolderNodeViewModel existing
            && string.Compare(existing.Name, folder.Name, StringComparison.OrdinalIgnoreCase) < 0)
        {
            index++;
        }

        siblings.Insert(index, folder);
    }

    private static IEnumerable<FolderNodeViewModel> FlattenFolders(ExplorerNodeViewModel node) =>
        node is FolderNodeViewModel folder
            ? folder.Children.SelectMany(FlattenFolders).Prepend(folder)
            : [];
}
