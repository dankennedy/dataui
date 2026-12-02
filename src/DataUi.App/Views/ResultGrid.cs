using System.ComponentModel;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using DataUi.App.ViewModels;
using DataUi.Core.Results;

namespace DataUi.App.Views;

/// <summary>
/// The results grid (decision 0016). It draws only the visible cells straight onto the drawing
/// context and creates no control per row or cell, which is what made the Avalonia DataGrid miss
/// the frame budget. Values are read on demand from the columnar <see cref="ResultSet"/>, so rows
/// cost nothing in the UI until they scroll into view. Header row and row numbers stay frozen.
/// </summary>
public sealed class ResultGrid : Control
{
    public static readonly StyledProperty<ResultTabViewModel?> SourceProperty =
        AvaloniaProperty.Register<ResultGrid, ResultTabViewModel?>(nameof(Source));

    private const double FontSize = 12;
    private const double RowHeight = 22;
    private const double CellPadding = 6;
    private const double MinColumnWidth = 36;
    private const double MaxAutoColumnWidth = 480;
    private const double ResizeGrip = 4;
    private const int AutoFitSampleRows = 200;
    private const int WheelRows = 3;
    private const double WheelPixels = 48;

    private readonly ScrollBar verticalBar = new() { Orientation = Orientation.Vertical, AllowAutoHide = false };
    private readonly ScrollBar horizontalBar = new() { Orientation = Orientation.Horizontal, AllowAutoHide = false };

    private ResultTabViewModel? source;
    private IReadOnlyList<ResultColumn> columns = [];
    private double[] columnWidths = [];
    private double[] columnLefts = [0];
    private bool[] rightAligned = [];
    private bool[] manuallySized = [];
    private int autoFittedRows;
    private int rowCount;
    private int firstRow;
    private double horizontalOffset;

    private Palette? palette;
    private MonospaceTextRenderer? monospace;
    private Typeface typeface = new(FontFamily.Default);
    private double characterWidth = 7;
    private Dictionary<(int Row, int Column), FormattedText> textCache = [];
    private Dictionary<(int Row, int Column), FormattedText> nextTextCache = [];

    private int anchorRow = -1;
    private int anchorColumn = -1;
    private int activeRow = -1;
    private int activeColumn = -1;
    private DragMode dragMode;
    private int resizingColumn = -1;
    private double resizeStartX;
    private double resizeStartWidth;

    public ResultGrid()
    {
        Focusable = true;
        ClipToBounds = true;
        VisualChildren.Add(verticalBar);
        VisualChildren.Add(horizontalBar);
        LogicalChildren.Add(verticalBar);
        LogicalChildren.Add(horizontalBar);
        verticalBar.PropertyChanged += OnScrollBarChanged;
        horizontalBar.PropertyChanged += OnScrollBarChanged;
        ContextMenu = BuildContextMenu();
    }

    private enum DragMode
    {
        None,
        Cells,
        Rows,
        Columns,
        Resize,
    }

    private enum Region
    {
        None,
        Corner,
        ColumnHeader,
        RowHeader,
        Cell,
    }

    public ResultTabViewModel? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public int RowCount => rowCount;

    public int ColumnCount => columns.Count;

    public int FirstVisibleRow => firstRow;

    public double GetColumnWidth(int column) => columnWidths[column];

    private const double HeaderHeight = RowHeight;

    private double RowHeaderWidth =>
        Math.Max(40, (Math.Max(1, rowCount).ToString(CultureInfo.InvariantCulture).Length * characterWidth) + (2 * CellPadding));

    private Rect CellsArea
    {
        get
        {
            var left = RowHeaderWidth;
            var right = Math.Max(left, Bounds.Width - verticalBar.Bounds.Width);
            var bottom = Math.Max(HeaderHeight, Bounds.Height - horizontalBar.Bounds.Height);
            return new Rect(left, HeaderHeight, right - left, bottom - HeaderHeight);
        }
    }

    private int ViewportRows => Math.Max(1, (int)(CellsArea.Height / RowHeight));

    private double TotalColumnsWidth => columnLefts[^1];

    private bool HasSelection => activeRow >= 0 && activeColumn >= 0 && rowCount > 0;

    /// <summary>Scrolls so <paramref name="row"/> is visible.</summary>
    public void ScrollToRow(int row)
    {
        if (row < firstRow)
        {
            verticalBar.Value = row;
        }
        else if (row >= firstRow + ViewportRows)
        {
            verticalBar.Value = row - ViewportRows + 1;
        }
    }

    /// <summary>Selects a rectangle of cells, the first pair being the anchor.</summary>
    public void Select(int fromRow, int fromColumn, int toRow, int toColumn)
    {
        anchorRow = Clamp(fromRow, rowCount);
        anchorColumn = Clamp(fromColumn, columns.Count);
        activeRow = Clamp(toRow, rowCount);
        activeColumn = Clamp(toColumn, columns.Count);
        InvalidateVisual();
    }

    public void SelectAll() => Select(0, 0, rowCount - 1, columns.Count - 1);

    /// <summary>The selected cells as tab-separated text, the format spreadsheets and editors paste.</summary>
    public string GetSelectionText(bool includeHeaders)
    {
        if (!HasSelection)
        {
            return string.Empty;
        }

        var (top, left, bottom, right) = SelectionBounds();
        var text = new StringBuilder();
        if (includeHeaders)
        {
            for (var column = left; column <= right; column++)
            {
                if (column > left)
                {
                    text.Append('\t');
                }

                CellFormatter.AppendTsvField(text, columns[column].Name);
            }

            text.Append(Environment.NewLine);
        }

        var result = source!.Result;
        for (var row = top; row <= bottom; row++)
        {
            for (var column = left; column <= right; column++)
            {
                if (column > left)
                {
                    text.Append('\t');
                }

                CellFormatter.AppendTsvField(text, CellFormatter.ForCopy(result.GetValue(row, column)));
            }

            if (row < bottom)
            {
                text.Append(Environment.NewLine);
            }
        }

        return text.ToString();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        {
            Attach(change.GetNewValue<ResultTabViewModel?>());
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ResolveFont();
        ActualThemeVariantChanged += OnThemeChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        verticalBar.Measure(Size.Infinity);
        horizontalBar.Measure(Size.Infinity);
        return new Size(
            double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 200 : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var barWidth = verticalBar.DesiredSize.Width;
        var barHeight = horizontalBar.DesiredSize.Height;
        verticalBar.Arrange(new Rect(finalSize.Width - barWidth, HeaderHeight, barWidth, Math.Max(0, finalSize.Height - HeaderHeight - barHeight)));
        horizontalBar.Arrange(new Rect(RowHeaderWidth, finalSize.Height - barHeight, Math.Max(0, finalSize.Width - RowHeaderWidth - barWidth), barHeight));
        UpdateScrollBars(finalSize);
        return finalSize;
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var palette = this.palette ??= Palette.Resolve(this);
        context.FillRectangle(palette.Background, new Rect(Bounds.Size));
        if (columns.Count == 0)
        {
            return;
        }

        var cells = CellsArea;
        var (firstColumn, lastColumn) = VisibleColumns(cells.Width);
        var lastRow = Math.Min(rowCount - 1, firstRow + ViewportRows);

        using (context.PushClip(cells))
        {
            DrawSelection(context, palette, cells, firstColumn, lastColumn, lastRow);
            DrawCells(context, palette, cells, firstColumn, lastColumn, lastRow);
            DrawGridLines(context, palette, cells, firstColumn, lastColumn, lastRow);
        }

        DrawColumnHeaders(context, palette, cells, firstColumn, lastColumn);
        DrawRowHeaders(context, palette, cells, lastRow);
        context.FillRectangle(palette.HeaderBackground, new Rect(0, 0, cells.Left, HeaderHeight));
        context.DrawLine(palette.HeaderLine, new Point(0, HeaderHeight - 0.5), new Point(cells.Left, HeaderHeight - 0.5));
        context.DrawLine(palette.HeaderLine, new Point(cells.Left - 0.5, 0), new Point(cells.Left - 0.5, HeaderHeight));

        (textCache, nextTextCache) = (nextTextCache, textCache);
        nextTextCache.Clear();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        ArgumentNullException.ThrowIfNull(e);
        Focus();
        var position = e.GetPosition(this);
        var point = e.GetCurrentPoint(this);
        var extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var (region, row, column) = HitTest(position);

        if (region == Region.ColumnHeader && ResizeEdgeAt(position) is var edge and >= 0)
        {
            if (e.ClickCount == 2)
            {
                AutoFitColumn(edge);
                return;
            }

            dragMode = DragMode.Resize;
            resizingColumn = edge;
            resizeStartX = position.X;
            resizeStartWidth = columnWidths[edge];
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (point.Properties.IsRightButtonPressed && region == Region.Cell && IsSelected(row, column))
        {
            return;
        }

        switch (region)
        {
            case Region.Cell:
                SelectFromPointer(row, column, row, column, extend);
                dragMode = DragMode.Cells;
                break;
            case Region.RowHeader:
                SelectFromPointer(row, 0, row, columns.Count - 1, extend);
                dragMode = DragMode.Rows;
                break;
            case Region.ColumnHeader:
                SelectFromPointer(0, column, rowCount - 1, column, extend);
                dragMode = DragMode.Columns;
                break;
            case Region.Corner:
                SelectAll();
                break;
            default:
                return;
        }

        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        ArgumentNullException.ThrowIfNull(e);
        var position = e.GetPosition(this);
        switch (dragMode)
        {
            case DragMode.Resize:
                columnWidths[resizingColumn] = Math.Max(MinColumnWidth, resizeStartWidth + position.X - resizeStartX);
                manuallySized[resizingColumn] = true;
                ColumnsChanged();
                return;
            case DragMode.Cells:
                var (row, column) = CellNearest(position);
                activeRow = row;
                activeColumn = column;
                EnsureVisible(row, column);
                InvalidateVisual();
                return;
            case DragMode.Rows:
                activeRow = CellNearest(position).Row;
                EnsureVisible(activeRow, -1);
                InvalidateVisual();
                return;
            case DragMode.Columns:
                activeColumn = CellNearest(position).Column;
                EnsureVisible(-1, activeColumn);
                InvalidateVisual();
                return;
            default:
                Cursor = HitTest(position).Region == Region.ColumnHeader && ResizeEdgeAt(position) >= 0
                    ? new Cursor(StandardCursorType.SizeWestEast)
                    : Cursor.Default;
                return;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        ArgumentNullException.ThrowIfNull(e);
        dragMode = DragMode.None;
        resizingColumn = -1;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ArgumentNullException.ThrowIfNull(e);
        var horizontal = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? e.Delta.Y : e.Delta.X;
        if (horizontal != 0)
        {
            horizontalBar.Value = Math.Clamp(horizontalBar.Value - (horizontal * WheelPixels), 0, horizontalBar.Maximum);
        }

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Delta.Y != 0)
        {
            verticalBar.Value = Math.Clamp(verticalBar.Value - (Math.Sign(e.Delta.Y) * Math.Max(1, Math.Abs(e.Delta.Y)) * WheelRows), 0, verticalBar.Maximum);
        }

        e.Handled = true;
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        ArgumentNullException.ThrowIfNull(e);
        if (columns.Count == 0 || rowCount == 0)
        {
            return;
        }

        var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        var jump = e.KeyModifiers.HasFlag(command);
        var extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (jump && e.Key == Key.A)
        {
            SelectAll();
            e.Handled = true;
            return;
        }

        if (jump && e.Key == Key.C)
        {
            e.Handled = true;
            await CopyAsync(includeHeaders: extend);
            return;
        }

        var row = Math.Max(0, activeRow);
        var column = Math.Max(0, activeColumn);
        switch (e.Key)
        {
            case Key.Up: row = jump ? 0 : row - 1; break;
            case Key.Down: row = jump ? rowCount - 1 : row + 1; break;
            case Key.Left: column = jump ? 0 : column - 1; break;
            case Key.Right: column = jump ? columns.Count - 1 : column + 1; break;
            case Key.PageUp: row -= ViewportRows; break;
            case Key.PageDown: row += ViewportRows; break;
            case Key.Home:
                column = 0;
                row = jump ? 0 : row;
                break;
            case Key.End:
                column = columns.Count - 1;
                row = jump ? rowCount - 1 : row;
                break;
            default:
                return;
        }

        row = Clamp(row, rowCount);
        column = Clamp(column, columns.Count);
        if (extend && HasSelection)
        {
            activeRow = row;
            activeColumn = column;
        }
        else
        {
            Select(row, column, row, column);
        }

        EnsureVisible(row, column);
        InvalidateVisual();
        e.Handled = true;
    }

    private static int Clamp(int value, int count) => Math.Clamp(value, 0, Math.Max(0, count - 1));

    private void Attach(ResultTabViewModel? tab)
    {
        if (source is not null)
        {
            source.PropertyChanged -= OnSourcePropertyChanged;
        }

        source = tab;
        columns = tab?.Result.Columns ?? [];
        columnWidths = [.. columns.Select(column => HeaderWidth(column.Name))];
        manuallySized = new bool[columns.Count];
        rightAligned = [.. columns.Select(column => IsNumeric(column.ClrType))];
        autoFittedRows = 0;
        rowCount = 0;
        firstRow = 0;
        horizontalOffset = 0;
        anchorRow = anchorColumn = activeRow = activeColumn = -1;
        verticalBar.Value = 0;
        horizontalBar.Value = 0;
        textCache.Clear();
        ColumnsChanged();

        if (tab is not null)
        {
            tab.PropertyChanged += OnSourcePropertyChanged;
            RowsChanged(tab.RowCount);
        }
    }

    private void OnSourcePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ResultTabViewModel.RowCount) && source is not null)
        {
            RowsChanged(source.RowCount);
        }
    }

    private void RowsChanged(int newRowCount)
    {
        var previous = rowCount;
        rowCount = newRowCount;
        if (autoFittedRows < AutoFitSampleRows && rowCount > autoFittedRows)
        {
            AutoFitColumns();
        }

        UpdateScrollBars(Bounds.Size);
        if (previous.ToString(CultureInfo.InvariantCulture).Length != rowCount.ToString(CultureInfo.InvariantCulture).Length)
        {
            InvalidateArrange();
        }

        // Only rows landing in the viewport need a repaint; streaming below it costs nothing.
        if (previous < firstRow + ViewportRows + 1)
        {
            InvalidateVisual();
        }
    }

    /// <summary>Sizes columns not resized by hand to the widest of the header and the first rows.</summary>
    private void AutoFitColumns()
    {
        var sample = Math.Min(rowCount, AutoFitSampleRows);
        var result = source!.Result;
        for (var column = 0; column < columns.Count; column++)
        {
            if (manuallySized[column])
            {
                continue;
            }

            var width = columnWidths[column];
            for (var row = autoFittedRows; row < sample; row++)
            {
                width = Math.Max(width, TextWidth(CellFormatter.ForDisplay(result.GetValue(row, column)).Length));
            }

            columnWidths[column] = Math.Min(width, MaxAutoColumnWidth);
        }

        autoFittedRows = sample;
        ColumnsChanged();
    }

    private void AutoFitColumn(int column)
    {
        var width = HeaderWidth(columns[column].Name);
        var last = Math.Min(rowCount - 1, firstRow + ViewportRows);
        for (var row = firstRow; row <= last; row++)
        {
            width = Math.Max(width, TextWidth(CellFormatter.ForDisplay(source!.Result.GetValue(row, column)).Length));
        }

        columnWidths[column] = Math.Min(width, MaxAutoColumnWidth * 2);
        manuallySized[column] = true;
        ColumnsChanged();
    }

    private double HeaderWidth(string name) => Math.Max(MinColumnWidth, TextWidth(name.Length));

    private double TextWidth(int characters) => (characters * characterWidth) + (2 * CellPadding) + 1;

    private void ColumnsChanged()
    {
        columnLefts = new double[columnWidths.Length + 1];
        for (var column = 0; column < columnWidths.Length; column++)
        {
            columnLefts[column + 1] = columnLefts[column] + columnWidths[column];
        }

        textCache.Clear();
        UpdateScrollBars(Bounds.Size);
        InvalidateVisual();
    }

    private void UpdateScrollBars(Size size)
    {
        var viewportRows = Math.Max(1, (int)((size.Height - HeaderHeight - horizontalBar.DesiredSize.Height) / RowHeight));
        verticalBar.Maximum = Math.Max(0, rowCount - viewportRows);
        verticalBar.ViewportSize = viewportRows;
        verticalBar.SmallChange = 1;
        verticalBar.LargeChange = Math.Max(1, viewportRows - 1);
        verticalBar.IsEnabled = verticalBar.Maximum > 0;

        var viewportWidth = Math.Max(0, size.Width - RowHeaderWidth - verticalBar.DesiredSize.Width);
        horizontalBar.Maximum = Math.Max(0, TotalColumnsWidth - viewportWidth);
        horizontalBar.ViewportSize = viewportWidth;
        horizontalBar.SmallChange = WheelPixels;
        horizontalBar.LargeChange = Math.Max(WheelPixels, viewportWidth * 0.9);
        horizontalBar.IsEnabled = horizontalBar.Maximum > 0;
    }

    private void OnScrollBarChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != RangeBase.ValueProperty)
        {
            return;
        }

        var newFirstRow = (int)Math.Round(verticalBar.Value);
        var newOffset = Math.Round(horizontalBar.Value);
        if (newFirstRow != firstRow || newOffset != horizontalOffset)
        {
            firstRow = newFirstRow;
            horizontalOffset = newOffset;
            InvalidateVisual();
        }
    }

    private void EnsureVisible(int row, int column)
    {
        if (row >= 0)
        {
            ScrollToRow(row);
        }

        if (column >= 0)
        {
            var viewportWidth = CellsArea.Width;
            if (columnLefts[column] < horizontalOffset)
            {
                horizontalBar.Value = columnLefts[column];
            }
            else if (columnLefts[column + 1] > horizontalOffset + viewportWidth)
            {
                horizontalBar.Value = Math.Min(horizontalBar.Maximum, columnLefts[column + 1] - viewportWidth);
            }
        }
    }

    private (int First, int Last) VisibleColumns(double viewportWidth)
    {
        var first = 0;
        while (first < columns.Count - 1 && columnLefts[first + 1] <= horizontalOffset)
        {
            first++;
        }

        var last = first;
        while (last < columns.Count - 1 && columnLefts[last + 1] < horizontalOffset + viewportWidth)
        {
            last++;
        }

        return (first, last);
    }

    private double ColumnX(int column, Rect cells) => cells.Left + columnLefts[column] - horizontalOffset;

    private double RowY(int row, Rect cells) => cells.Top + ((row - firstRow) * RowHeight);

    private void DrawCells(DrawingContext context, Palette palette, Rect cells, int firstColumn, int lastColumn, int lastRow)
    {
        var result = source!.Result;
        for (var row = firstRow; row <= lastRow; row++)
        {
            var y = RowY(row, cells);
            for (var column = firstColumn; column <= lastColumn; column++)
            {
                var value = result.GetValue(row, column);
                var cell = new Rect(ColumnX(column, cells), y, columnWidths[column], RowHeight);
                var brush = value is null ? palette.NullForeground : palette.Foreground;
                if (!DrawFast(context, CellFormatter.ForDisplay(value), cell, rightAligned[column] && value is not null, brush))
                {
                    var text = CellText(result, row, column, palette);
                    context.DrawText(text, new Point(cell.Left + CellPadding, y + ((RowHeight - text.Height) / 2)));
                }
            }
        }
    }

    // Formatted text is kept for cells still visible from the previous frame, so a small scroll
    // only lays out the rows that came into view.
    private FormattedText CellText(ResultSet result, int row, int column, Palette palette)
    {
        if (!textCache.TryGetValue((row, column), out var text))
        {
            var value = result.GetValue(row, column);
            text = new FormattedText(
                CellFormatter.ForDisplay(value),
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                typeface,
                FontSize,
                value is null ? palette.NullForeground : palette.Foreground)
            {
                MaxTextWidth = Math.Max(1, columnWidths[column] - (2 * CellPadding)),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
                TextAlignment = rightAligned[column] && value is not null ? TextAlignment.Right : TextAlignment.Left,
            };
        }

        nextTextCache[(row, column)] = text;
        return text;
    }

    /// <summary>Draws text as an unshaped glyph run; false when the font cannot (caller shapes it instead).</summary>
    private bool DrawFast(DrawingContext context, string text, Rect cell, bool alignRight, IBrush brush)
    {
        if (monospace is null || !monospace.TryCreate(text, cell, CellPadding, alignRight, out var run))
        {
            return false;
        }

        if (run is not null)
        {
            context.DrawGlyphRun(brush, run);
        }

        return true;
    }

    private void DrawSelection(DrawingContext context, Palette palette, Rect cells, int firstColumn, int lastColumn, int lastRow)
    {
        if (!HasSelection)
        {
            return;
        }

        var (top, left, bottom, right) = SelectionBounds();
        top = Math.Max(top, firstRow);
        bottom = Math.Min(bottom, lastRow);
        left = Math.Max(left, firstColumn);
        right = Math.Min(right, lastColumn);
        if (top <= bottom && left <= right)
        {
            var brush = IsFocused ? palette.Selection : palette.InactiveSelection;
            context.FillRectangle(brush, new Rect(
                new Point(ColumnX(left, cells), RowY(top, cells)),
                new Point(ColumnX(right + 1, cells), RowY(bottom + 1, cells))));
        }

        if (activeRow >= firstRow && activeRow <= lastRow && activeColumn >= firstColumn && activeColumn <= lastColumn)
        {
            context.DrawRectangle(palette.ActiveCell, new Rect(
                ColumnX(activeColumn, cells) + 0.5, RowY(activeRow, cells) + 0.5, columnWidths[activeColumn] - 1, RowHeight - 1));
        }
    }

    private void DrawGridLines(DrawingContext context, Palette palette, Rect cells, int firstColumn, int lastColumn, int lastRow)
    {
        var bottom = Math.Min(cells.Bottom, RowY(lastRow + 1, cells));
        var right = Math.Min(cells.Right, ColumnX(lastColumn + 1, cells));
        for (var row = firstRow; row <= lastRow; row++)
        {
            var y = Math.Floor(RowY(row + 1, cells)) - 0.5;
            context.DrawLine(palette.GridLine, new Point(cells.Left, y), new Point(right, y));
        }

        for (var column = firstColumn; column <= lastColumn; column++)
        {
            var x = Math.Floor(ColumnX(column + 1, cells)) - 0.5;
            context.DrawLine(palette.GridLine, new Point(x, cells.Top), new Point(x, bottom));
        }
    }

    private void DrawColumnHeaders(DrawingContext context, Palette palette, Rect cells, int firstColumn, int lastColumn)
    {
        var area = new Rect(cells.Left, 0, cells.Width, HeaderHeight);
        using (context.PushClip(area))
        {
            context.FillRectangle(palette.HeaderBackground, area);
            for (var column = firstColumn; column <= lastColumn; column++)
            {
                var x = ColumnX(column, cells);
                if (!DrawFast(context, columns[column].Name, new Rect(x, 0, columnWidths[column], HeaderHeight), alignRight: false, palette.HeaderForeground))
                {
                    var text = new FormattedText(columns[column].Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, FontSize, palette.HeaderForeground)
                    {
                        MaxTextWidth = Math.Max(1, columnWidths[column] - (2 * CellPadding)),
                        MaxLineCount = 1,
                        Trimming = TextTrimming.CharacterEllipsis,
                    };
                    context.DrawText(text, new Point(x + CellPadding, (HeaderHeight - text.Height) / 2));
                }
                var edge = Math.Floor(x + columnWidths[column]) - 0.5;
                context.DrawLine(palette.HeaderLine, new Point(edge, 0), new Point(edge, HeaderHeight));
            }

            context.DrawLine(palette.HeaderLine, new Point(area.Left, HeaderHeight - 0.5), new Point(area.Right, HeaderHeight - 0.5));
        }
    }

    private void DrawRowHeaders(DrawingContext context, Palette palette, Rect cells, int lastRow)
    {
        var area = new Rect(0, cells.Top, cells.Left, cells.Height);
        using (context.PushClip(area))
        {
            context.FillRectangle(palette.HeaderBackground, area);
            for (var row = firstRow; row <= lastRow; row++)
            {
                var y = RowY(row, cells);
                var number = (row + 1).ToString(CultureInfo.InvariantCulture);
                if (!DrawFast(context, number, new Rect(0, y, cells.Left, RowHeight), alignRight: true, palette.HeaderForeground))
                {
                    var text = new FormattedText(number, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, FontSize, palette.HeaderForeground)
                    {
                        MaxTextWidth = cells.Left - (2 * CellPadding),
                        TextAlignment = TextAlignment.Right,
                    };
                    context.DrawText(text, new Point(CellPadding, y + ((RowHeight - text.Height) / 2)));
                }
            }

            context.DrawLine(palette.HeaderLine, new Point(cells.Left - 0.5, area.Top), new Point(cells.Left - 0.5, area.Bottom));
        }
    }

    private (Region Region, int Row, int Column) HitTest(Point position)
    {
        var cells = CellsArea;
        if (position.X >= cells.Right || position.Y >= cells.Bottom)
        {
            return (Region.None, -1, -1);
        }

        var inHeader = position.Y < HeaderHeight;
        var inRowHeader = position.X < cells.Left;
        if (inHeader && inRowHeader)
        {
            return (Region.Corner, -1, -1);
        }

        var row = inHeader ? -1 : firstRow + (int)((position.Y - cells.Top) / RowHeight);
        var column = inRowHeader ? -1 : ColumnAt(position.X - cells.Left + horizontalOffset);
        if (inHeader)
        {
            return column >= 0 ? (Region.ColumnHeader, -1, column) : (Region.None, -1, -1);
        }

        if (row >= rowCount)
        {
            return (Region.None, -1, -1);
        }

        if (inRowHeader)
        {
            return (Region.RowHeader, row, -1);
        }

        return column >= 0 ? (Region.Cell, row, column) : (Region.None, -1, -1);
    }

    private int ColumnAt(double contentX)
    {
        if (contentX < 0 || contentX >= TotalColumnsWidth)
        {
            return -1;
        }

        var index = Array.BinarySearch(columnLefts, contentX);
        return index >= 0 ? Math.Min(index, columns.Count - 1) : (~index) - 1;
    }

    private (int Row, int Column) CellNearest(Point position)
    {
        var cells = CellsArea;
        if (position.Y < cells.Top && firstRow > 0)
        {
            verticalBar.Value = firstRow - 1;
        }
        else if (position.Y > cells.Bottom)
        {
            verticalBar.Value = Math.Min(verticalBar.Maximum, firstRow + 1);
        }

        var row = Clamp(firstRow + (int)Math.Floor((position.Y - cells.Top) / RowHeight), rowCount);
        var contentX = Math.Clamp(position.X - cells.Left + horizontalOffset, 0, Math.Max(0, TotalColumnsWidth - 1));
        return (row, Clamp(ColumnAt(contentX), columns.Count));
    }

    /// <summary>The column whose right edge is under the pointer in the header, or -1.</summary>
    private int ResizeEdgeAt(Point position)
    {
        var cells = CellsArea;
        for (var column = 0; column < columns.Count; column++)
        {
            var edge = ColumnX(column + 1, cells);
            if (Math.Abs(position.X - edge) <= ResizeGrip && edge > cells.Left)
            {
                return column;
            }
        }

        return -1;
    }

    private void SelectFromPointer(int fromRow, int fromColumn, int toRow, int toColumn, bool extend)
    {
        if (extend && HasSelection)
        {
            activeRow = Clamp(toRow, rowCount);
            activeColumn = Clamp(toColumn, columns.Count);
            InvalidateVisual();
            return;
        }

        Select(fromRow, fromColumn, toRow, toColumn);
    }

    private bool IsSelected(int row, int column)
    {
        if (!HasSelection)
        {
            return false;
        }

        var (top, left, bottom, right) = SelectionBounds();
        return row >= top && row <= bottom && column >= left && column <= right;
    }

    private (int Top, int Left, int Bottom, int Right) SelectionBounds() =>
        (Math.Min(anchorRow, activeRow), Math.Min(anchorColumn, activeColumn), Math.Max(anchorRow, activeRow), Math.Max(anchorColumn, activeColumn));

    private async Task CopyAsync(bool includeHeaders)
    {
        if (HasSelection && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(GetSelectionText(includeHeaders));
        }
    }

    private ContextMenu BuildContextMenu()
    {
        var copy = new MenuItem { Header = "Copy", InputGesture = new KeyGesture(Key.C, KeyModifiers.Control) };
        copy.Click += async (_, _) => await CopyAsync(includeHeaders: false);
        var copyWithHeaders = new MenuItem { Header = "Copy with headers", InputGesture = new KeyGesture(Key.C, KeyModifiers.Control | KeyModifiers.Shift) };
        copyWithHeaders.Click += async (_, _) => await CopyAsync(includeHeaders: true);
        var selectAll = new MenuItem { Header = "Select all", InputGesture = new KeyGesture(Key.A, KeyModifiers.Control) };
        selectAll.Click += (_, _) => SelectAll();
        return new ContextMenu { ItemsSource = new object[] { copy, copyWithHeaders, new Separator(), selectAll } };
    }

    private void ResolveFont()
    {
        var family = this.TryFindResource("CodeFontFamily", out var resource) && resource is FontFamily found ? found : FontFamily.Default;
        typeface = new Typeface(family);
        monospace = MonospaceTextRenderer.TryCreate(typeface, FontSize);
        characterWidth = monospace?.Advance
            ?? new FormattedText("0", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, FontSize, Brushes.Black).WidthIncludingTrailingWhitespace;
        if (source is not null)
        {
            columnWidths = [.. columns.Select(column => HeaderWidth(column.Name))];
            autoFittedRows = 0;
            if (rowCount > 0)
            {
                AutoFitColumns();
            }
        }

        textCache.Clear();
        ColumnsChanged();
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        palette = null;
        textCache.Clear();
        InvalidateVisual();
    }

    private static bool IsNumeric(Type type) =>
        type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte)
        || type == typeof(decimal) || type == typeof(double) || type == typeof(float)
        || type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) || type == typeof(sbyte);

    /// <summary>Theme brushes, looked up per frame so light and dark both follow the OS.</summary>
    private sealed record Palette(
        IBrush Background,
        IBrush Foreground,
        IBrush NullForeground,
        IBrush HeaderBackground,
        IBrush HeaderForeground,
        IBrush Selection,
        IBrush InactiveSelection,
        IPen ActiveCell,
        IPen GridLine,
        IPen HeaderLine)
    {
        public static Palette Resolve(Control control)
        {
            var dark = control.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
            var foreground = Brush(control, "SystemControlForegroundBaseHighBrush", dark ? Colors.White : Colors.Black);
            var accent = control.TryFindResource("SystemAccentColor", control.ActualThemeVariant, out var value) && value is Color color
                ? color
                : Color.FromRgb(0, 120, 215);
            return new Palette(
                Brush(control, "SystemControlBackgroundAltHighBrush", dark ? Color.FromRgb(32, 32, 32) : Colors.White),
                foreground,
                new SolidColorBrush(dark ? Color.FromArgb(128, 255, 255, 255) : Color.FromArgb(128, 0, 0, 0)),
                new SolidColorBrush(dark ? Color.FromRgb(43, 43, 43) : Color.FromRgb(243, 243, 243)),
                new SolidColorBrush(dark ? Color.FromArgb(200, 255, 255, 255) : Color.FromArgb(200, 0, 0, 0)),
                new SolidColorBrush(Color.FromArgb(80, accent.R, accent.G, accent.B)),
                new SolidColorBrush(Color.FromArgb(40, accent.R, accent.G, accent.B)),
                new Pen(new SolidColorBrush(accent), 1),
                new Pen(new SolidColorBrush(dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0)), 1),
                new Pen(new SolidColorBrush(dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(60, 0, 0, 0)), 1));
        }

        private static IBrush Brush(Control control, string key, Color fallback) =>
            control.TryFindResource(key, control.ActualThemeVariant, out var value) && value is IBrush brush ? brush : new SolidColorBrush(fallback);
    }
}
