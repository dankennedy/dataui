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
    Message,
}

/// <summary>
/// A node in the database explorer. Nodes whose children come from a server or the cache load
/// them on first expand, off the UI thread, showing a placeholder meanwhile.
/// </summary>
public abstract partial class ExplorerNodeViewModel : ObservableObject
{
    private bool childrenLoaded;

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
    public partial string? Badge { get; protected set; }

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
        _ => "IconInfo",
    };

    /// <summary>Colour for <see cref="IconKey"/>; null to use the text colour.</summary>
    public virtual IBrush? IconBrush => null;

    /// <summary>The connection this node belongs to, if any.</summary>
    public virtual ConnectionProfile? Profile => Parent?.Profile;

    /// <summary>The database this node belongs to, if any.</summary>
    public virtual string? Database => Parent?.Database;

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
            _ = LoadChildrenAsync(refresh: false);
        }
    }

    private async Task LoadChildrenAsync(bool refresh)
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
}

public sealed class DatabaseNodeViewModel(string name, AppServices services, ExplorerNodeViewModel parent)
    : ExplorerNodeViewModel(ExplorerNodeKind.Database, name, parent, hasLazyChildren: true)
{
    public override string Database => Name;

    protected override async Task<IReadOnlyList<ExplorerNodeViewModel>> CreateChildrenAsync(bool refresh, CancellationToken cancellationToken)
    {
        var profile = Profile!;
        var schema = await Task.Run(() => services.Schema.GetSchemaAsync(profile, Name, refresh, cancellationToken), cancellationToken);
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
}

/// <summary>
/// The objects of one kind under a schema (or a database without schemas), so procedures and
/// functions can be browsed apart from tables. Empty kinds get no folder.
/// </summary>
public sealed class ObjectGroupNodeViewModel : ExplorerNodeViewModel
{
    private readonly IReadOnlyList<SchemaObject> objects;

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
        Task.FromResult<IReadOnlyList<ExplorerNodeViewModel>>([.. objects.Select(item => new ObjectNodeViewModel(item, this))]);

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

    protected override Task<IReadOnlyList<ExplorerNodeViewModel>> CreateChildrenAsync(bool refresh, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ExplorerNodeViewModel>>(
            [.. schemaObject.Columns.Select(column => new ColumnNodeViewModel(column, this))]);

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
