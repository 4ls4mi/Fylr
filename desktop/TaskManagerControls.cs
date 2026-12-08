using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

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

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width = ActualWidth, height = ActualHeight;
        if (width < 4 || height < 4) return;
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
    }

    void Draw(DrawingContext dc, IReadOnlyList<double>? values, Brush? line, Brush? fill, double width, double height)
    {
        if (values == null || values.Count < 2 || line == null) return;
        var max = Math.Max(Max, 0.0001);
        var step = width / Math.Max(1, Capacity - 1);
        var count = values.Count;
        Point At(int index) => new(width - (count - 1 - index) * step, height - Math.Clamp(values[index] / max, 0, 1) * (height - 2) - 1);
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            var first = At(0);
            context.BeginFigure(new Point(first.X, height), true, true);
            context.LineTo(first, true, false);
            for (var index = 1; index < count; index++) context.LineTo(At(index), true, false);
            context.LineTo(new Point(width, height), true, false);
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
    readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false };
    readonly StackPanel body = new();
    readonly Dictionary<string, RowView> views = new();
    readonly Brush ink, muted, faint, accent, hover, selected, edge;
    public List<TmColumn> Columns { get; } = [];
    IReadOnlyList<TmRow> rows = [];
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
    public double MinWidth = 0;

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
        public TmRow Row = new();
        public bool Hovered;
    }

    public TmTable(FylrWindow owner, Brush ink, Brush muted, Brush faint, Brush accent, Brush hover, Brush selected, Brush edge)
    {
        this.owner = owner; this.ink = ink; this.muted = muted; this.faint = faint; this.accent = accent; this.hover = hover; this.selected = selected; this.edge = edge;
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(header, 0);
        Grid.SetRow(scroll, 1);
        scroll.Content = body;
        Root.Children.Add(header);
        Root.Children.Add(scroll);
        // The scroll bars stay out of sight; the wheel scrolls, Shift+wheel goes sideways.
        scroll.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Shift) { scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta); e.Handled = true; }
        };
        Root.Focusable = true;
        Root.KeyDown += (_, e) => HandleKey(e);
    }

    void ApplyColumns(Grid grid)
    {
        grid.ColumnDefinitions.Clear();
        foreach (var column in Columns)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = column.Width <= 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(column.Width), MinWidth = column.Width <= 0 ? 160 : 0 });
    }

    public void BuildHeader()
    {
        header.Children.Clear();
        ApplyColumns(header);
        header.Margin = new Thickness(0, 0, 0, 2);
        if (ProcessLayout) header.SetResourceReference(Panel.BackgroundProperty, "FylrThemeMenuFill");
        for (var index = 0; index < Columns.Count; index++)
        {
            var column = Columns[index];
            var at = index;
            var stack = new StackPanel { HorizontalAlignment = column.Right ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(column.Right ? 0 : 12, ProcessLayout ? 7 : 4, ProcessLayout ? 9 : 12, ProcessLayout ? 7 : 4) };
            var label = new TextBlock { Text = column.Header + (SortColumn == index ? (SortDescending ? "  ↓" : "  ↑") : ""), Foreground = SortColumn == index ? ink : muted, FontSize = 12, FontWeight = FontWeights.SemiBold, TextAlignment = column.Right ? TextAlignment.Right : TextAlignment.Left };
            stack.Children.Add(label);
            if (column.Sub.Length > 0) stack.Children.Add(new TextBlock { Text = column.Sub, Foreground = ink, FontSize = 15, FontWeight = FontWeights.SemiBold, TextAlignment = column.Right ? TextAlignment.Right : TextAlignment.Left });
            var cell = new Border { Background = Brushes.Transparent, Child = stack, Cursor = column.Sort != null ? Cursors.Hand : Cursors.Arrow };
            if (ProcessLayout)
            {
                cell.ToolTip = column.Header switch
                {
                    "PID" => "Process ID. App groups show the lead process ID.",
                    "I/O read" or "I/O write" => "Process I/O rate from Windows counters, which include file and device I/O.",
                    "TCP" => "Number of active TCP connections.",
                    _ => null
                };
            }
            cell.MouseLeftButtonUp += (_, _) =>
            {
                if (column.Sort == null) return;
                if (SortColumn == at) SortDescending = !SortDescending; else { SortColumn = at; SortDescending = at != 0; }
                BuildHeader();
                SortChanged?.Invoke();
            };
            Grid.SetColumn(cell, index);
            header.Children.Add(cell);
        }
        var line = new Border { Height = 1, Background = edge, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
        Grid.SetColumnSpan(line, Math.Max(1, Columns.Count));
        header.Children.Add(line);
    }

    public void SetRows(IReadOnlyList<TmRow> rows)
    {
        this.rows = rows;
        var keep = new HashSet<string>(rows.Select(row => row.Key));
        foreach (var gone in views.Keys.Where(key => !keep.Contains(key)).ToList())
        {
            body.Children.Remove(views[gone].Frame);
            views.Remove(gone);
        }
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (!views.TryGetValue(row.Key, out var view)) { view = Create(row); views[row.Key] = view; }
            Update(view, row);
            if (index >= body.Children.Count || !ReferenceEquals(body.Children[index], view.Frame))
            {
                body.Children.Remove(view.Frame);
                body.Children.Insert(Math.Min(index, body.Children.Count), view.Frame);
            }
        }
        var selectionChanged = selection.RemoveWhere(key => !CanSelect(key)) > 0;
        if (selectionAnchor != null && !CanSelect(selectionAnchor)) selectionAnchor = null;
        if (SelectedKey != null && !CanSelect(SelectedKey)) SelectedKey = SelectedRows.FirstOrDefault()?.Key;
        PaintAll();
        if (selectionChanged) NotifySelectionChanged();

        bool CanSelect(string key) => views.TryGetValue(key, out var view) &&
            (!AllowMultipleSelection || !view.Row.IsHeader && !view.Row.IsContext);
    }

    public void Select(string? key) => Select(key, ModifierKeys.None);

    internal void Select(string? key, ModifierKeys modifiers)
    {
        if (!AllowMultipleSelection) modifiers = ModifierKeys.None;
        if (AllowMultipleSelection && key != null && (!views.TryGetValue(key, out var target) || target.Row.IsHeader || target.Row.IsContext)) return;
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
        PaintAll();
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
        if (SelectedKey != null && views.TryGetValue(SelectedKey, out var view)) view.Frame.BringIntoView();
    }

    void NotifySelectionChanged() => SelectionChanged?.Invoke(SelectedKey != null && selection.Contains(SelectedKey) &&
        views.TryGetValue(SelectedKey, out var current) ? current.Row : SelectedRows.FirstOrDefault());

    public void Clear()
    {
        body.Children.Clear();
        views.Clear();
        rows = [];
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
                Margin = new Thickness(column.Right ? 6 : 12, ProcessLayout ? 4 : 7, ProcessLayout ? 9 : 12, ProcessLayout ? 4 : 7)
            };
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
                    var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 3, 6, 3) };
                    view.Subtitle = new TextBlock { Foreground = muted, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis };
                    labels.Children.Add(text);
                    labels.Children.Add(view.Subtitle);
                    panel.Children.Add(labels);
                    text.Margin = new Thickness(0);
                }
                else
                {
                    panel.Children.Add(text);
                    text.Margin = new Thickness(4, 7, 12, 7);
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
        view.Frame.Background = Brushes.Transparent;
        view.Frame.Margin = new Thickness(0, 0, 0, 1);
        view.Frame.MouseEnter += (_, _) => { view.Hovered = true; Paint(view); };
        view.Frame.MouseLeave += (_, _) => { view.Hovered = false; Paint(view); };
        view.Frame.MouseLeftButtonDown += (_, e) =>
        {
            Root.Focus();
            Select(view.Row.Key, Keyboard.Modifiers);
            if (e.ClickCount == 2) Activated?.Invoke(view.Row);
        };
        view.Frame.PreviewMouseRightButtonDown += (_, _) =>
        {
            if (!AllowMultipleSelection || !selection.Contains(view.Row.Key)) Select(view.Row.Key);
        };
        view.Frame.ContextMenuOpening += (_, e) =>
        {
            var menu = MenuFor?.Invoke(view.Row);
            if (menu == null) { e.Handled = true; return; }
            view.Frame.ContextMenu = menu;
        };
        return view;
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
                view.Cells[index].FontSize = 11;
                view.Heats[index].Background = Brushes.Transparent;
            }
            view.Cells[0].FontWeight = FontWeights.SemiBold;
            view.Cells[0].FontSize = 12;
            view.Frame.Margin = new Thickness(0, ProcessLayout ? 3 : 10, 0, 2);
        }
        else
        {
            view.Frame.Margin = new Thickness(0, 0, 0, 1);
            for (var index = 0; index < view.Cells.Length; index++)
            {
                var text = index < row.Cells.Length ? row.Cells[index] : "";
                if (view.Cells[index].Text != text) view.Cells[index].Text = text;
                view.Cells[index].FontWeight = ProcessLayout && index == 0 ? FontWeights.Medium : FontWeights.Normal;
                view.Cells[index].Foreground = row.IsContext ? muted : ink;
                view.Cells[index].FontSize = ProcessLayout ? 12 : 12.5;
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
            view.Chevron.Margin = new Thickness(row.Indent * 18, 0, 0, 0);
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
            view.Icon.Visibility = path == null ? Visibility.Collapsed : Visibility.Visible;
            if (path != null) TaskIcons.Get(path, source => { if (string.Equals(view.IconPath, path, StringComparison.OrdinalIgnoreCase)) view.Icon.Source = source; });
        }
        Paint(view);
    }

    static readonly Dictionary<int, Brush> heatBrushes = new();
    Brush HeatBrush(double strength)
    {
        if (strength <= 0.01) return Brushes.Transparent;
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
        view.Frame.Background = isSelected ? selected : view.Hovered ? hover : ProcessLayout && view.Row.IsHeader ? HeatBrush(.14) : Brushes.Transparent;
    }

    void PaintAll() { foreach (var view in views.Values) Paint(view); }

    void HandleKey(KeyEventArgs e)
    {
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
            case Key.Right or Key.Left when SelectedKey != null && views.TryGetValue(SelectedKey, out var view) && view.Row.Expandable:
                if (view.Row.Expanded != (e.Key == Key.Right)) ToggleRequested?.Invoke(view.Row);
                e.Handled = true; break;
            case Key.Enter when SelectedKey != null && views.TryGetValue(SelectedKey, out var chosen): Activated?.Invoke(chosen.Row); e.Handled = true; break;
        }
        if (e.Handled) ShowSelection();
    }
}
