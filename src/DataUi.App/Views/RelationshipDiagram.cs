using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using DataUi.App.ViewModels;
using DataUi.Core.Diagram;
using DataUi.Core.Schema;

namespace DataUi.App.Views;

/// <summary>
/// Draws a relationship diagram: table boxes with their columns, keys and +/− toggles, and arrows
/// from referencing columns to the columns they reference (dashed when inferred). Drag a table to
/// move it, drag the background to pan, Ctrl+wheel to zoom. Everything is drawn here rather than
/// built from controls, so large diagrams stay cheap and export renders the same picture.
/// </summary>
public sealed class RelationshipDiagram : Control
{
    private const double ExportMargin = 24;
    private const double CurveReach = 60;

    private DiagramDocumentViewModel? diagram;
    private double zoom = 1;
    private Vector pan = new(20, 20);
    private SchemaObject? dragging;
    private Point dragOffset;
    private Point? panStart;
    private Vector panAtStart;

    public RelationshipDiagram()
    {
        ClipToBounds = true;
        Focusable = true;
        DataContextChanged += (_, _) => Attach(DataContext as DiagramDocumentViewModel);
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();

        // Touchpad and touch-screen pinch; Scale is relative to where the pinch began.
        GestureRecognizers.Add(new PinchGestureRecognizer());
        Pinch += (_, e) =>
        {
            pinchStartZoom ??= zoom;
            ZoomTo(pinchStartZoom.Value * e.Scale, e.ScaleOrigin);
            e.Handled = true;
        };
        PinchEnded += (_, _) => pinchStartZoom = null;
    }

    public const double MinimumZoom = 0.2;
    public const double MaximumZoom = 3;
    private const double ZoomStep = 1.25;
    private double? pinchStartZoom;

    public double Zoom => zoom;

    /// <summary>Raised when the zoom changes, so the toolbar can show it.</summary>
    public event EventHandler? ZoomChanged;

    /// <summary>Zooms in or out by a factor, keeping <paramref name="anchor"/> (default: the centre) still.</summary>
    public void ZoomBy(double factor, Point? anchor = null) => ZoomTo(zoom * factor, anchor);

    public void ZoomIn() => ZoomBy(ZoomStep);

    public void ZoomOut() => ZoomBy(1 / ZoomStep);

    /// <summary>Back to actual size, about the centre.</summary>
    public void ResetZoom() => ZoomTo(1);

    private void ZoomTo(double level, Point? anchor = null)
    {
        var point = anchor ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var before = ToDiagram(point);
        zoom = Math.Clamp(level, MinimumZoom, MaximumZoom);
        pan = new Vector(point.X - (before.X * zoom), point.Y - (before.Y * zoom));
        InvalidateVisual();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    // Ctrl+= or Ctrl++ zooms in, Ctrl+- out, Ctrl+0 back to actual size, as in browsers.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyModifiers != KeyModifiers.Control)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.OemPlus or Key.Add:
                ZoomIn();
                e.Handled = true;
                break;
            case Key.OemMinus or Key.Subtract:
                ZoomOut();
                e.Handled = true;
                break;
            case Key.D0 or Key.NumPad0:
                ResetZoom();
                e.Handled = true;
                break;
        }
    }

    /// <summary>Fits the whole diagram in the control, never enlarging past actual size.</summary>
    public void FitToView()
    {
        if (diagram is null || Bounds.Width <= 0 || ContentBounds() is not { } content)
        {
            return;
        }

        zoom = Math.Clamp(Math.Min((Bounds.Width - 40) / content.Width, (Bounds.Height - 40) / content.Height), MinimumZoom, 1);
        pan = new Vector(
            ((Bounds.Width - (content.Width * zoom)) / 2) - (content.X * zoom),
            ((Bounds.Height - (content.Height * zoom)) / 2) - (content.Y * zoom));
        InvalidateVisual();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The whole diagram at actual size, for the clipboard or a file; null when it is empty.</summary>
    public Bitmap? RenderToBitmap()
    {
        if (diagram is null || ContentBounds() is not { } content)
        {
            return null;
        }

        var size = new PixelSize((int)Math.Ceiling(content.Width + (ExportMargin * 2)), (int)Math.Ceiling(content.Height + (ExportMargin * 2)));
        var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.FillRectangle(Palette().Background, new Rect(0, 0, size.Width, size.Height));
            using (context.PushTransform(Matrix.CreateTranslation(ExportMargin - content.X, ExportMargin - content.Y)))
            {
                Draw(context);
            }
        }

        return bitmap;
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Palette().Background, new Rect(Bounds.Size));
        if (diagram is null)
        {
            return;
        }

        using (context.PushTransform(Matrix.CreateScale(zoom, zoom) * Matrix.CreateTranslation(pan)))
        {
            Draw(context, new Rect(ToDiagram(default), ToDiagram(new Point(Bounds.Width, Bounds.Height))));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (diagram is null)
        {
            return;
        }

        Focus();
        var point = ToDiagram(e.GetPosition(this));
        var properties = e.GetCurrentPoint(this).Properties;
        var hit = HitTest(point);
        if (properties.IsRightButtonPressed && hit is { Node: { } rightNode })
        {
            ShowTableMenu(rightNode.Table);
            e.Handled = true;
            return;
        }

        if (!properties.IsLeftButtonPressed)
        {
            return;
        }

        switch (hit)
        {
            case { Toggle: { } toggle }:
                diagram.Toggle(toggle);
                break;
            case { HeaderToggle: true, Node: { } headerNode }:
                diagram.ToggleAll(headerNode.Table);
                break;
            case { Node: { } node }:
                dragging = node.Table;
                dragOffset = point - diagram.PositionOf(node.Table);
                e.Pointer.Capture(this);
                break;
            default:
                panStart = e.GetPosition(this);
                panAtStart = pan;
                e.Pointer.Capture(this);
                break;
        }

        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (diagram is not null && dragging is not null)
        {
            diagram.Move(dragging, ToDiagram(e.GetPosition(this)) - dragOffset);
        }
        else if (panStart is { } start)
        {
            pan = panAtStart + (e.GetPosition(this) - start);
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        dragging = null;
        panStart = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            ZoomBy(Math.Pow(1.15, e.Delta.Y), e.GetPosition(this));
        }
        else
        {
            var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? new Vector(e.Delta.Y, 0) : new Vector(e.Delta.X, e.Delta.Y);
            pan += step * 40;
        }

        InvalidateVisual();
        e.Handled = true;
    }

    private void Attach(DiagramDocumentViewModel? model)
    {
        if (diagram is not null)
        {
            diagram.Changed -= OnChanged;
            diagram.FitRequested -= OnFitRequested;
            diagram.RenderImage = null;
        }

        diagram = model;
        if (diagram is not null)
        {
            diagram.Changed += OnChanged;
            diagram.FitRequested += OnFitRequested;
            diagram.RenderImage = RenderToBitmap;
        }

        InvalidateVisual();
    }

    private void OnChanged(object? sender, EventArgs e) => InvalidateVisual();

    private void OnFitRequested(object? sender, EventArgs e) => FitToView();

    private void ShowTableMenu(SchemaObject table)
    {
        var remove = new MenuItem { Header = $"Remove {DiagramDocumentViewModel.NameOf(table)} from the diagram" };
        remove.Click += (_, _) => diagram?.Remove(table);
        new ContextMenu { ItemsSource = new[] { remove } }.Open(this);
    }

    private Point ToDiagram(Point point) => new((point.X - pan.X) / zoom, (point.Y - pan.Y) / zoom);

    /// <summary>Where a point in the diagram appears in this control, at the current zoom and pan.</summary>
    public Point ToScreen(Point diagramPoint) => new((diagramPoint.X * zoom) + pan.X, (diagramPoint.Y * zoom) + pan.Y);

    /// <summary>Where a relationship's connector starts and ends, in diagram coordinates; null if either table is hidden.</summary>
    public (Point Start, Point End)? ConnectorOf(SchemaRelationship edge)
    {
        ArgumentNullException.ThrowIfNull(edge);
        var nodes = diagram?.Nodes.ToDictionary(node => node.Table);
        return nodes is not null
            && diagram!.Graph!.Find(edge.FromSchema, edge.FromTable) is { } from && nodes.TryGetValue(from, out var fromNode)
            && diagram.Graph.Find(edge.ToSchema, edge.ToTable) is { } to && nodes.TryGetValue(to, out var toNode)
                ? Connector(edge, fromNode, toNode).Ends
                : null;
    }

    private Rect? ContentBounds()
    {
        var nodes = diagram!.Nodes;
        if (nodes.Count == 0)
        {
            return null;
        }

        var boxes = nodes.Select(node => new Rect(diagram.PositionOf(node.Table), node.Size)).ToList();
        return boxes.Aggregate((a, b) => a.Union(b));
    }

    private (DiagramNode? Node, RelationshipToggle? Toggle, bool HeaderToggle) HitTest(Point point)
    {
        foreach (var node in diagram!.Nodes.Reverse())
        {
            var box = new Rect(diagram.PositionOf(node.Table), node.Size);
            if (!box.Contains(point))
            {
                continue;
            }

            if (node.HasHeaderToggle && ToggleRect(box, 0, DiagramDocumentViewModel.HeaderHeight).Inflate(3).Contains(point))
            {
                return (node, null, true);
            }

            foreach (var row in node.Rows.Where(row => row.Toggle is not null))
            {
                if (ToggleRect(box, row.Top, DiagramDocumentViewModel.RowHeight).Inflate(3).Contains(point))
                {
                    return (node, row.Toggle, false);
                }
            }

            return (node, null, false);
        }

        return (null, null, false);
    }

    private static Rect ToggleRect(Rect box, double top, double height) =>
        new(box.Right - DiagramDocumentViewModel.Padding - DiagramDocumentViewModel.ToggleSize,
            box.Y + top + ((height - DiagramDocumentViewModel.ToggleSize) / 2),
            DiagramDocumentViewModel.ToggleSize,
            DiagramDocumentViewModel.ToggleSize);

    // Only what falls inside <paramref name="visible"/> is drawn, so large diagrams stay smooth;
    // export passes no limit.
    private void Draw(DrawingContext context, Rect? visible = null)
    {
        var palette = Palette();
        var nodes = diagram!.Nodes;
        var byTable = nodes.ToDictionary(node => node.Table);
        bool Shown(Rect box) => visible is not { } area || area.Intersects(box);
        foreach (var edge in diagram.Edges)
        {
            if (diagram.Graph!.Find(edge.FromSchema, edge.FromTable) is { } from && byTable.TryGetValue(from, out var fromNode)
                && diagram.Graph.Find(edge.ToSchema, edge.ToTable) is { } to && byTable.TryGetValue(to, out var toNode)
                && Shown(new Rect(diagram.PositionOf(from), fromNode.Size).Union(new Rect(diagram.PositionOf(to), toNode.Size)).Inflate(CurveReach)))
            {
                DrawEdge(context, edge, fromNode, toNode, palette);
            }
        }

        foreach (var node in nodes.Where(node => Shown(new Rect(diagram.PositionOf(node.Table), node.Size))))
        {
            DrawNode(context, node, palette);
        }
    }

    private void DrawNode(DrawingContext context, DiagramNode node, DiagramPalette palette)
    {
        var box = new Rect(diagram!.PositionOf(node.Table), node.Size);
        context.DrawRectangle(palette.Box, palette.Border, box, 4, 4);
        var header = new Rect(box.X, box.Y, box.Width, DiagramDocumentViewModel.HeaderHeight);
        context.DrawRectangle(node.Table.Kind == SchemaObjectKind.View ? palette.ViewHeader : palette.Header, null, header.Deflate(new Thickness(1, 1, 1, 0)), 4, 4);
        DrawText(context, node.Title, new Point(box.X + DiagramDocumentViewModel.Padding, box.Y + 5), palette.Text, bold: true);
        if (node.HasHeaderToggle)
        {
            DrawToggle(context, ToggleRect(box, 0, DiagramDocumentViewModel.HeaderHeight), node.HeaderExpanded, palette);
        }

        foreach (var row in node.Rows)
        {
            var y = box.Y + row.Top + 2;
            var x = box.X + DiagramDocumentViewModel.Padding;
            if (row.Column is null)
            {
                DrawText(context, row.Text, new Point(x, y), palette.Muted, italic: true);
            }
            else
            {
                if (row.IsPrimaryKey || row.IsForeignKey)
                {
                    DrawText(context, row.IsPrimaryKey ? "PK" : "FK", new Point(x - 2, y + 2), row.IsPrimaryKey ? palette.Key : palette.Accent, size: 8);
                }

                var nameWidth = DrawText(context, row.Text, new Point(x + 16, y), palette.Text, bold: row.IsPrimaryKey);
                if (row.Detail is not null)
                {
                    DrawText(context, row.Detail, new Point(x + 16 + nameWidth + 10, y), palette.Muted);
                }
            }

            if (row.Toggle is { } toggle)
            {
                DrawToggle(context, ToggleRect(box, row.Top, DiagramDocumentViewModel.RowHeight), diagram.Graph!.IsExpanded(toggle), palette);
            }
        }
    }

    private static void DrawToggle(DrawingContext context, Rect rect, bool expanded, DiagramPalette palette)
    {
        context.DrawRectangle(palette.Box, palette.ToggleBorder, rect, 2, 2);
        var middle = rect.Center;
        var reach = (rect.Width / 2) - 3;
        context.DrawLine(palette.TogglePen, new Point(middle.X - reach, middle.Y), new Point(middle.X + reach, middle.Y));
        if (!expanded)
        {
            context.DrawLine(palette.TogglePen, new Point(middle.X, middle.Y - reach), new Point(middle.X, middle.Y + reach));
        }
    }

    // A curve from the referencing column's side to the referenced column, with an arrowhead.
    private void DrawEdge(DrawingContext context, SchemaRelationship edge, DiagramNode from, DiagramNode to, DiagramPalette palette)
    {
        var ((start, end), startControl, endControl) = Connector(edge, from, to);
        var pen = edge.IsInferred ? palette.InferredPen : palette.EdgePen;
        var geometry = new StreamGeometry();
        using (var stream = geometry.Open())
        {
            stream.BeginFigure(start, false);
            stream.CubicBezierTo(startControl, endControl, end);
            stream.EndFigure(false);
        }

        context.DrawGeometry(null, pen, geometry);

        // Arrowhead along the curve's final direction.
        var along = end - endControl;
        var length = Math.Sqrt((along.X * along.X) + (along.Y * along.Y));
        var unit = length < 0.01 ? new Vector(1, 0) : along / length;
        var normal = new Vector(-unit.Y, unit.X);
        var arrow = new StreamGeometry();
        using (var stream = arrow.Open())
        {
            stream.BeginFigure(end, true);
            stream.LineTo(end - (unit * 9) + (normal * 4.5));
            stream.LineTo(end - (unit * 9) - (normal * 4.5));
            stream.EndFigure(true);
        }

        context.DrawGeometry(edge.IsInferred ? palette.Muted : palette.Edge, null, arrow);
    }

    // Connectors are worked out from where the tables are now, so they follow a table as it is dragged.
    private ((Point Start, Point End) Ends, Point StartControl, Point EndControl) Connector(SchemaRelationship edge, DiagramNode from, DiagramNode to)
    {
        var fromBox = new Rect(diagram!.PositionOf(from.Table), from.Size);
        var toBox = new Rect(diagram.PositionOf(to.Table), to.Size);
        var fromY = fromBox.Y + RowMiddle(from, edge.FromColumns[0]);
        var toY = toBox.Y + RowMiddle(to, edge.ToColumns[0]);
        Point start, end, startControl, endControl;
        if (from.Table == to.Table)
        {
            start = new Point(fromBox.Right, fromY);
            end = new Point(fromBox.Right, toY + (Math.Abs(toY - fromY) < 1 ? 10 : 0));
            startControl = start + new Vector(CurveReach, 0);
            endControl = end + new Vector(CurveReach, 0);
        }
        else
        {
            var rightwards = toBox.Center.X >= fromBox.Center.X;
            start = new Point(rightwards ? fromBox.Right : fromBox.Left, fromY);
            end = new Point(rightwards ? toBox.Left : toBox.Right, toY);
            var direction = rightwards ? 1 : -1;
            startControl = start + new Vector(CurveReach * direction, 0);
            endControl = end - new Vector(CurveReach * direction, 0);
        }

        return ((start, end), startControl, endControl);
    }

    private static double RowMiddle(DiagramNode node, string column) =>
        node.Rows.FirstOrDefault(row => string.Equals(row.Column, column, StringComparison.OrdinalIgnoreCase)) is { } row
            ? row.Top + (DiagramDocumentViewModel.RowHeight / 2)
            : DiagramDocumentViewModel.HeaderHeight / 2;

    private static double DrawText(DrawingContext context, string text, Point origin, IBrush brush, bool bold = false, bool italic = false, double size = DiagramDocumentViewModel.FontSize)
    {
        var typeface = new Typeface(FontFamily.Default, italic ? FontStyle.Italic : FontStyle.Normal, bold ? FontWeight.SemiBold : FontWeight.Normal);
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, brush);
        context.DrawText(formatted, origin);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    private DiagramPalette Palette() => ActualThemeVariant == ThemeVariant.Dark ? DiagramPalette.Dark : DiagramPalette.Light;

    private sealed record DiagramPalette(
        IBrush Background, IBrush Box, IBrush Header, IBrush ViewHeader, IPen Border, IBrush Text, IBrush Muted,
        IBrush Key, IBrush Accent, IBrush Edge, IPen EdgePen, IPen InferredPen, IPen ToggleBorder, IPen TogglePen)
    {
        public static DiagramPalette Light { get; } = Create(
            background: "#FFFFFF", box: "#FBFBFC", header: "#E4ECF7", viewHeader: "#E9F3E6", border: "#9AA6B5",
            text: "#1E1E1E", muted: "#6B7280", key: "#B8860B", accent: "#2563EB", edge: "#4B6FB5");

        public static DiagramPalette Dark { get; } = Create(
            background: "#1E1E1E", box: "#2A2B2E", header: "#33415C", viewHeader: "#2F4A33", border: "#5A6270",
            text: "#E3E3E3", muted: "#9CA3AF", key: "#E0B341", accent: "#7AA2F7", edge: "#7FA0E0");

        private static DiagramPalette Create(string background, string box, string header, string viewHeader, string border,
            string text, string muted, string key, string accent, string edge)
        {
            IBrush Brush(string colour) => new ImmutableSolidColorBrush(Color.Parse(colour));
            return new DiagramPalette(
                Brush(background), Brush(box), Brush(header), Brush(viewHeader), new ImmutablePen(Color.Parse(border).ToUInt32(), 1),
                Brush(text), Brush(muted), Brush(key), Brush(accent), Brush(edge),
                new ImmutablePen(Color.Parse(edge).ToUInt32(), 1.4),
                new ImmutablePen(Color.Parse(muted).ToUInt32(), 1.2, new ImmutableDashStyle([4, 3], 0)),
                new ImmutablePen(Color.Parse(border).ToUInt32(), 1),
                new ImmutablePen(Color.Parse(text).ToUInt32(), 1.4));
        }
    }
}
