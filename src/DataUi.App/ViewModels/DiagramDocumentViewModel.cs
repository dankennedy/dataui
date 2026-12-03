using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataUi.App.Services;
using DataUi.Core.Connections;
using DataUi.Core.Diagram;
using DataUi.Core.Schema;

namespace DataUi.App.ViewModels;

public enum DiagramDisplayMode
{
    TableNames,
    ColumnNames,
    ColumnNamesAndTypes,
}

public sealed record DiagramDisplayOption(string Label, DiagramDisplayMode Mode)
{
    public static IReadOnlyList<DiagramDisplayOption> All { get; } =
    [
        new("Table names", DiagramDisplayMode.TableNames),
        new("Column names", DiagramDisplayMode.ColumnNames),
        new("Columns and types", DiagramDisplayMode.ColumnNamesAndTypes),
    ];
}

/// <summary>One line inside a table box.</summary>
/// <param name="Toggle">The expand toggle drawn at the end of the row, if it has one.</param>
public sealed record DiagramRow(string Text, string? Detail, string? Column, bool IsPrimaryKey, bool IsForeignKey, RelationshipToggle? Toggle, double Top);

/// <summary>A table as drawn: its rows and size. In table-names mode one header toggle expands or collapses all its relationships.</summary>
public sealed record DiagramNode(SchemaObject Table, string Title, IReadOnlyList<DiagramRow> Rows, bool HasHeaderToggle, bool HeaderExpanded, Size Size);

/// <summary>
/// A relationship diagram tab for one database: tables found by name, expanded through their
/// foreign keys in either direction, laid out, and exported as an image.
/// </summary>
public sealed partial class DiagramDocumentViewModel : DocumentViewModel
{
    public const double HeaderHeight = 26;
    public const double RowHeight = 20;
    public const double Padding = 8;
    public const double ToggleSize = 13;
    public const double FontSize = 12;
    private const double PlacementGap = 40;

    private readonly AppServices services;
    private readonly IDialogService dialogs;
    /// <summary>The first entry in the table search: shows every table and every relationship between them.</summary>
    public const string AllTables = "(All tables)";

    private readonly Dictionary<SchemaObject, Point> positions = [];
    private RelationshipGraph? graph;

    // Built boxes, kept until what they show changes; moving a table does not change them.
    private IReadOnlyList<DiagramNode>? nodes;

    public DiagramDocumentViewModel(AppServices services, IDialogService dialogs, ConnectionProfile connection, string database, string? startTable = null)
    {
        this.services = services;
        this.dialogs = dialogs;
        Connection = connection;
        Database = database;
        SelectedDisplay = DiagramDisplayOption.All[1];
        Loaded = LoadAsync(startTable);
    }

    public ConnectionProfile Connection { get; }

    public string Database { get; }

    public override string Header => $"{Database} relationships [{Connection.Name}]";

    /// <summary>Completes when the schema is loaded and any starting table shown.</summary>
    public Task Loaded { get; }

    /// <summary>Names for the table search: schema.name, or name on platforms without schemas.</summary>
    public ObservableCollection<string> TableNames { get; } = [];

    [ObservableProperty]
    public partial DiagramDisplayOption SelectedDisplay { get; set; }

    [ObservableProperty]
    public partial bool ShowInferred { get; set; } = true;

    [ObservableProperty]
    public partial string StatusText { get; private set; } = "Loading the schema…";

    /// <summary>Set by the view: draws the whole diagram into a bitmap for export.</summary>
    public Func<Bitmap?>? RenderImage { get; set; }

    /// <summary>Raised when what is drawn changes.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised after auto arrange, so the view can fit the diagram to the window.</summary>
    public event EventHandler? FitRequested;

    public RelationshipGraph? Graph => graph;

    public DiagramDisplayMode Mode => SelectedDisplay.Mode;

    public Point PositionOf(SchemaObject table) => positions.GetValueOrDefault(table);

    public IReadOnlyList<DiagramNode> Nodes => graph is null ? [] : nodes ??= [.. graph.Tables.Select(Build)];

    public IReadOnlyList<SchemaRelationship> Edges => graph?.Edges ?? [];

    /// <summary>Adds a table by its search name ("schema.name"); false if no table has that name.</summary>
    public bool AddTable(string? name)
    {
        if (graph is not null && string.Equals(name?.Trim(), AllTables, StringComparison.Ordinal))
        {
            graph.AddAllTables();
            nodes = null;
            AutoArrange();
            StatusText = $"Showing {graph.Tables.Count} tables and {graph.Edges.Count} relationships.";
            return true;
        }

        if (graph is null || string.IsNullOrWhiteSpace(name) || Resolve(name.Trim()) is not { } table)
        {
            return false;
        }

        var before = graph.Tables.ToHashSet();
        graph.Add(table);
        nodes = null;
        if (!before.Contains(table))
        {
            var right = positions.Count == 0 ? 0 : positions.Max(pair => pair.Value.X + Size(pair.Key).Width) + PlacementGap * 2;
            var top = positions.Count == 0 ? 0 : positions.Min(pair => pair.Value.Y);
            positions[table] = new Point(right, top);
        }

        Update($"Showing {graph.Tables.Count} tables.");
        return true;
    }

    public void Toggle(RelationshipToggle toggle)
    {
        ArgumentNullException.ThrowIfNull(toggle);
        Change(() => graph!.Toggle(toggle), toggle.Table, placeRight: !toggle.IsIncoming);
    }

    public void ToggleAll(SchemaObject table) => Change(() => graph!.ToggleAll(table), table, placeRight: true);

    public void Remove(SchemaObject table) => Change(() => graph!.Remove(table), table, placeRight: true);

    public void Move(SchemaObject table, Point topLeft)
    {
        positions[table] = topLeft;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void AutoArrange()
    {
        if (graph is null)
        {
            return;
        }

        var tables = graph.Tables.ToList();
        var ids = tables.Select((table, index) => (table, index)).ToDictionary(pair => pair.table, pair => pair.index);
        var nodes = tables.Select((table, index) => { var size = Size(table); return new LayoutNode(index, size.Width, size.Height); }).ToList();
        var edges = graph.Edges
            .Select(edge => (From: graph.Find(edge.FromSchema, edge.FromTable), To: graph.Find(edge.ToSchema, edge.ToTable)))
            .Where(edge => edge.From is not null && edge.To is not null)
            .Select(edge => (ids[edge.From!], ids[edge.To!]))
            .ToList();
        foreach (var position in LayeredLayout.Arrange(nodes, edges))
        {
            positions[tables[position.Id]] = new Point(position.X, position.Y);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        FitRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Fit() => FitRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private async Task CopyImageAsync()
    {
        if (RenderImage?.Invoke() is not { } image)
        {
            StatusText = "Add a table first.";
            return;
        }

        using (image)
        {
            await dialogs.CopyImageAsync(image);
        }

        StatusText = "The diagram image is on the clipboard.";
    }

    [RelayCommand]
    private async Task SaveImageAsync()
    {
        if (RenderImage?.Invoke() is not { } image)
        {
            StatusText = "Add a table first.";
            return;
        }

        using (image)
        {
            var suggested = string.Create(CultureInfo.InvariantCulture, $"{Database}.{DateTime.Now:yyyyMMdd-HHmmss}.png");
            if (await dialogs.PickImageSavePathAsync(suggested) is not { } path)
            {
                return;
            }

            image.Save(path, PngBitmapEncoderOptions.Default);
            await dialogs.CopyTextAsync(path);
            StatusText = $"Saved {path} (the path is on the clipboard).";
        }
    }

    partial void OnSelectedDisplayChanged(DiagramDisplayOption value)
    {
        nodes = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    partial void OnShowInferredChanged(bool value)
    {
        graph?.SetIncludeInferred(value);
        nodes = null;
        Forget();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The box for a table in the current display mode.</summary>
    public DiagramNode Build(SchemaObject table)
    {
        var toggles = graph!.TogglesFor(table);
        var title = table.Schema is null ? table.Name : $"{table.Schema}.{table.Name}";
        var rows = new List<DiagramRow>();
        if (Mode != DiagramDisplayMode.TableNames)
        {
            var top = HeaderHeight;
            foreach (var column in table.Columns)
            {
                var toggle = toggles.FirstOrDefault(item => string.Equals(item.Column, column.Name, StringComparison.OrdinalIgnoreCase));
                rows.Add(new DiagramRow(
                    column.Name,
                    Mode == DiagramDisplayMode.ColumnNamesAndTypes ? column.DataType : null,
                    column.Name,
                    column.IsPrimaryKey,
                    toggle is not null,
                    toggle,
                    top));
                top += RowHeight;
            }

            if (toggles.FirstOrDefault(toggle => toggle.IsIncoming) is { } incoming)
            {
                var count = graph.RelationshipsOf(incoming).Select(relationship => (relationship.FromSchema, relationship.FromTable)).Distinct().Count();
                rows.Add(new DiagramRow(count == 1 ? "referenced by 1 table" : $"referenced by {count} tables", null, null, false, false, incoming, top));
            }
        }

        var width = Measure(title, bold: true) + (toggles.Count > 0 && Mode == DiagramDisplayMode.TableNames ? ToggleSize + Padding : 0);
        foreach (var row in rows)
        {
            var rowWidth = 18 + Measure(row.Text) + (row.Detail is null ? 0 : 12 + Measure(row.Detail)) + (row.Toggle is null ? 0 : ToggleSize + Padding);
            width = Math.Max(width, rowWidth);
        }

        var height = HeaderHeight + (rows.Count * RowHeight) + (rows.Count > 0 ? 4 : 0);
        return new DiagramNode(table, title, rows, Mode == DiagramDisplayMode.TableNames && toggles.Count > 0,
            toggles.Count > 0 && toggles.All(graph.IsExpanded), new Size(Math.Ceiling(width + (Padding * 2)), height));
    }

    public static Typeface Typeface(bool bold = false) => new(FontFamily.Default, FontStyle.Normal, bold ? FontWeight.SemiBold : FontWeight.Normal);

    private static double Measure(string text, bool bold = false) =>
        new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface(bold), FontSize, null).WidthIncludingTrailingWhitespace;

    private Size Size(SchemaObject table) => Build(table).Size;

    private async Task LoadAsync(string? startTable)
    {
        try
        {
            var schema = await Task.Run(() => services.Schema.GetSchemaAsync(Connection, Database, refresh: false, CancellationToken.None));
            graph = new RelationshipGraph(schema, ShowInferred);
            TableNames.Add(AllTables);
            foreach (var table in graph.Candidates)
            {
                TableNames.Add(NameOf(table));
            }

            StatusText = schema.Relationships.Count == 0
                ? "This database declares no foreign keys; relationships shown are inferred from column names (dashed)."
                : "Find a table to start.";
            if (startTable is not null)
            {
                AddTable(startTable);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            StatusText = $"Could not load the schema: {services.Platforms.Get(Connection.Platform).DescribeError(exception)}";
        }
    }

    public static string NameOf(SchemaObject table) => table.Schema is null ? table.Name : $"{table.Schema}.{table.Name}";

    private SchemaObject? Resolve(string name)
    {
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        return graph!.Candidates.FirstOrDefault(table => string.Equals(NameOf(table), name, StringComparison.OrdinalIgnoreCase))
            ?? (dot < 0 ? graph.Candidates.FirstOrDefault(table => string.Equals(table.Name, name, StringComparison.OrdinalIgnoreCase)) : null);
    }

    // Tables a change reveals go in a column beside the table it came from: right for what it
    // references, left for what references it, below anything already there.
    private void Change(Action change, SchemaObject from, bool placeRight)
    {
        if (graph is null)
        {
            return;
        }

        var before = graph.Tables.ToHashSet();
        change();
        nodes = null;
        Forget();
        var added = graph.Tables.Where(table => !before.Contains(table)).ToList();
        if (added.Count > 0)
        {
            var origin = positions.GetValueOrDefault(from);
            var x = placeRight
                ? origin.X + Size(from).Width + (PlacementGap * 2)
                : origin.X - (PlacementGap * 2) - added.Max(table => Size(table).Width);
            var y = origin.Y;
            foreach (var table in added)
            {
                var size = Size(table);
                while (Overlaps(new Rect(x, y, size.Width, size.Height)))
                {
                    y += RowHeight * 2;
                }

                positions[table] = new Point(x, y);
                y += size.Height + PlacementGap;
            }
        }

        Update($"Showing {graph.Tables.Count} tables.");
    }

    private bool Overlaps(Rect box) =>
        positions.Any(pair => graph!.Tables.Contains(pair.Key) && new Rect(pair.Value, Size(pair.Key)).Inflate(PlacementGap / 2).Intersects(box));

    // Positions of tables no longer shown are dropped, so a table shown again is placed afresh.
    private void Forget()
    {
        foreach (var table in positions.Keys.Where(table => !graph!.Tables.Contains(table)).ToList())
        {
            positions.Remove(table);
        }
    }

    private void Update(string status)
    {
        StatusText = status;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
