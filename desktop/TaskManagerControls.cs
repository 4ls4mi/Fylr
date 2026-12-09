using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

// A line graph that keeps the last N samples. Used for every Performance chart.
internal sealed class TmGraph : FrameworkElement
{
    public IReadOnlyList<double> Primary { get; set; } = [];
    public IReadOnlyList<double>? Secondary { get; set; }
    public double Max { get; set; } = 100;
    public int Capacity { get; set; } = 60;
    public Brush LineBrush { get; set; } = Brushes.White;
    public Brush FillBrush { get; set; } = Brushes.Transparent;
    public Brush? SecondLineBrush { get; set; }
    public Brush? SecondFillBrush { get; set; }
    public Brush GridBrush { get; set; } = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));
    public Brush BackBrush { get; set; } = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
    public bool Compact { get; set; }

    // Graphs glide: each new sample slides in from the right over one refresh interval (set from the page's speed),
    // instead of the curve jumping a step. Off when Windows animations are off.
    public static TimeSpan StepDuration { get; set; } = TimeSpan.FromSeconds(1);
    // Animation preset: Off (no glide), Subtle (a short glide) or Smooth (glide over the whole interval).
    public static string Animation { get; set; } = "Smooth";
    static TimeSpan Glide => Animation switch { "Off" => TimeSpan.Zero, "Subtle" => TimeSpan.FromMilliseconds(Math.Min(250, StepDuration.TotalMilliseconds)), _ => StepDuration };
    (int Count, double Last) seen = (-1, double.NaN);
    DateTime slideStart;
    bool sliding;

    void Rendering(object? sender, EventArgs e)
    {
        if (!sliding || DateTime.UtcNow - slideStart >= Glide || !IsVisible)
        {
            sliding = false;
            System.Windows.Media.CompositionTarget.Rendering -= Rendering;
        }
        InvalidateVisual();
    }

    double SlideOffset(double step)
    {
        var values = Primary;
        var marker = (values.Count, values.Count > 0 ? values[^1] : double.NaN);
        if (marker != seen)
        {
            var fresh = seen.Count >= 0 && values.Count >= 2;
            seen = marker;
            if (fresh && SystemParameters.ClientAreaAnimation && Glide > TimeSpan.FromMilliseconds(100))
            {
                slideStart = DateTime.UtcNow;
                if (!sliding) System.Windows.Media.CompositionTarget.Rendering += Rendering;
                sliding = true;
            }
        }
        if (!sliding) return 0;
        var progress = Math.Clamp((DateTime.UtcNow - slideStart).TotalMilliseconds / Math.Max(1, Glide.TotalMilliseconds), 0, 1);
        var eased = 1 - Math.Pow(1 - progress, 2);
        return (1 - eased) * step;
    }

    double slide;

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width = ActualWidth, height = ActualHeight;
        if (width < 4 || height < 4) return;
        slide = SlideOffset(width / Math.Max(1, Capacity - 1));
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, height), Compact ? 4 : 8, Compact ? 4 : 8));
        dc.DrawRoundedRectangle(BackBrush, null, new Rect(0, 0, width, height), Compact ? 4 : 8, Compact ? 4 : 8);
        var gridPen = new Pen(GridBrush, 1);
        if (gridPen.CanFreeze) gridPen.Freeze();
        if (!Compact)
        {
            for (var row = 1; row < 4; row++) dc.DrawLine(gridPen, new Point(0, height * row / 4), new Point(width, height * row / 4));
            for (var column = 1; column < 6; column++) dc.DrawLine(gridPen, new Point(width * column / 6, 0), new Point(width * column / 6, height));
        }
        Draw(dc, Secondary, SecondLineBrush, SecondFillBrush, width, height);
        Draw(dc, Primary, LineBrush, FillBrush, width, height);
        dc.Pop();
    }

    void Draw(DrawingContext dc, IReadOnlyList<double>? values, Brush? line, Brush? fill, double width, double height)
    {
        if (values == null || values.Count < 2 || line == null) return;
        var max = Math.Max(Max, 0.0001);
        var step = width / Math.Max(1, Capacity - 1);
        var count = values.Count;
        Point At(int index) => new(width - (count - 1 - index) * step + slide, height - Math.Clamp(values[index] / max, 0, 1) * (height - 2) - 1);
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            var first = At(0);
            context.BeginFigure(new Point(first.X, height), true, true);
            context.LineTo(first, true, false);
            for (var index = 1; index < count; index++) context.LineTo(At(index), true, false);
            context.LineTo(new Point(width + slide, height), true, false);
        }
        geometry.Freeze();
        if (fill != null) dc.DrawGeometry(fill, null, geometry);
        var stroke = new StreamGeometry();
        using (var context = stroke.Open())
        {
            context.BeginFigure(At(0), false, false);
            for (var index = 1; index < count; index++) context.LineTo(At(index), true, true);
        }
        stroke.Freeze();
        var pen = new Pen(line, Compact ? 1.2 : 1.8) { LineJoin = PenLineJoin.Round };
        if (pen.CanFreeze) pen.Freeze();
        dc.DrawGeometry(null, pen, stroke);
    }
}

internal sealed class TmColumn
{
    public string Id = "";
    public string Header = "";
    public double Width;           // 0 means "take the rest"
    public bool Right;
    public bool Heat;              // shade the cell by its value
    public string Sub = "";        // small total under the header
    public Func<TmRow, string> Text = _ => "";
    public Func<TmRow, IComparable?>? Sort;
}

// One displayed row. Key identifies it between refreshes so the same element is reused and nothing flickers.
internal sealed class TmRow
{
    public string Key = "";
    public object? Tag;
    public string[] Cells = [];
    public double[] Heat = [];
    public int Indent;
    public bool IsHeader;
    public bool IsContext;
    public bool Expandable, Expanded;
    public string Tip = "";
    public string Title = "";
    public string Subtitle = "";
    public IComparable?[] Sorts = [];
    public Brush? Marker;
    public string? IconPath;
}

// A fast, flicker-free table: rows are updated in place and only reordered when the order really changes.
internal sealed class TmTable
{
    readonly FylrWindow owner;
    public readonly Grid Root = new();
    readonly Grid header = new();
    readonly ScrollViewer headerScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false, IsTabStop = false
    };
    bool bodyScrollsSideways;
    double processGutter, processViewportSource;
    readonly RowHost body;
    readonly Dictionary<string, RowView> views = new();
    Dictionary<string, TmRow> rowsByKey = new(StringComparer.Ordinal);
    readonly Dictionary<string, double> columnWidths = new(StringComparer.Ordinal);
    readonly List<TextBlock> processHeaderLabels = new();
    double[]? processWidths;
    double processViewportWidth;
    int? resizedProcessColumn;
    Action<string, double?>? saveColumnWidth;
    static readonly ControlTemplate resizeGripTemplate = CreateResizeGripTemplate();
    RowView? contextPress;
    ContextMenu? openRowMenu;
    IReadOnlyList<TmRow>? deferredRows;
    readonly Brush ink, muted, faint, accent, edge;
    public List<TmColumn> Columns { get; } = [];
    IReadOnlyList<TmRow> rows = [];
    string[] rowOrder = [];
    int rowOrderVersion;
    public string ExportCsv() => TaskManagerCsv.Serialize(Columns.Select(column => column.Header),
        rows.Select(row => row.Cells), Columns.Count);
    readonly HashSet<string> selection = new(StringComparer.Ordinal);
    string? selectionAnchor;
    public bool AllowMultipleSelection { get; init; }
    public bool ProcessLayout { get; init; }
    public string? SelectedKey { get; private set; }
    public IEnumerable<TmRow> SelectedRows => rows.Where(row => selection.Contains(row.Key));
    public int SortColumn = 0;
    public bool SortDescending;
    public event Action<TmRow?>? SelectionChanged;
    public event Action<TmRow>? Activated;
    public event Action<TmRow>? ToggleRequested;
    public Func<TmRow, ContextMenu?>? MenuFor;
    public Action? SortChanged;
    // Right-click on a column header (column index), and a header dragged onto another one (from, to).
    public Action<int>? HeaderMenu;
    public Action<int, int>? ColumnMoved;
    int dragColumn = -1;
    Point dragStart;
    bool draggingColumn;

    sealed class RowView
    {
        public Border Frame = new();
        public Grid Grid = new();
        public TextBlock[] Cells = [];
        public Border[] Heats = [];
        public TextBlock? Chevron;
        public TextBlock? Subtitle;
        public Image? Icon;
        public string? IconPath;
        public Brush? IconEdge, IconHover, IconSelection;
        public TmRow Row = new();
        public bool Hovered;
    }

    sealed class RowContainer : ListBoxItem
    {
        public RowView? View;
    }

    sealed class RowHost : ListBox
    {
        static readonly ControlTemplate hostTemplate = CreateHostTemplate();
        static readonly ControlTemplate itemTemplate = new(typeof(ListBoxItem))
        {
            VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
        };
        readonly TmTable table;

        public RowHost(TmTable table)
        {
            this.table = table;
            Template = hostTemplate;
            ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
            VirtualizingPanel.SetIsVirtualizing(this, true);
            VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
            ScrollViewer.SetVerticalScrollBarVisibility(this, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
            // The corner between the two scroll bars would otherwise be painted in the light system colour.
            Resources[SystemColors.ControlBrushKey] = Brushes.Transparent;
            Focusable = false;
        }

        public ScrollViewer? Scroller => Template.FindName("RowsScroll", this) as ScrollViewer;

        protected override bool IsItemItsOwnContainerOverride(object item) => false;

        protected override DependencyObject GetContainerForItemOverride() =>
            new RowContainer { Template = itemTemplate, Focusable = false, IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };

        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            if (element is RowContainer container && item is string key && table.rowsByKey.TryGetValue(key, out var row))
            {
                if (container.View == null) container.View = table.Create(row);
                else table.ApplyColumns(container.View.Grid);
                table.views[key] = container.View;
                container.View.Hovered = false;
                table.Update(container.View, row);
                container.Content = container.View.Frame;
            }
        }

        protected override void ClearContainerForItemOverride(DependencyObject element, object item)
        {
            if (item is string key && element is RowContainer container && table.views.GetValueOrDefault(key) == container.View)
                table.views.Remove(key);
            base.ClearContainerForItemOverride(element, item);
        }

        static ControlTemplate CreateHostTemplate()
        {
            var scroll = new FrameworkElementFactory(typeof(ScrollViewer), "RowsScroll");
            scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty,
                new TemplateBindingExtension(ScrollViewer.VerticalScrollBarVisibilityProperty));
            scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty,
                new TemplateBindingExtension(ScrollViewer.HorizontalScrollBarVisibilityProperty));
            scroll.SetValue(ScrollViewer.CanContentScrollProperty, true);
            scroll.SetValue(UIElement.FocusableProperty, false);
            scroll.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            return new ControlTemplate(typeof(ListBox)) { VisualTree = scroll };
        }
    }

    sealed class ProcessViewport(TmTable table) : ScrollViewer
    {
        protected override Size MeasureOverride(Size constraint)
        {
            if (double.IsFinite(constraint.Width)) table.FitProcessesToViewport(constraint.Width);
            return base.MeasureOverride(constraint);
        }
    }

    public TmTable(FylrWindow owner, Brush ink, Brush muted, Brush faint, Brush accent, Brush edge)
    {
        this.owner = owner; this.ink = ink; this.muted = muted; this.faint = faint; this.accent = accent; this.edge = edge;
        body = new RowHost(this);
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(headerScroll, 0);
        header.Margin = new Thickness(0, 0, 0, 2);
        headerScroll.Content = header;
        Grid.SetRow(body, 1);
        Root.Children.Add(headerScroll);
        Root.Children.Add(body);
        // The header follows the rows: it leaves room for the vertical scroll bar and scrolls sideways with them.
        body.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.OriginalSource != body.Scroller || e.ViewportWidth <= 0) return;
            if (e.VerticalChange != 0 || e.ExtentHeightChange != 0) UpdateStickyHeader();
            var gutter = Math.Max(0, body.ActualWidth - e.ViewportWidth);
            if (ProcessLayout)
            {
                if (Math.Abs(processGutter - gutter) <= .1) return;
                processGutter = gutter;
                header.Margin = new Thickness(ProcessFrameInset, 0, ProcessFrameInset + gutter, 2);
                if (processViewportSource > 0) { processViewportWidth = 0; FitProcessesToViewport(processViewportSource); }
                return;
            }
            if (Math.Abs(header.Margin.Right - gutter) > .1) header.Margin = new Thickness(0, 0, gutter, 2);
            var width = bodyScrollsSideways ? Math.Max(e.ExtentWidth, e.ViewportWidth) : double.NaN;
            if (!header.Width.Equals(width)) header.Width = width;
            if (Math.Abs(headerScroll.HorizontalOffset - e.HorizontalOffset) > .1) headerScroll.ScrollToHorizontalOffset(e.HorizontalOffset);
        }));
        body.PreviewMouseWheel += (_, e) =>
        {
            if (!bodyScrollsSideways || Keyboard.Modifiers != ModifierKeys.Shift || body.Scroller is not { ScrollableWidth: > 0 } rows) return;
            rows.ScrollToHorizontalOffset(rows.HorizontalOffset - e.Delta);
            e.Handled = true;
        };
        Root.Focusable = true;
        Root.KeyDown += (_, e) => HandleKey(e);
        Root.Unloaded += (_, _) =>
        {
            ReleaseContextPress();
            if (openRowMenu != null) openRowMenu.IsOpen = false;
            FlushDeferredRows();
        };
    }

    void ApplyColumns(Grid grid)
    {
        grid.ColumnDefinitions.Clear();
        for (var index = 0; index < Columns.Count; index++)
        {
            var width = ColumnLength(index);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width, MinWidth = width.IsStar ? DefaultFlexibleWidth : 0 });
        }
    }

    const double DefaultFlexibleWidth = 160;
    const double MaximumColumnWidth = 1600;
    const double ProcessFrameInset = 1;
    const double ProcessValueInset = 8;
    const double ProcessHeatInset = 1;

    double MinimumColumnWidth(int index)
    {
        if (!ProcessLayout) return index == 0 ? 96 : 44;
        return Columns[index].Id switch
        {
            "process" => 104,
            "pid" => 41,
            "cpu" or "gpu" => 39,
            "memory" => 56,
            "io-read" or "io-write" => 53,
            "tcp" => 33,
            "download" or "upload" => 62,
            _ => 44
        };
    }

    double DefaultColumnWidth(int index) => Columns[index].Width > 0 ? Columns[index].Width : DefaultFlexibleWidth;
    double ProcessMinimum => Enumerable.Range(0, Columns.Count).Sum(MinimumColumnWidth);

    GridLength ColumnLength(int index)
    {
        var column = Columns[index];
        if (ProcessLayout) return new GridLength(processWidths?[index] ?? DefaultColumnWidth(index));
        if (columnWidths.TryGetValue(column.Id, out var width)) return new GridLength(width);
        return column.Width > 0 ? new GridLength(column.Width) : new GridLength(1, GridUnitType.Star);
    }

    public void EnableColumnResize(IReadOnlyDictionary<string, double>? saved, Action<string, double?> persist)
    {
        saveColumnWidth = persist;
        for (var index = 0; index < Columns.Count; index++)
            if (Columns[index].Id.Length > 0 && saved != null && saved.TryGetValue(Columns[index].Id, out var width) && double.IsFinite(width))
                columnWidths[Columns[index].Id] = Math.Clamp(width, MinimumColumnWidth(index), MaximumColumnWidth);
        UpdateMinimumTableWidth();
    }

    void UpdateMinimumTableWidth() => Root.MinWidth = ProcessLayout ? ProcessMinimum + 2 * ProcessFrameInset : bodyScrollsSideways ? 0 :
        SystemParameters.VerticalScrollBarWidth + Enumerable.Range(0, Columns.Count).Sum(index =>
    {
        var width = ColumnLength(index);
        return width.IsAbsolute ? width.Value : DefaultFlexibleWidth;
    });

    // Sticky group header: while a group's rows scroll under the column header, that group's header stays pinned on
    // top (with its totals), and clicking it collapses the group like the real header.
    Border? stickyHost;
    RowView? stickyView;
    string? stickyKey;

    void UpdateStickyHeader()
    {
        if (!ProcessLayout || rows.Count == 0 || !rows.Any(row => row.IsHeader)) { HideSticky(); return; }
        var generator = body.ItemContainerGenerator;
        var first = -1;
        for (var index = 0; index < body.Items.Count; index++)
        {
            if (generator.ContainerFromIndex(index) is not FrameworkElement container || !container.IsVisible) continue;
            var top = container.TranslatePoint(new Point(0, 0), body).Y;
            if (top + container.ActualHeight > 1) { first = index; if (top >= -1) break; break; }
        }
        if (first <= 0 || first >= rows.Count) { HideSticky(); return; }
        if (rows[first].IsHeader && generator.ContainerFromIndex(first) is FrameworkElement firstContainer &&
            firstContainer.TranslatePoint(new Point(0, 0), body).Y >= -1) { HideSticky(); return; }
        var group = rows.Take(first + 1).LastOrDefault(row => row.IsHeader);
        if (group == null) { HideSticky(); return; }
        if (stickyHost == null)
        {
            stickyHost = new Border { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(ProcessFrameInset, 0, ProcessFrameInset + processGutter, 0) };
            stickyHost.SetResourceReference(Border.BackgroundProperty, "FylrThemeMenuFill");
            stickyHost.MouseLeftButtonUp += (_, e) => { if (stickyKey != null && rowsByKey.TryGetValue(stickyKey, out var row)) { ToggleRequested?.Invoke(row); e.Handled = true; } };
            Grid.SetRow(stickyHost, 1);
            Root.Children.Add(stickyHost);
        }
        stickyHost.Margin = new Thickness(ProcessFrameInset, 0, ProcessFrameInset + processGutter, 0);
        if (stickyView == null || stickyKey != group.Key)
        {
            stickyView = Create(group);
            stickyHost.Child = stickyView.Frame;
        }
        stickyKey = group.Key;
        ApplyColumns(stickyView.Grid);
        if (stickyView.Grid.ColumnDefinitions.Count == header.ColumnDefinitions.Count)
            for (var index = 0; index < header.ColumnDefinitions.Count; index++)
                stickyView.Grid.ColumnDefinitions[index].Width = header.ColumnDefinitions[index].Width;
        Update(stickyView, group);
        stickyHost.Visibility = Visibility.Visible;
    }

    void HideSticky()
    {
        if (stickyHost != null) stickyHost.Visibility = Visibility.Collapsed;
    }

    // Wide tables scroll sideways inside the row list, so the vertical scroll bar always stays in view and
    // resizing a column only moves that column; the header is kept in step with the rows.
    public FrameworkElement BuildHorizontalScroller()
    {
        if (!ProcessLayout)
        {
            bodyScrollsSideways = true;
            headerScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
            ScrollViewer.SetHorizontalScrollBarVisibility(body, ScrollBarVisibility.Auto);
            UpdateMinimumTableWidth();
            return Root;
        }
        UpdateMinimumTableWidth();
        var scroller = ProcessLayout ? new ProcessViewport(this) : new ScrollViewer();
        scroller.Content = Root;
        scroller.HorizontalScrollBarVisibility = ProcessLayout ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        scroller.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        scroller.Focusable = false;
        scroller.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Shift || scroller.ScrollableWidth <= 0) return;
            scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - e.Delta);
            e.Handled = true;
        };
        return scroller;
    }

    void FitProcessesToViewport(double width)
    {
        processViewportSource = width;
        var contentWidth = Math.Max(ProcessMinimum, width - 2 * ProcessFrameInset - processGutter);
        if (processViewportWidth.Equals(contentWidth)) return;
        processViewportWidth = contentWidth;
        Root.Width = contentWidth + processGutter + 2 * ProcessFrameInset;
        ReflowProcessColumns();
    }

    void ReflowProcessColumns()
    {
        if (processViewportWidth <= 0 || Columns.Count == 0) return;
        var indices = Enumerable.Range(0, Columns.Count).ToArray();
        var widths = indices.Select(MinimumColumnWidth).ToArray();
        var available = Math.Max(0, processViewportWidth - widths.Sum());
        if (resizedProcessColumn is { } resized && columnWidths.TryGetValue(Columns[resized].Id, out var target))
        {
            var addition = Math.Min(Math.Max(0, target - widths[resized]), available);
            widths[resized] += addition;
            available -= addition;
        }
        Allocate(indices.Where(index => index != resizedProcessColumn && columnWidths.ContainsKey(Columns[index].Id)));
        Allocate(indices.Where(index => !columnWidths.ContainsKey(Columns[index].Id)));
        if (!columnWidths.ContainsKey(Columns[0].Id)) widths[0] += available;
        processWidths = widths;
        ApplyWidths(header);
        foreach (var view in views.Values)
        {
            ApplyWidths(view.Grid);
            ApplyTreeIndent(view);
        }
        for (var index = 0; index < processHeaderLabels.Count; index++)
            processHeaderLabels[index].Text = HeaderText(index);

        void Allocate(IEnumerable<int> group)
        {
            var requests = group.Select(index => (Index: index, Extra: Math.Max(0,
                columnWidths.GetValueOrDefault(Columns[index].Id, DefaultColumnWidth(index)) - widths[index]))).ToArray();
            var requested = requests.Sum(item => item.Extra);
            if (requested <= 0 || available <= 0) return;
            var granted = Math.Min(available, requested);
            foreach (var (index, extra) in requests) widths[index] += extra * granted / requested;
            available -= granted;
        }

        void ApplyWidths(Grid grid)
        {
            for (var index = 0; index < grid.ColumnDefinitions.Count; index++)
                grid.ColumnDefinitions[index].Width = new GridLength(widths[index]);
        }
    }

    void SetColumnWidth(int index, double? width)
    {
        if (width != null)
            columnWidths[Columns[index].Id] = Math.Clamp(width.Value, MinimumColumnWidth(index), MaximumColumnWidth);
        else
            columnWidths.Remove(Columns[index].Id);
        if (ProcessLayout)
        {
            ReflowProcessColumns();
            return;
        }
        var length = ColumnLength(index);
        UpdateDefinition(header);
        foreach (var view in views.Values) UpdateDefinition(view.Grid);
        UpdateMinimumTableWidth();

        void UpdateDefinition(Grid grid)
        {
            var definition = grid.ColumnDefinitions[index];
            definition.MinWidth = length.IsStar ? DefaultFlexibleWidth : 0;
            definition.Width = length;
        }
    }

    Thumb BuildResizeGrip(int index)
    {
        var column = Columns[index];
        var grip = new Thumb
        {
            Width = 9, Cursor = Cursors.SizeWE, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch, Focusable = true, Template = resizeGripTemplate,
            Background = edge, ToolTip = "Drag to resize. Double-click to restore the default width."
        };
        AutomationProperties.SetName(grip, "Resize " + column.Header + " column");
        AutomationProperties.SetAutomationId(grip, "FylrTaskColumnResize_" + column.Id);
        double? beforeDrag = null;
        int? beforeDragPriority = null;
        grip.DragStarted += (_, _) =>
        {
            beforeDrag = CustomWidth();
            beforeDragPriority = resizedProcessColumn;
        };
        grip.DragDelta += (_, e) => UpdateWidth(e.HorizontalChange);
        grip.DragCompleted += (_, e) =>
        {
            if (e.Canceled)
            {
                resizedProcessColumn = beforeDragPriority;
                SetColumnWidth(index, beforeDrag);
            }
            else if (CustomWidth() != beforeDrag) saveColumnWidth?.Invoke(column.Id, CustomWidth());
        };
        grip.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            grip.CancelDrag();
            Restore();
            e.Handled = true;
        };
        grip.KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Left: Resize(-12); break;
                case Key.Right: Resize(12); break;
                case Key.Home: Restore(); break;
                case Key.Escape when grip.IsDragging: grip.CancelDrag(); break;
                default: return;
            }
            e.Handled = true;
        };
        return grip;

        double? CustomWidth() => columnWidths.TryGetValue(column.Id, out var width) ? width : null;
        double DisplayWidth() => header.ColumnDefinitions[index].ActualWidth is > 0 and var width
            ? width : column.Width > 0 ? column.Width : DefaultFlexibleWidth;
        void Resize(double delta)
        {
            UpdateWidth(delta);
            saveColumnWidth?.Invoke(column.Id, CustomWidth());
        }
        void UpdateWidth(double delta)
        {
            if (delta == 0) return;
            if (!ProcessLayout)
            {
                SetColumnWidth(index, (CustomWidth() ?? DisplayWidth()) + delta);
                return;
            }
            var effective = processWidths?[index] ?? DisplayWidth();
            var max = Math.Max(MinimumColumnWidth(index), processViewportWidth - ProcessMinimum + MinimumColumnWidth(index));
            var adjusted = Math.Clamp(effective + delta, MinimumColumnWidth(index), max);
            if (adjusted.Equals(effective)) return;
            resizedProcessColumn = index;
            SetColumnWidth(index, adjusted);
        }
        void Restore()
        {
            if (CustomWidth() == null) return;
            if (resizedProcessColumn == index) resizedProcessColumn = null;
            SetColumnWidth(index, null);
            saveColumnWidth?.Invoke(column.Id, null);
        }
    }

    static ControlTemplate CreateResizeGripTemplate()
    {
        var hitArea = new FrameworkElementFactory(typeof(Border));
        hitArea.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var line = new FrameworkElementFactory(typeof(Border), "Divider");
        line.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        line.SetValue(FrameworkElement.WidthProperty, 1d);
        line.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 5, 0, 5));
        line.SetValue(UIElement.IsHitTestVisibleProperty, false);
        line.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        hitArea.AppendChild(line);
        var template = new ControlTemplate(typeof(Thumb)) { VisualTree = hitArea };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(FrameworkElement.WidthProperty, 2d, "Divider"));
        template.Triggers.Add(hover);
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(FrameworkElement.WidthProperty, 2d, "Divider"));
        template.Triggers.Add(focus);
        return template;
    }

    public void BuildHeader()
    {
        header.Children.Clear();
        processHeaderLabels.Clear();
        ApplyColumns(header);
        if (ProcessLayout)
        {
            header.Margin = new Thickness(ProcessFrameInset, 0, ProcessFrameInset + processGutter, 2);
            header.SetResourceReference(Panel.BackgroundProperty, "FylrThemeMenuFill");
        }
        for (var index = 0; index < Columns.Count; index++)
        {
            var column = Columns[index];
            var at = index;
            var stack = new StackPanel
            {
                HorizontalAlignment = column.Right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Margin = new Thickness(column.Right ? 0 : 12, ProcessLayout ? 7 : 4, ProcessLayout ? ProcessValueInset : 12, ProcessLayout ? 7 : 4)
            };
            var label = new TextBlock
            {
                Text = HeaderText(index), Foreground = SortColumn == index ? ink : muted, FontSize = 12,
                FontWeight = FontWeights.SemiBold, TextAlignment = column.Right ? TextAlignment.Right : TextAlignment.Left,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            stack.Children.Add(label);
            if (column.Sub.Length > 0) stack.Children.Add(new TextBlock { Text = column.Sub, Foreground = ink, FontSize = 15, FontWeight = FontWeights.SemiBold, TextAlignment = column.Right ? TextAlignment.Right : TextAlignment.Left });
            var cell = new Border { Background = Brushes.Transparent, Child = stack, Cursor = column.Sort != null ? Cursors.Hand : Cursors.Arrow };
            if (ProcessLayout)
            {
                AppTypography.SetBaseSize(label, 11);
                AutomationProperties.SetName(label, column.Header);
                processHeaderLabels.Add(label);
                cell.ToolTip = column.Header switch
                {
                    "PID" => "Process ID. App groups show the lead process ID.",
                    "I/O read" or "I/O write" => column.Header + " rate from Windows counters, including file and device I/O.",
                    "TCP" => "Number of active TCP connections.",
                    "Download" or "Upload" => column.Header + " rate for measured TCP and UDP traffic. A dash means no measurement.",
                    _ => column.Header
                };
            }
            cell.MouseLeftButtonDown += (_, e) => { dragColumn = at; dragStart = e.GetPosition(header); draggingColumn = false; };
            cell.MouseMove += (_, e) =>
            {
                if (ColumnMoved == null || dragColumn < 0 || e.LeftButton != MouseButtonState.Pressed) return;
                if (Math.Abs(e.GetPosition(header).X - dragStart.X) > 12) { draggingColumn = true; header.Cursor = Cursors.SizeWE; }
            };
            cell.MouseRightButtonUp += (_, e) => { if (HeaderMenu != null) { e.Handled = true; HeaderMenu(at); } };
            cell.MouseLeftButtonUp += (_, _) =>
            {
                var from = dragColumn;
                var dragged = draggingColumn;
                dragColumn = -1; draggingColumn = false; header.Cursor = null;
                if (dragged)
                {
                    if (from >= 0 && from != at) ColumnMoved?.Invoke(from, at);
                    return;
                }
                if (column.Sort == null) return;
                if (SortColumn == at) SortDescending = !SortDescending; else { SortColumn = at; SortDescending = at != 0; }
                BuildHeader();
                SortChanged?.Invoke();
            };
            Grid.SetColumn(cell, index);
            header.Children.Add(cell);
            if (saveColumnWidth != null && column.Id.Length > 0)
            {
                var grip = BuildResizeGrip(index);
                Grid.SetColumn(grip, index);
                header.Children.Add(grip);
            }
        }
        var line = new Border { Height = 1, Background = edge, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
        Grid.SetColumnSpan(line, Math.Max(1, Columns.Count));
        header.Children.Add(line);
    }

    string HeaderText(int index)
    {
        var column = Columns[index];
        var name = TaskManagerLanguage.L(column.Header);
        if (ProcessLayout && processWidths is { } widths && widths[index] < column.Width - 4)
        {
            name = column.Id switch
            {
                "memory" => "Mem",
                "io-read" => "Read",
                "io-write" => "Write",
                "download" => "Down",
                "upload" => "Up",
                _ => name
            };
        }
        if (SortColumn != index) return name;
        return name + (ProcessLayout ? " " : "  ") + (SortDescending ? "↓" : "↑");
    }

    public void SetRows(IReadOnlyList<TmRow> rows)
    {
        if (contextPress != null || openRowMenu != null)
        {
            deferredRows = rows;
            return;
        }
        rowsByKey = new Dictionary<string, TmRow>(rows.Count, StringComparer.Ordinal);
        foreach (var row in rows) rowsByKey.TryAdd(row.Key, row);
        if (rowsByKey.Count != rows.Count) rows = rows.DistinctBy(row => row.Key).ToArray();
        this.rows = rows;
        var selectionChanged = selection.RemoveWhere(key => !CanSelect(key)) > 0;
        if (selectionAnchor != null && !CanSelect(selectionAnchor)) selectionAnchor = null;
        if (SelectedKey != null && !CanSelect(SelectedKey)) SelectedKey = SelectedRows.FirstOrDefault()?.Key;
        if (rowOrder.Length != rows.Count || !rowOrder.SequenceEqual(rows.Select(row => row.Key), StringComparer.Ordinal))
        {
            rowOrder = rows.Select(row => row.Key).ToArray();
            var offset = body.Scroller?.VerticalOffset ?? 0;
            var version = ++rowOrderVersion;
            body.ItemsSource = rowOrder;
            if (offset > 0)
            {
                body.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    if (rowOrderVersion == version) body.Scroller?.ScrollToVerticalOffset(offset);
                }));
            }
        }
        foreach (var (key, view) in views)
            if (rowsByKey.TryGetValue(key, out var row)) Update(view, row);
        if (stickyHost is { Visibility: Visibility.Visible })
            body.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateStickyHeader));
        if (selectionChanged) NotifySelectionChanged();
    }

    bool CanSelect(string key) => rowsByKey.TryGetValue(key, out var row) &&
        (!AllowMultipleSelection || !row.IsHeader && !row.IsContext);

    public void Select(string? key) => Select(key, ModifierKeys.None);

    internal void Select(string? key, ModifierKeys modifiers)
    {
        if (!AllowMultipleSelection) modifiers = ModifierKeys.None;
        if (AllowMultipleSelection && key != null && !CanSelect(key)) return;
        var before = selection.ToArray();
        if (key != null && modifiers.HasFlag(ModifierKeys.Shift) && selectionAnchor != null)
        {
            if (!modifiers.HasFlag(ModifierKeys.Control)) selection.Clear();
            var inRange = false;
            foreach (var row in rows)
            {
                var boundary = row.Key == key || row.Key == selectionAnchor;
                if (!row.IsHeader && !row.IsContext && (inRange || boundary)) selection.Add(row.Key);
                if (boundary && (inRange || key == selectionAnchor)) break;
                if (boundary) inRange = true;
            }
        }
        else if (key != null && modifiers.HasFlag(ModifierKeys.Control))
        {
            if (!selection.Remove(key)) selection.Add(key);
            selectionAnchor = key;
        }
        else
        {
            selection.Clear();
            if (key != null) selection.Add(key);
            selectionAnchor = key;
        }
        SelectedKey = key;
        foreach (var changed in before.Concat(selection))
            if (views.TryGetValue(changed, out var view)) Paint(view);
        NotifySelectionChanged();
    }

    public void SelectAll()
    {
        if (!AllowMultipleSelection) return;
        selection.UnionWith(rows.Where(row => !row.IsHeader && !row.IsContext).Select(row => row.Key));
        SelectedKey ??= SelectedRows.FirstOrDefault()?.Key;
        selectionAnchor = SelectedKey;
        PaintAll();
        NotifySelectionChanged();
    }

    public void ShowSelection()
    {
        if (SelectedKey == null) return;
        if (views.TryGetValue(SelectedKey, out var view)) view.Frame.BringIntoView();
        else body.ScrollIntoView(SelectedKey);
    }

    void NotifySelectionChanged() => SelectionChanged?.Invoke(SelectedKey != null && selection.Contains(SelectedKey) &&
        rowsByKey.TryGetValue(SelectedKey, out var current) ? current : SelectedRows.FirstOrDefault());

    public void Clear()
    {
        deferredRows = null;
        ReleaseContextPress();
        if (openRowMenu != null) openRowMenu.IsOpen = false;
        ++rowOrderVersion;
        body.ItemsSource = null;
        views.Clear();
        rows = [];
        rowOrder = [];
        rowsByKey.Clear();
        selection.Clear();
        SelectedKey = selectionAnchor = null;
    }

    RowView Create(TmRow row)
    {
        var view = new RowView { Row = row };
        ApplyColumns(view.Grid);
        view.Cells = new TextBlock[Columns.Count];
        view.Heats = new Border[Columns.Count];
        for (var index = 0; index < Columns.Count; index++)
        {
            var column = Columns[index];
            var heat = new Border { Background = Brushes.Transparent, Margin = new Thickness(1, 1, 1, 1), CornerRadius = new CornerRadius(6) };
            var text = new TextBlock
            {
                Foreground = ink, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = column.Right ? TextAlignment.Right : TextAlignment.Left,
                Margin = new Thickness(column.Right ? (ProcessLayout ? 3 : 6) : 12, ProcessLayout ? 3 : 5,
                    ProcessLayout ? ProcessValueInset - ProcessHeatInset : 12, ProcessLayout ? 3 : 5)
            };
            if (TaskManagerLanguage.RightToLeft)
            {
                // Values and program names are left-to-right text inside a right-to-left page: lay the cell out LTR
                // (so "125 MB" and "Notepad (2)" read correctly) and mirror its alignment to match the page.
                text.FlowDirection = FlowDirection.LeftToRight;
                text.TextAlignment = column.Right ? TextAlignment.Left : TextAlignment.Right;
                text.Margin = new Thickness(text.Margin.Right, text.Margin.Top, text.Margin.Left, text.Margin.Bottom);
            }
            if (index == 0)
            {
                var panel = new DockPanel();
                var chevron = new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 10, Foreground = muted, VerticalAlignment = VerticalAlignment.Center, Width = 16, TextAlignment = TextAlignment.Center, Cursor = Cursors.Hand };
                DockPanel.SetDock(chevron, Dock.Left);
                chevron.MouseLeftButtonUp += (_, e) => { ToggleRequested?.Invoke(view.Row); e.Handled = true; };
                view.Chevron = chevron;
                var marker = new Border { Width = 3, CornerRadius = new CornerRadius(2), Margin = new Thickness(8, 6, 0, 6), Background = Brushes.Transparent };
                DockPanel.SetDock(marker, Dock.Left);
                marker.Tag = "marker";
                panel.Children.Add(marker);
                panel.Children.Add(chevron);
                var icon = new Image { Width = 18, Height = 18, Margin = new Thickness(2, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, Stretch = Stretch.Uniform, SnapsToDevicePixels = true };
                RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
                DockPanel.SetDock(icon, Dock.Left);
                view.Icon = icon;
                panel.Children.Add(icon);
                if (ProcessLayout)
                {
                    var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 2, 6, 2) };
                    view.Subtitle = new TextBlock { Foreground = muted, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis };
                    AppTypography.SetBaseSize(view.Subtitle, 10);
                    labels.Children.Add(text);
                    labels.Children.Add(view.Subtitle);
                    panel.Children.Add(labels);
                    text.Margin = new Thickness(0);
                }
                else
                {
                    panel.Children.Add(text);
                    text.Margin = new Thickness(4, 5, 12, 5);
                }
                heat.Child = panel;
            }
            else heat.Child = text;
            view.Cells[index] = text;
            view.Heats[index] = heat;
            Grid.SetColumn(heat, index);
            view.Grid.Children.Add(heat);
        }
        view.Frame.Child = view.Grid;
        view.Frame.CornerRadius = new CornerRadius(7);
        view.Frame.BorderThickness = new Thickness(1);
        view.Frame.Background = Brushes.Transparent;
        view.Frame.Margin = new Thickness(0, 0, 0, 1);
        view.Frame.MouseEnter += (_, _) => { view.Hovered = true; Paint(view); };
        view.Frame.MouseLeave += (_, _) => { view.Hovered = false; Paint(view); };
        view.Frame.MouseLeftButtonDown += (_, e) =>
        {
            Root.Focus();
            Select(view.Row.Key, Keyboard.Modifiers);
            if (e.ClickCount == 2) Activated?.Invoke(view.Row);
            e.Handled = true;
        };
        view.Frame.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (!CanOpenContextMenu(view)) return;
            if (view.Frame.CaptureMouse()) contextPress = view;
            e.Handled = true;
        };
        view.Frame.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (!CanOpenContextMenu(view)) return;
            e.Handled = true;
            var hit = new Rect(view.Frame.RenderSize).Contains(e.GetPosition(view.Frame));
            ReleaseContextPress();
            if (hit) OpenContextMenu(view, keyboard: false);
            FlushDeferredRows();
        };
        view.Frame.LostMouseCapture += (_, _) =>
        {
            if (!ReferenceEquals(contextPress, view)) return;
            contextPress = null;
            FlushDeferredRows();
        };
        return view;
    }

    bool CanOpenContextMenu(RowView view) => MenuFor != null && !view.Row.IsHeader && !view.Row.IsContext;

    ContextMenu? PrepareContextMenu(RowView view, bool keyboard)
    {
        if (!CanOpenContextMenu(view)) return null;
        if (!selection.Contains(view.Row.Key)) Select(view.Row.Key);
        var menu = MenuFor!(view.Row);
        if (menu == null || menu.Items.Count == 0) return null;
        menu.PlacementTarget = keyboard ? view.Frame : Root;
        menu.Placement = keyboard ? PlacementMode.Bottom : PlacementMode.MousePoint;
        return menu;
    }

    bool OpenContextMenu(RowView view, bool keyboard)
    {
        if (openRowMenu != null) return false;
        Root.Focus();
        if (PrepareContextMenu(view, keyboard) is not { } menu) return false;
        openRowMenu = menu;
        menu.Closed += OnClosed;
        menu.IsOpen = true;
        return true;

        void OnClosed(object sender, RoutedEventArgs e)
        {
            menu.Closed -= OnClosed;
            openRowMenu = null;
            FlushDeferredRows();
            // A right-click on another row while a menu is open only closes the menu; carry on to that row's menu
            // so it opens with the same click instead of needing a second one.
            Root.Dispatcher.BeginInvoke(() =>
            {
                if (Mouse.RightButton != MouseButtonState.Pressed || contextPress != null || openRowMenu != null || !Root.IsVisible) return;
                if (RowUnderMouse() is { } next && CanOpenContextMenu(next) && next.Frame.CaptureMouse()) contextPress = next;
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    RowView? RowUnderMouse()
    {
        if (Root.InputHitTest(Mouse.GetPosition(Root)) is not DependencyObject hit) return null;
        for (var node = hit; node != null; node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is Border frame && views.Values.FirstOrDefault(view => ReferenceEquals(view.Frame, frame)) is { } view) return view;
        return null;
    }

    void ReleaseContextPress()
    {
        var pressed = contextPress;
        contextPress = null;
        if (pressed?.Frame.IsMouseCaptured == true) pressed.Frame.ReleaseMouseCapture();
    }

    void FlushDeferredRows()
    {
        if (contextPress != null || openRowMenu != null || deferredRows is not { } pending) return;
        deferredRows = null;
        SetRows(pending);
    }

    void Update(RowView view, TmRow row)
    {
        view.Row = row;
        if (row.IsHeader)
        {
            for (var index = 0; index < view.Cells.Length; index++)
            {
                view.Cells[index].Text = index == 0 ? row.Title : ProcessLayout && index < row.Cells.Length ? row.Cells[index] : "";
                view.Cells[index].Foreground = muted;
                if (ProcessLayout) AppTypography.SetBaseSize(view.Cells[index], index == 0 ? 12 : 11);
                else view.Cells[index].FontSize = 11;
                view.Heats[index].Background = Brushes.Transparent;
            }
            view.Cells[0].FontWeight = FontWeights.SemiBold;
            if (TaskManagerLanguage.RightToLeft && TaskManagerLanguage.HasArabic(view.Cells[0].Text))
            {
                view.Cells[0].FlowDirection = FlowDirection.RightToLeft;
                view.Cells[0].TextAlignment = TextAlignment.Left;
            }
            if (!ProcessLayout) view.Cells[0].FontSize = 12;
            view.Frame.Margin = new Thickness(0, ProcessLayout ? 3 : 10, 0, 2);
        }
        else
        {
            view.Frame.Margin = new Thickness(0, 0, 0, 1);
            for (var index = 0; index < view.Cells.Length; index++)
            {
                var text = index < row.Cells.Length ? row.Cells[index] : "";
                if (view.Cells[index].Text != text)
                {
                    view.Cells[index].Text = text;
                    if (ProcessLayout) view.Cells[index].ToolTip = text.Length != 0 ? text : null;
                }
                view.Cells[index].FontWeight = ProcessLayout && index == 0 ? FontWeights.Medium : FontWeights.Normal;
                view.Cells[index].Foreground = row.IsContext ? muted : ink;
                if (ProcessLayout) AppTypography.SetBaseSize(view.Cells[index], index == 0 ? 12 : 11);
                else view.Cells[index].FontSize = 12.5;
                var strength = index < row.Heat.Length ? row.Heat[index] : 0;
                view.Heats[index].Background = HeatBrush(strength);
            }
        }
        if (view.Subtitle != null)
        {
            view.Subtitle.Text = row.Subtitle;
            view.Subtitle.Visibility = row.Subtitle.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        if (view.Chevron != null)
        {
            view.Chevron.Text = row.Expandable || row.IsHeader ? (row.Expanded ? "" : "") : "";
            ApplyTreeIndent(view);
            view.Chevron.Width = 16;
            view.Chevron.HorizontalAlignment = HorizontalAlignment.Right;
            if (view.Chevron.Parent is DockPanel dock && dock.Children.OfType<Border>().FirstOrDefault(border => border.Tag as string == "marker") is { } marker)
                marker.Background = row.Marker ?? Brushes.Transparent;
        }
        view.Frame.ToolTip = row.Tip.Length > 0 ? row.Tip : null;
        if (view.Icon != null && !string.Equals(view.IconPath, row.IconPath, StringComparison.OrdinalIgnoreCase))
        {
            var path = row.IconPath;
            view.IconPath = path;
            view.Icon.Source = null;
            view.IconEdge = view.IconHover = view.IconSelection = null;
            view.Icon.Visibility = path == null ? Visibility.Collapsed : Visibility.Visible;
            if (path != null) TaskIcons.Get(path, source =>
            {
                if (!string.Equals(view.IconPath, path, StringComparison.OrdinalIgnoreCase)) return;
                view.Icon.Source = source;
                if (source == null || SystemParameters.HighContrast || WindowsAppearance.Active) return;
                var color = IconAccent.ForImage(source, Color.FromRgb(142, 179, 224));
                view.IconEdge = IconAccent.Brush(color);
                view.IconHover = IconAccent.Fill(color, selected: false);
                view.IconSelection = IconAccent.Fill(color, selected: true);
                if (view.Hovered || selection.Contains(view.Row.Key)) Paint(view);
            });
        }
        Paint(view);
    }

    void ApplyTreeIndent(RowView view)
    {
        if (view.Chevron == null) return;
        var offset = view.Row.Indent * 18d;
        if (ProcessLayout) offset = Math.Min(offset, Math.Max(0, (processWidths?[0] ?? DefaultFlexibleWidth) - 90));
        view.Chevron.Margin = new Thickness(offset, 0, 0, 0);
    }

    static readonly Dictionary<int, Brush> heatBrushes = new();
    Brush HeatBrush(double strength)
    {
        if (strength <= 0.01 || SystemParameters.HighContrast) return Brushes.Transparent;
        var step = Math.Clamp((int)Math.Round(strength * 12), 1, 12);
        if (!heatBrushes.TryGetValue(step, out var brush) || !ReferenceEquals(accentFor, accent))
        {
            if (!ReferenceEquals(accentFor, accent)) { heatBrushes.Clear(); accentFor = accent; }
            var color = accent is SolidColorBrush solid ? solid.Color : Colors.Orange;
            brush = new SolidColorBrush(Color.FromArgb((byte)(step * 6), color.R, color.G, color.B));
            brush.Freeze();
            heatBrushes[step] = brush;
        }
        return brush;
    }
    static Brush? accentFor;

    void Paint(RowView view)
    {
        var isSelected = selection.Contains(view.Row.Key);
        if (isSelected || view.Hovered)
        {
            if (!SystemParameters.HighContrast && !WindowsAppearance.Active && view.IconEdge != null)
            {
                view.Frame.Background = isSelected ? view.IconSelection : view.IconHover;
                view.Frame.BorderBrush = view.IconEdge;
            }
            else
            {
                view.Frame.SetResourceReference(Border.BackgroundProperty, isSelected ? "FylrItemSelected" : "FylrItemHover");
                view.Frame.SetResourceReference(Border.BorderBrushProperty, isSelected ? "FylrItemSelectedEdge" : "FylrItemHoverEdge");
            }
        }
        else
        {
            view.Frame.Background = ProcessLayout && view.Row.IsHeader ? HeatBrush(.14) : Brushes.Transparent;
            view.Frame.BorderBrush = Brushes.Transparent;
        }
        if (SystemParameters.HighContrast)
        {
            var foreground = isSelected ? SystemColors.HighlightTextBrush : SystemColors.WindowTextBrush;
            foreach (var cell in view.Cells) cell.Foreground = foreground;
            if (view.Subtitle != null) view.Subtitle.Foreground = foreground;
            if (view.Chevron != null) view.Chevron.Foreground = foreground;
        }
    }

    void PaintAll() { foreach (var view in views.Values) Paint(view); }

    void HandleKey(KeyEventArgs e)
    {
        if ((e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift) &&
            SelectedKey != null && views.TryGetValue(SelectedKey, out var contextRow))
        {
            e.Handled = OpenContextMenu(contextRow, keyboard: true);
            return;
        }
        var keys = rows.Where(row => !row.IsHeader && !row.IsContext).Select(row => row.Key).ToList();
        if (keys.Count == 0) return;
        var at = SelectedKey == null ? -1 : keys.IndexOf(SelectedKey);
        var range = Keyboard.Modifiers & ModifierKeys.Shift;
        switch (e.Key)
        {
            case Key.Down: Select(keys[Math.Min(keys.Count - 1, at + 1)], range); e.Handled = true; break;
            case Key.Up: Select(keys[Math.Max(0, at - 1)], range); e.Handled = true; break;
            case Key.Home: Select(keys[0], range); e.Handled = true; break;
            case Key.End: Select(keys[^1], range); e.Handled = true; break;
            case Key.Right or Key.Left when SelectedKey != null && rowsByKey.TryGetValue(SelectedKey, out var row) && row.Expandable:
                if (row.Expanded != (e.Key == Key.Right)) ToggleRequested?.Invoke(row);
                e.Handled = true; break;
            case Key.Enter when SelectedKey != null && rowsByKey.TryGetValue(SelectedKey, out var chosen): Activated?.Invoke(chosen); e.Handled = true; break;
        }
        if (e.Handled) ShowSelection();
    }
}
