using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DataUi.Core.Connections;
using DataUi.Core.Schema;

namespace DataUi.App.ViewModels;

public enum ExplorerNodeKind
{
    Folder,
    Connection,
    Database,
    Schema,

    /// <summary>A folder of one kind of object (Tables, Views, Procedures…) under a schema or database.</summary>
    ObjectGroup,
    Table,
    View,
    Procedure,
    Function,
    TableFunction,
    Column,

    /// <summary>A folder of a table's indexes, keys or constraints.</summary>
    TableItemGroup,
    Index,
    Key,
    Constraint,
    Message,
}

/// <summary>
/// A node in the database explorer. Nodes whose children come from a server or the cache load
/// them on first expand, off the UI thread, showing a placeholder meanwhile.
/// </summary>
public abstract partial class ExplorerNodeViewModel : ObservableObject
{
    private bool childrenLoaded;
    private Task? loading;
    private ExplorerFilter? rootFilter;

    // Expanded descendants to re-open once this node's children load again after a refresh.
    private IReadOnlyDictionary<string, ExpandedNodes>? pendingExpansion;

    protected ExplorerNodeViewModel(ExplorerNodeKind kind, string name, ExplorerNodeViewModel? parent, bool hasLazyChildren = false)
    {
        Kind = kind;
        Name = name;
        Parent = parent;
        HasLazyChildren = hasLazyChildren;
        if (hasLazyChildren)
        {
            Children.Add(new MessageNodeViewModel("Loading…", this));
        }
    }

    public ExplorerNodeKind Kind { get; }

    public string Name { get; }

    public ExplorerNodeViewModel? Parent { get; }

    public ObservableCollection<ExplorerNodeViewModel> Children { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayBadge))]
    public partial string? Badge { get; protected set; }

    /// <summary>"N of M" matches while the explorer is filtered.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayBadge))]
    public partial string? FilterBadge { get; private set; }

    public string? DisplayBadge => FilterBadge ?? Badge;

    /// <summary>False when the explorer filter hides this node.</summary>
    [ObservableProperty]
    public partial bool IsVisible { get; protected set; } = true;

    [ObservableProperty]
    public partial string? ToolTip { get; protected set; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    public virtual string IconKey => Kind switch
    {
        ExplorerNodeKind.Folder => "IconFolder",
        ExplorerNodeKind.Connection => "IconServer",
        ExplorerNodeKind.Database => "IconDatabase",
        ExplorerNodeKind.Schema => "IconSchema",
        ExplorerNodeKind.Table => "IconTable",
        ExplorerNodeKind.View => "IconView",
        ExplorerNodeKind.ObjectGroup => "IconFolder",
        ExplorerNodeKind.Procedure => "IconProcedure",
        ExplorerNodeKind.Function => "IconFunction",
        ExplorerNodeKind.TableFunction => "IconTableFunction",
        ExplorerNodeKind.Column => "IconColumn",
        ExplorerNodeKind.TableItemGroup => "IconFolder",
        ExplorerNodeKind.Index => "IconIndex",
        ExplorerNodeKind.Key => "IconKey",
        ExplorerNodeKind.Constraint => "IconConstraint",
        _ => "IconInfo",
    };

    /// <summary>Colour for <see cref="IconKey"/>; null to use the text colour.</summary>
    public virtual IBrush? IconBrush => null;

    /// <summary>The connection this node belongs to, if any.</summary>
    public virtual ConnectionProfile? Profile => Parent?.Profile;

    /// <summary>The database this node belongs to, if any.</summary>
    public virtual string? Database => Parent?.Database;

    /// <summary>The loaded schema of <see cref="Database"/>, for nodes below a database.</summary>
    protected virtual DatabaseSchema? LoadedSchema => Parent?.LoadedSchema;

    protected bool HasLazyChildren { get; }

    /// <summary>True once this node's children have loaded (from the server or the cache).</summary>
    public bool ChildrenLoaded => childrenLoaded;

    /// <summary>Reloads this node's children, bypassing the local cache.</summary>
    public virtual Task RefreshAsync() => HasLazyChildren ? LoadChildrenAsync(refresh: true) : Task.CompletedTask;

    protected virtual Task<IReadOnlyList<ExplorerNodeViewModel>> CreateChildrenAsync(bool refresh, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ExplorerNodeViewModel>>([]);

    protected static string LoadedAtText(DateTimeOffset loadedAt) =>
        "Loaded " + loadedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);

    partial void OnIsExpandedChanged(bool value)
    {
        if (value && HasLazyChildren && !childrenLoaded && !IsLoading)
        {
            loading = LoadChildrenAsync(refresh: false);
        }
    }

    /// <summary>The filter in force, set on the root nodes and inherited by everything below them.</summary>
    internal ExplorerFilter? Filter
    {
        get => rootFilter ?? Parent?.Filter;
        set => rootFilter = value;
    }

    /// <summary>Loads the children (from the cache, or the server when nothing is cached) unless already loaded.</summary>
    protected Task EnsureChildrenLoadedAsync()
    {
        if (!HasLazyChildren || childrenLoaded)
        {
            return Task.CompletedTask;
        }

        if (!IsLoading)
        {
            loading = LoadChildrenAsync(refresh: false, applyFilter: false);
        }

        return loading ?? Task.CompletedTask;
    }

    /// <summary>
    /// Shows this node only if it, or something below it, matches; returns the number of matching
    /// objects. Containers with matches open so the matches can be seen.
    /// </summary>
    internal virtual Task<int> ApplyFilterAsync(ExplorerFilter filter)
    {
        // Everything inside an object belongs to one that matched; messages are noise.
        IsVisible = Kind != ExplorerNodeKind.Message;
        return Task.FromResult(0);
    }

    /// <summary>Applies the filter to the loaded children; returns the matches among them.</summary>
    private protected async Task<int> ApplyFilterToChildrenAsync(ExplorerFilter filter)
    {
        var matches = 0;
        foreach (var child in Children.ToList())
        {
            matches += await child.ApplyFilterAsync(filter);
            if (filter.IsStale)
            {
                break;
            }
        }

        return matches;
    }

    /// <summary>Shows or hides a container by its match count and opens it if it has any.</summary>
    protected void ShowMatches(int matches, int total, bool expand = true)
    {
        IsVisible = matches > 0;
        FilterBadge = total > 0 ? $"{matches.ToString(CultureInfo.CurrentCulture)} of {total.ToString(CultureInfo.CurrentCulture)}" : null;
        IsExpanded = matches > 0 && expand;
    }

    /// <summary>Undoes the filter on this node and its loaded descendants, restoring which were open.</summary>
    internal virtual void ClearFilter(IReadOnlySet<ExplorerNodeViewModel> expandedBefore)
    {
        IsVisible = true;
        FilterBadge = null;
        IsExpanded = expandedBefore.Contains(this);
        foreach (var child in Children)
        {
            child.ClearFilter(expandedBefore);
        }
    }

    public IEnumerable<ExplorerNodeViewModel> SelfAndLoadedDescendants() =>
        Children.SelectMany(child => child.SelfAndLoadedDescendants()).Prepend(this);

    private async Task LoadChildrenAsync(bool refresh, bool applyFilter = true)
    {
        IsLoading = true;
        var expanded = refresh && childrenLoaded ? CaptureExpanded(Children) : pendingExpansion;
        pendingExpansion = null;
        try
        {
            var children = await CreateChildrenAsync(refresh, CancellationToken.None);
            Children.Clear();
            foreach (var child in children)
            {
                Children.Add(child);
            }

            childrenLoaded = true;
            RestoreExpanded(expanded);

            // Children loaded by a refresh or by hand while filtered show only the matches too.
            if (applyFilter && Filter is { IsStale: false } filter)
            {
                await ApplyFilterToChildrenAsync(filter);
            }
        }
        catch (OperationCanceledException)
        {
            ReplaceChildrenWithMessage("Cancelled. Collapse and expand to retry.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Connection and sign-in failures are shown in the tree; expanding again retries.
            ReplaceChildrenWithMessage(exception.Message);
            IsExpanded = false;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private sealed record ExpandedNodes(IReadOnlyDictionary<string, ExpandedNodes> Children);

    private static string ExpansionKey(ExplorerNodeViewModel node) => $"{node.Kind}:{node.Name}";

    private static Dictionary<string, ExpandedNodes> CaptureExpanded(IEnumerable<ExplorerNodeViewModel> nodes)
    {
        var expanded = new Dictionary<string, ExpandedNodes>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes.Where(node => node.IsExpanded && node.Kind != ExplorerNodeKind.Message))
        {
            expanded.TryAdd(ExpansionKey(node), new ExpandedNodes(CaptureExpanded(node.Children)));
        }

        return expanded;
    }

    // Children of a re-expanded node may load later (from the cache), so each carries its own
    // pending set and restores it when its load completes.
    private void RestoreExpanded(IReadOnlyDictionary<string, ExpandedNodes>? expanded)
    {
        if (expanded is null or { Count: 0 })
        {
            return;
        }

        foreach (var child in Children)
        {
            if (expanded.TryGetValue(ExpansionKey(child), out var state))
            {
                child.pendingExpansion = state.Children;
                child.IsExpanded = true;
            }
        }
    }

    /// <summary>Replaces the children with ones already built, as if they had loaded.</summary>
    protected void SetChildren(IEnumerable<ExplorerNodeViewModel> children)
    {
        Children.Clear();
        foreach (var child in children)
        {
            Children.Add(child);
        }

        childrenLoaded = true;
    }

    /// <summary>Drops the children, shut, so they load again on the next expand.</summary>
    protected void UnloadChildren()
    {
        IsExpanded = false;
        Children.Clear();
        Children.Add(new MessageNodeViewModel("Loading…", this));
        childrenLoaded = false;
    }

    private void ReplaceChildrenWithMessage(string message)
    {
        Children.Clear();
        Children.Add(new MessageNodeViewModel(message, this));
        childrenLoaded = false;
    }
}

public sealed class MessageNodeViewModel(string message, ExplorerNodeViewModel? parent)
    : ExplorerNodeViewModel(ExplorerNodeKind.Message, message, parent);

public sealed class FolderNodeViewModel(string name, string path, ExplorerNodeViewModel? parent)
    : ExplorerNodeViewModel(ExplorerNodeKind.Folder, name, parent)
{
    public string Path { get; } = path;

    internal override async Task<int> ApplyFilterAsync(ExplorerFilter filter)
    {
        var matches = await ApplyFilterToChildrenAsync(filter);
        IsVisible = matches > 0;
        IsExpanded = matches > 0;
        return matches;
    }
}

public sealed class ConnectionNodeViewModel : ExplorerNodeViewModel
{
    private readonly ConnectionProfile profile;
    private readonly AppServices services;

    public ConnectionNodeViewModel(ConnectionProfile profile, AppServices services, ExplorerNodeViewModel? parent)
        : base(ExplorerNodeKind.Connection, profile.Name, parent, hasLazyChildren: true)
    {
        this.profile = profile;
        this.services = services;
        icon = PlatformIcon.For(profile);
        ToolTip = services.Platforms.Get(profile.Platform).DisplayName;
    }

    private readonly PlatformIcon icon;

    public override ConnectionProfile Profile => profile;

    public override string IconKey => icon.IconKey;

    public override IBrush? IconBrush => icon.Brush;

    protected override async Task<IReadOnlyList<ExplorerNodeViewModel>> CreateChildrenAsync(bool refresh, CancellationToken cancellationToken)
    {
        var databases = await Task.Run(() => services.Schema.GetDatabasesAsync(profile, refresh, cancellationToken), cancellationToken);
        Badge = databases.Databases.Count.ToString(CultureInfo.CurrentCulture);
        ToolTip = $"{services.Platforms.Get(profile.Platform).DisplayName}. {LoadedAtText(databases.LoadedAt)}";
        IEnumerable<ExplorerNodeViewModel> nodes = databases.Databases.Select(database => new DatabaseNodeViewModel(database, services, this));
        return databases.Warning is { } warning ? [new MessageNodeViewModel(warning, this), .. nodes] : [.. nodes];
    }

    internal override async Task<int> ApplyFilterAsync(ExplorerFilter filter)
    {
        var matches = 0;
        if (filter.HasMatchesIn(profile.Id))
        {
            await EnsureChildrenLoadedAsync();
            matches = await ApplyFilterToChildrenAsync(filter);
        }

        IsVisible = matches > 0;
        IsExpanded = matches > 0;
        return matches;
    }
}

public sealed class DatabaseNodeViewModel(string name, AppServices services, ExplorerNodeViewModel parent)
    : ExplorerNodeViewModel(ExplorerNodeKind.Database, name, parent, hasLazyChildren: true)
{
    private DatabaseSchema? loadedSchema;

    public override string Database => Name;

    protected override DatabaseSchema? LoadedSchema => loadedSchema;

    protected override async Task<IReadOnlyList<ExplorerNodeViewModel>> CreateChildrenAsync(bool refresh, CancellationToken cancellationToken)
    {
        var profile = Profile!;
        var schema = await Task.Run(() => services.Schema.GetSchemaAsync(profile, Name, refresh, cancellationToken), cancellationToken);
        loadedSchema = schema;
        Badge = schema.Objects.Count.ToString(CultureInfo.CurrentCulture);
        ToolTip = LoadedAtText(schema.LoadedAt);

        if (!services.Platforms.Get(profile.Platform).HasSchemas)
        {
            return ObjectGroupNodeViewModel.For(schema.Objects, this);
        }

        return [.. schema.Objects
            .GroupBy(item => item.Schema ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new SchemaNodeViewModel(group.Key, [.. group], this))];
    }

    internal override async Task<int> ApplyFilterAsync(ExplorerFilter filter)
    {
        var schema = filter.CachedSchema(Profile!.Id, Name);
        var matches = schema is null ? 0 : filter.CountMatches(schema.Objects);
        if (matches > 0)
        {
            await EnsureChildrenLoadedAsync();
            await ApplyFilterToChildrenAsync(filter);
        }

        ShowMatches(matches, schema?.Objects.Count ?? 0);
        return matches;
    }
}

/// <summary>Database refresh covers its schemas and objects, so those nodes delegate upwards.</summary>
public sealed class SchemaNodeViewModel : ExplorerNodeViewModel
{
    private readonly IReadOnlyList<SchemaObject> objects;

    public SchemaNodeViewModel(string name, IReadOnlyList<SchemaObject> objects, ExplorerNodeViewModel parent)
        : base(ExplorerNodeKind.Schema, name, parent, hasLazyChildren: true)
    {
        this.objects = objects;
        Badge = objects.Count.ToString(CultureInfo.CurrentCulture);
    }

    public override Task RefreshAsync() => Parent!.RefreshAsync();

    protected override Task<IReadOnlyList<ExplorerNodeViewModel>> CreateChildrenAsync(bool refresh, CancellationToken cancellationToken) =>
        Task.FromResult(ObjectGroupNodeViewModel.For(objects, this));

    internal override async Task<int> ApplyFilterAsync(ExplorerFilter filter)
    {
        var matches = filter.CountMatches(objects);
        if (matches > 0)
        {
            await EnsureChildrenLoadedAsync();
            await ApplyFilterToChildrenAsync(filter);
        }

        ShowMatches(matches, objects.Count);
        return matches;
    }
}

/// <summary>
/// The objects of one kind under a schema (or a database without schemas), so procedures and
/// functions can be browsed apart from tables. Empty kinds get no folder.
/// </summary>
public sealed class ObjectGroupNodeViewModel : ExplorerNodeViewModel
{
    private readonly IReadOnlyList<SchemaObject> objects;

    // Built on demand and reused, so filtering keeps each object's expanded state and a large
    // folder builds rows only for what is shown.
    private readonly Dictionary<SchemaObject, ObjectNodeViewModel> nodes = new(ReferenceEqualityComparer.Instance);

    private ObjectGroupNodeViewModel(SchemaObjectKind objectKind, IReadOnlyList<SchemaObject> objects, ExplorerNodeViewModel parent)
        : base(ExplorerNodeKind.ObjectGroup, TitleOf(objectKind), parent, hasLazyChildren: true)
    {
        ObjectKind = objectKind;
        this.objects = objects;
        Badge = objects.Count.ToString(CultureInfo.CurrentCulture);
    }

    public SchemaObjectKind ObjectKind { get; }

    public static IReadOnlyList<ExplorerNodeViewModel> For(IEnumerable<SchemaObject> objects, ExplorerNodeViewModel parent)
    {
        IReadOnlyList<ExplorerNodeViewModel> groups = [.. objects
            .GroupBy(item => item.Kind)
            .OrderBy(group => group.Key)
            .Select(group => new ObjectGroupNodeViewModel(group.Key, [.. group.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)], parent))];

        // A lone folder would only cost a click.
        if (groups is [var only])
        {
            only.IsExpanded = true;
        }

        return groups;
    }

    public override Task RefreshAsync() => Parent!.RefreshAsync();

    protected override Task<IReadOnlyList<ExplorerNodeViewModel>> CreateChildrenAsync(bool refresh, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ExplorerNodeViewModel>>(NodesFor(Filter is { IsStale: false } filter ? objects.Where(filter.Matches) : objects));

    // While filtered a folder holds only its matches; hiding non-matching rows instead would still
    // build a tree row for every object. Folders with too many matches stay shut for the same
    // reason, and the badge says how many matched.
    internal override Task<int> ApplyFilterAsync(ExplorerFilter filter)
    {
        var matching = objects.Where(filter.Matches).ToList();
        if (matching.Count > 0 && filter.OpensObjectFolders)
        {
            SetChildren(NodesFor(matching));
        }
        else
        {
            UnloadChildren();
        }

        ShowMatches(matching.Count, objects.Count, expand: filter.OpensObjectFolders);
        return Task.FromResult(matching.Count);
    }

    internal override void ClearFilter(IReadOnlySet<ExplorerNodeViewModel> expandedBefore)
    {
        if (expandedBefore.Contains(this))
        {
            SetChildren(NodesFor(objects));
        }
        else
        {
            UnloadChildren();
        }

        base.ClearFilter(expandedBefore);
    }

    private List<ExplorerNodeViewModel> NodesFor(IEnumerable<SchemaObject> items) =>
        [.. items.Select(item => nodes.TryGetValue(item, out var node) ? node : nodes[item] = new ObjectNodeViewModel(item, this))];

    private static string TitleOf(SchemaObjectKind kind) => kind switch
    {
        SchemaObjectKind.Table => "Tables",
        SchemaObjectKind.View => "Views",
        SchemaObjectKind.Procedure => "Procedures",
        SchemaObjectKind.Function => "Functions",
        SchemaObjectKind.TableFunction => "Table functions",
        _ => kind.ToString(),
    };
}

public sealed class ObjectNodeViewModel : ExplorerNodeViewModel
{
    private readonly SchemaObject schemaObject;

    public ObjectNodeViewModel(SchemaObject schemaObject, ExplorerNodeViewModel parent)
        : base(KindOf(schemaObject), schemaObject.Name, parent, hasLazyChildren: schemaObject.Columns.Count > 0)
    {
        this.schemaObject = schemaObject;
        ToolTip = schemaObject.Kind switch
        {
            SchemaObjectKind.Function => "Scalar function",
            SchemaObjectKind.TableFunction => "Table-valued function",
            var kind => kind.ToString(),
        };
    }

    public SchemaObject SchemaObject => schemaObject;

    /// <summary>Views and routines have source that can be opened in a console.</summary>
    public bool HasDefinition => schemaObject.Kind != SchemaObjectKind.Table;

    public override Task RefreshAsync() => Parent!.RefreshAsync();

    internal override Task<int> ApplyFilterAsync(ExplorerFilter filter)
    {
        var matches = filter.Matches(schemaObject) ? 1 : 0;
        IsVisible = matches > 0;
        return Task.FromResult(matches);
    }

    protected override Task<IReadOnlyList<ExplorerNodeViewModel>> CreateChildrenAsync(bool refresh, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ExplorerNodeViewModel>>(
            [
                .. TableItemGroupNodeViewModel.For(LoadedSchema?.ItemsOf(schemaObject) ?? [], schemaObject.Kind, this),
                .. schemaObject.Columns.Select(column => new ColumnNodeViewModel(column, this)),
            ]);

    private static ExplorerNodeKind KindOf(SchemaObject item) => item.Kind switch
    {
        SchemaObjectKind.Table => ExplorerNodeKind.Table,
        SchemaObjectKind.View => ExplorerNodeKind.View,
        SchemaObjectKind.Procedure => ExplorerNodeKind.Procedure,
        SchemaObjectKind.TableFunction => ExplorerNodeKind.TableFunction,
        _ => ExplorerNodeKind.Function,
    };
}

public sealed class ColumnNodeViewModel : ExplorerNodeViewModel
{
    public ColumnNodeViewModel(SchemaColumn column, ExplorerNodeViewModel parent)
        : base(ExplorerNodeKind.Column, column.Name, parent)
    {
        Badge = column.IsNullable ? column.DataType : $"{column.DataType} not null";
    }
}

/// <summary>
/// The indexes, keys or constraints of one table. These folders come before the columns, so a wide
/// table does not push them out of sight. A table shows empty ones too, so having no keys can be told
/// apart from keys not being shown.
/// </summary>
public sealed class TableItemGroupNodeViewModel : ExplorerNodeViewModel
{
    private readonly IReadOnlyList<TableItem> items;

    private TableItemGroupNodeViewModel(ExplorerNodeKind itemKind, IReadOnlyList<TableItem> items, ExplorerNodeViewModel parent)
        : base(ExplorerNodeKind.TableItemGroup, TitleOf(itemKind), parent, hasLazyChildren: items.Count > 0)
    {
        this.items = items;
        Badge = items.Count.ToString(CultureInfo.CurrentCulture);
    }

    public static IEnumerable<ExplorerNodeViewModel> For(IEnumerable<TableItem> items, SchemaObjectKind objectKind, ExplorerNodeViewModel parent) =>
        Group(items, objectKind, parent.Profile?.Platform).Select(group => new TableItemGroupNodeViewModel(group.Kind, group.Items, parent));

    /// <summary>
    /// Items by the folder they belong in: every folder for a table, otherwise only those with items.
    /// SQLite does not report constraints, so an empty folder there would claim more than is known.
    /// </summary>
    public static IEnumerable<(ExplorerNodeKind Kind, IReadOnlyList<TableItem> Items)> Group(
        IEnumerable<TableItem> items, SchemaObjectKind objectKind, DatabasePlatformKind? platform)
    {
        var byKind = items.ToLookup(item => KindOf(item.Kind));
        return new[] { ExplorerNodeKind.Index, ExplorerNodeKind.Key, ExplorerNodeKind.Constraint }
            .Where(kind => byKind.Contains(kind)
                || (objectKind == SchemaObjectKind.Table && !(kind == ExplorerNodeKind.Constraint && platform == DatabasePlatformKind.Sqlite)))
            .Select(kind => (kind, (IReadOnlyList<TableItem>)[.. byKind[kind]]));
    }

    /// <summary>The folder an item belongs in, as the kind of its node.</summary>
    public static ExplorerNodeKind KindOf(TableItemKind kind) => kind switch
    {
        TableItemKind.Index => ExplorerNodeKind.Index,
        TableItemKind.PrimaryKey or TableItemKind.UniqueKey or TableItemKind.ForeignKey => ExplorerNodeKind.Key,
        _ => ExplorerNodeKind.Constraint,
    };

    public static string TitleOf(ExplorerNodeKind kind) => kind switch
    {
        ExplorerNodeKind.Index => "Indexes",
        ExplorerNodeKind.Key => "Keys",
        _ => "Constraints",
    };

    public override Task RefreshAsync() => Parent!.RefreshAsync();

    protected override Task<IReadOnlyList<ExplorerNodeViewModel>> CreateChildrenAsync(bool refresh, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ExplorerNodeViewModel>>([.. items.Select(item => new TableItemNodeViewModel(item, this))]);
}

public sealed class TableItemNodeViewModel : ExplorerNodeViewModel
{
    public TableItemNodeViewModel(TableItem item, ExplorerNodeViewModel parent)
        : base(TableItemGroupNodeViewModel.KindOf(item.Kind), item.Name, parent)
    {
        Badge = item.Columns.Length == 0 ? item.Type : $"{item.Type} ({item.Columns})";
        ToolTip = item.Detail is null ? Badge : $"{Badge} {item.Detail}";
    }
}
