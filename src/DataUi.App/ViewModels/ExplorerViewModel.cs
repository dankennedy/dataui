using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataUi.Core.Connections;

namespace DataUi.App.ViewModels;

public sealed partial class ExplorerViewModel(AppServices services) : ObservableObject
{
    public ObservableCollection<ExplorerNodeViewModel> Nodes { get; } = [];

    /// <summary>Saved connections, ordered by folder then name; shared with the console pickers.</summary>
    public ObservableCollection<ConnectionProfile> Connections { get; } = [];

    // Typing pauses this long before the tree is filtered, so each keystroke does not rebuild it.
    private static readonly TimeSpan FilterDelay = TimeSpan.FromMilliseconds(150);

    private ExplorerFilter? filter;
    private HashSet<ExplorerNodeViewModel>? expandedBeforeFilter;
    private CancellationTokenSource? pendingFilter;

    [ObservableProperty]
    public partial ExplorerNodeViewModel? SelectedNode { get; set; }

    /// <summary>Shows only objects whose name contains this text, searched in the cached schemas.</summary>
    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    /// <summary>What the filter found, or why it found nothing; null when not filtering.</summary>
    [ObservableProperty]
    public partial string? FilterStatus { get; private set; }

    /// <summary>Completes when the latest filter text has been applied; for tests.</summary>
    public Task FilterApplied { get; private set; } = Task.CompletedTask;

    partial void OnFilterTextChanged(string value)
    {
        pendingFilter?.Cancel();
        pendingFilter = new CancellationTokenSource();
        FilterApplied = DelayThenFilterAsync(value.Trim(), pendingFilter.Token);
    }

    [RelayCommand]
    private void ClearFilter() => FilterText = string.Empty;

    private async Task DelayThenFilterAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            if (text.Length > 0)
            {
                await Task.Delay(FilterDelay, cancellationToken);
            }

            await ApplyFilterAsync(text, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer text.
        }
    }

    private async Task ApplyFilterAsync(string text, CancellationToken cancellationToken)
    {
        filter?.MarkStale();
        if (text.Length == 0)
        {
            filter = null;
            SetRootFilter(null);
            if (expandedBeforeFilter is { } expanded)
            {
                foreach (var node in Nodes)
                {
                    node.ClearFilter(expanded);
                }
            }

            expandedBeforeFilter = null;
            FilterStatus = null;
            return;
        }

        expandedBeforeFilter ??= [.. Nodes.SelectMany(node => node.SelfAndLoadedDescendants()).Where(node => node.IsExpanded)];
        var profiles = Connections.ToList();
        var next = await Task.Run(() => ExplorerFilter.CreateAsync(text, profiles, services.Schema, cancellationToken), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        filter = next;
        SetRootFilter(next);
        foreach (var node in Nodes.ToList())
        {
            await node.ApplyFilterAsync(next);
            if (next.IsStale)
            {
                return;
            }
        }

        FilterStatus = next.TotalMatches switch
        {
            0 => "No matches in the cached schemas. Expand a database to cache it.",
            > ExplorerFilter.MaxMatchesToOpen => $"{next.TotalMatches:N0} matches; folders stay shut until the filter narrows.",
            _ => null,
        };
    }

    private void SetRootFilter(ExplorerFilter? value)
    {
        foreach (var node in Nodes)
        {
            node.Filter = value;
        }
    }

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

        if (FilterText.Trim().Length > 0)
        {
            expandedBeforeFilter = null;
            OnFilterTextChanged(FilterText);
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
