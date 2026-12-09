using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

// File Explorer's Details columns: right-click the header to choose columns (or "More…"), drag a column edge to
// resize it, drag a heading to move it, and "Size all columns to fit". The choice is kept per folder with the view.
sealed record DetailsColumn(string Id, string Label, double Star, double Min, string? Sort);

sealed partial class FylrWindow
{
    static readonly DetailsColumn[] DetailsColumnCatalog =
    [
        new("Name", "Name", 3, 120, "Name"),
        new("Modified", "Date modified", 1.24, 62, "Modified"),
        new("Type", "Type", .85, 48, "Type"),
        new("Size", "Size", .68, 42, "Size"),
        new("Created", "Date created", 1.24, 62, null),
        new("Accessed", "Date accessed", 1.24, 62, null),
        new("Extension", "File extension", .6, 40, null),
        new("Attributes", "Attributes", .55, 40, null),
        new("Folder", "Folder path", 2, 80, null),
        new("Tags", "Tags", 1, 48, null),
    ];
    static readonly string[] DefaultDetailsColumns = ["Name", "Modified", "Type", "Size"];
    // Columns offered straight from the header menu, as Explorer does; the rest are under "More…".
    static readonly string[] QuickDetailsColumns = ["Modified", "Type", "Size", "Created", "Tags"];

    string[]? transientDetailsColumns;
    double[]? transientDetailsWidths;
    string[] activeDetailsColumns = DefaultDetailsColumns;
    double[]? activeDetailsWidths;
    readonly List<Grid> detailsRowGrids = [];
    readonly List<Grid> detailsHeaderGrids = [];

    static DetailsColumn DetailsColumnById(string id) => DetailsColumnCatalog.First(column => column.Id == id);

    static string[] NormalizeDetailsColumns(IEnumerable<string>? ids)
    {
        var list = (ids ?? []).Where(id => DetailsColumnCatalog.Any(column => column.Id == id)).Distinct().ToList();
        if (!list.Contains("Name")) list.Insert(0, "Name");
        return list.Count > 1 ? [.. list] : DefaultDetailsColumns;
    }

    string[] DetailsColumnIds => NormalizeDetailsColumns(ExplorerFolderKey(Location) == null
        ? transientDetailsColumns : CurrentExplorerView.Columns ?? DefaultDetailsColumns);

    double[]? CurrentDetailsWidths
    {
        get
        {
            var ids = DetailsColumnIds;
            var widths = ExplorerFolderKey(Location) == null ? transientDetailsWidths : CurrentExplorerView.Widths;
            return widths is { } saved && saved.Length == ids.Length && saved.All(double.IsFinite) ? saved : null;
        }
    }

    // Fixed widths switch the listing to horizontal scrolling, as fitted columns always did.
    double[]? fittedDetailsWidths => CurrentDetailsWidths;

    void SetDetailsColumns(string[] ids, double[]? widths, bool render = true)
    {
        ids = NormalizeDetailsColumns(ids);
        if (widths != null && widths.Length != ids.Length) widths = null;
        Action refresh = render ? () => RenderContent(keepCount: true) : () => { };
        if (ExplorerFolderKey(Location) != null)
            ApplyExplorerFolderSettings(profile => profile with { Columns = ids, Widths = widths }, () => { }, refresh);
        else
        {
            transientDetailsColumns = ids;
            transientDetailsWidths = widths;
            refresh();
        }
    }

    void ResetDetailsGrids()
    {
        detailsRowGrids.Clear();
        detailsHeaderGrids.Clear();
    }

    void ApplyDetailsDefinitions(Grid grid, string[] ids, double[]? widths)
    {
        grid.ColumnDefinitions.Clear();
        for (var index = 0; index < ids.Length; index++)
        {
            var column = DetailsColumnById(ids[index]);
            grid.ColumnDefinitions.Add(widths != null
                ? new ColumnDefinition { Width = new GridLength(widths[index]) }
                : new ColumnDefinition { Width = new GridLength(column.Star, GridUnitType.Star), MinWidth = column.Min });
        }
    }

    Border DetailsHeading()
    {
        activeDetailsColumns = DetailsColumnIds;
        activeDetailsWidths = CurrentDetailsWidths;
        var ids = activeDetailsColumns;
        var grid = new Grid();
        ApplyDetailsDefinitions(grid, ids, activeDetailsWidths);
        for (var index = 0; index < ids.Length; index++) At(grid, DetailsHeaderCell(DetailsColumnById(ids[index]), index, grid), 0, index);
        detailsHeaderGrids.Add(grid);
        grid.Margin = new Thickness(12, 0, 12, 3);
        var heading = Pill(grid, Surface, 7, Box(4, 7), Edge);
        heading.ContextMenu = DetailsHeaderMenu();
        return heading;
    }

    FrameworkElement DetailsHeaderCell(DetailsColumn column, int index, Grid header)
    {
        var arrow = column.Sort != null && CurrentExplorerView.Sort == column.Sort ? (FileSortDescending ? "  ▾" : "  ▴") : "";
        var label = Text(column.Label + arrow, 11.5, Violet, FontWeights.SemiBold);
        label.Margin = new Thickness(0, 1, 8, 1);
        var edge = new Thumb
        {
            Width = 7, Cursor = Cursors.SizeWE, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, -4, 0),
            Template = DetailsEdgeTemplate, ToolTip = "Drag to resize · double-click to fit"
        };
        var body = new Grid();
        body.Children.Add(label);
        body.Children.Add(edge);
        var cell = new Border { Background = Clear, Child = body, CornerRadius = new CornerRadius(4), Padding = new Thickness(2, 0, 0, 0) };
        cell.ToolTip = column.Sort == null ? column.Label : $"Sort by {column.Label.ToLower(CultureInfo.CurrentCulture)}";
        System.Windows.Automation.AutomationProperties.SetName(cell, column.Label);
        cell.MouseEnter += (_, _) => cell.SetResourceReference(Border.BackgroundProperty, "FylrItemHover");
        cell.MouseLeave += (_, _) => cell.Background = Clear;

        double[]? dragWidths = null;
        edge.DragStarted += (_, _) => dragWidths = activeDetailsWidths?.ToArray() ?? MeasuredDetailsWidths(header);
        edge.DragDelta += (_, args) =>
        {
            if (dragWidths == null) return;
            dragWidths[index] = Math.Max(column.Min, dragWidths[index] + args.HorizontalChange);
            ShowDetailsWidths(dragWidths);
        };
        edge.DragCompleted += (_, _) =>
        {
            if (dragWidths == null) return;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            SetDetailsColumns(activeDetailsColumns, dragWidths, render: false);
            dragWidths = null;
        };
        edge.MouseDoubleClick += (_, args) =>
        {
            args.Handled = true;
            var widths = activeDetailsWidths?.ToArray() ?? MeasuredDetailsWidths(header);
            widths[index] = FitDetailsColumn(column.Id);
            SetDetailsColumns(activeDetailsColumns, widths);
        };

        // A click sorts; dragging the heading sideways moves the column.
        Point? pressed = null;
        var moving = false;
        var shift = new TranslateTransform();
        cell.RenderTransform = shift;
        cell.MouseLeftButtonDown += (_, args) =>
        {
            pressed = args.GetPosition(header);
            moving = false;
            cell.CaptureMouse();
            args.Handled = true;
        };
        cell.MouseMove += (_, args) =>
        {
            if (pressed is not { } start || !cell.IsMouseCaptured) return;
            var offset = args.GetPosition(header).X - start.X;
            if (!moving && Math.Abs(offset) < SystemParameters.MinimumHorizontalDragDistance * 2) return;
            moving = true;
            Panel.SetZIndex(cell, 10);
            cell.Opacity = .72;
            shift.X = offset;
        };
        cell.MouseLeftButtonUp += (_, args) =>
        {
            if (pressed == null) return;
            pressed = null;
            cell.ReleaseMouseCapture();
            Panel.SetZIndex(cell, 0);
            cell.Opacity = 1;
            shift.X = 0;
            args.Handled = true;
            if (!moving)
            {
                if (column.Sort is { } sort)
                    SetSort(sort, CurrentExplorerView.Sort == sort ? !FileSortDescending : null, () => RenderContent(keepCount: true));
                return;
            }
            var target = DetailsColumnAt(header, args.GetPosition(header).X);
            if (target == index) return;
            var ids = activeDetailsColumns.ToList();
            var widths = activeDetailsWidths?.ToList();
            ids.RemoveAt(index);
            ids.Insert(target, column.Id);
            if (widths != null)
            {
                var width = widths[index];
                widths.RemoveAt(index);
                widths.Insert(target, width);
            }
            SetDetailsColumns([.. ids], widths?.ToArray());
        };
        cell.LostMouseCapture += (_, _) =>
        {
            if (pressed == null) return;
            pressed = null;
            Panel.SetZIndex(cell, 0);
            cell.Opacity = 1;
            shift.X = 0;
        };
        return cell;
    }

    static readonly ControlTemplate DetailsEdgeTemplate = CreateDetailsEdgeTemplate();

    static ControlTemplate CreateDetailsEdgeTemplate()
    {
        var surface = new FrameworkElementFactory(typeof(Border));
        surface.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var line = new FrameworkElementFactory(typeof(Border));
        line.SetValue(FrameworkElement.WidthProperty, 1.0);
        line.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        line.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 0, 2));
        line.SetValue(UIElement.OpacityProperty, .45);
        line.SetResourceReference(Border.BackgroundProperty, "FylrPanelEdge");
        surface.AppendChild(line);
        var template = new ControlTemplate(typeof(Thumb)) { VisualTree = surface };
        template.Seal();
        return template;
    }

    static double[] MeasuredDetailsWidths(Grid header) =>
        header.ColumnDefinitions.Select(definition => Math.Max(definition.MinWidth, Math.Round(definition.ActualWidth))).ToArray();

    static int DetailsColumnAt(Grid header, double x)
    {
        double left = 0;
        for (var index = 0; index < header.ColumnDefinitions.Count; index++)
        {
            var width = header.ColumnDefinitions[index].ActualWidth;
            if (x < left + width / 2) return index;
            left += width;
        }
        return header.ColumnDefinitions.Count - 1;
    }

    void ShowDetailsWidths(double[] widths)
    {
        activeDetailsWidths = widths;
        detailsRowGrids.RemoveAll(grid => !grid.IsLoaded && grid.Parent == null);
        foreach (var grid in detailsHeaderGrids.Concat(detailsRowGrids))
            for (var index = 0; index < Math.Min(widths.Length, grid.ColumnDefinitions.Count); index++)
            {
                grid.ColumnDefinitions[index].MinWidth = 0;
                grid.ColumnDefinitions[index].Width = new GridLength(widths[index]);
            }
    }

    ContextMenu DetailsHeaderMenu()
    {
        var menu = AcrylicMenu();
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            var ids = activeDetailsColumns;
            var name = CheckedMenu("Name", true, () => { });
            name.IsEnabled = false;
            menu.Items.Add(name);
            foreach (var id in QuickDetailsColumns.Concat(ids.Where(id => id != "Name" && !QuickDetailsColumns.Contains(id))).Distinct())
            {
                var column = DetailsColumnById(id);
                menu.Items.Add(CheckedMenu(column.Label, ids.Contains(id), () => ToggleDetailsColumn(id)));
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuAction("Size all columns to fit", () => FitDetailsColumns(), "Ctrl+Num +"));
            var reset = MenuAction("Reset columns", () => SetDetailsColumns(DefaultDetailsColumns, null));
            reset.IsEnabled = !ids.SequenceEqual(DefaultDetailsColumns) || activeDetailsWidths != null;
            menu.Items.Add(reset);
            menu.Items.Add(MenuAction("More…", ChooseDetailsColumns, null, ""));
        };
        return menu;
    }

    void ToggleDetailsColumn(string id)
    {
        var ids = activeDetailsColumns.ToList();
        var widths = activeDetailsWidths?.ToList();
        var at = ids.IndexOf(id);
        if (at >= 0)
        {
            ids.RemoveAt(at);
            widths?.RemoveAt(at);
        }
        else
        {
            ids.Add(id);
            widths?.Add(Math.Max(DetailsColumnById(id).Min, 110));
        }
        SetDetailsColumns([.. ids], widths?.ToArray());
    }

    // "More…": every column with a check box, in display order, with Move up / Move down, like Explorer's Choose Details.
    void ChooseDetailsColumns()
    {
        var order = activeDetailsColumns.Concat(DetailsColumnCatalog.Select(column => column.Id).Where(id => !activeDetailsColumns.Contains(id))).ToList();
        var chosen = new HashSet<string>(activeDetailsColumns);
        var list = new ListBox { Height = 250, Background = Clear, BorderThickness = new Thickness(0) };
        void Fill(string? select = null)
        {
            list.Items.Clear();
            foreach (var id in order)
            {
                var box = new CheckBox { Content = DetailsColumnById(id).Label, IsChecked = chosen.Contains(id), IsEnabled = id != "Name", Tag = id, Foreground = Ink };
                box.Click += (_, _) => { if (box.IsChecked == true) chosen.Add(id); else chosen.Remove(id); };
                list.Items.Add(box);
                if (id == select) list.SelectedItem = box;
            }
        }
        Fill();
        void Move(int step)
        {
            if (list.SelectedItem is not CheckBox { Tag: string id }) return;
            var at = order.IndexOf(id);
            var to = Math.Clamp(at + step, 0, order.Count - 1);
            if (to == at) return;
            order.RemoveAt(at);
            order.Insert(to, id);
            Fill(id);
        }
        var buttons = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
        var up = Capsule("", "Move up", () => Move(-1));
        var down = Capsule("", "Move down", () => Move(1));
        up.Margin = down.Margin = new Thickness(0, 0, 0, 8);
        buttons.Children.Add(up);
        buttons.Children.Add(down);
        var body = new DockPanel();
        var intro = Text("Select the details to show for the items in this folder.", 12.5, Muted);
        intro.TextWrapping = TextWrapping.Wrap;
        intro.Margin = new Thickness(0, 0, 0, 10);
        Put(body, intro, Dock.Top);
        Put(body, buttons, Dock.Right);
        Put(body, list);
        if (ActionDialog("Choose details", body, "OK", "").ShowDialog() != true) return;
        var ids = order.Where(chosen.Contains).ToArray();
        var widths = activeDetailsWidths == null ? null : ids.Select(id =>
        {
            var at = Array.IndexOf(activeDetailsColumns, id);
            return at >= 0 ? activeDetailsWidths[at] : Math.Max(DetailsColumnById(id).Min, 110);
        }).ToArray();
        SetDetailsColumns(ids, widths);
    }

    // One row of the Details view, laid out with the same columns as the header.
    Grid DetailsRow(FileEntry entry, UIElement name, UIElement bytes)
    {
        var ids = activeDetailsColumns;
        var row = new Grid();
        ApplyDetailsDefinitions(row, ids, activeDetailsWidths);
        bool NeedsInfo(string id) => id is "Created" or "Accessed" or "Attributes";
        var pending = new List<(TextBlock Text, string Id)>();
        for (var index = 0; index < ids.Length; index++)
        {
            var id = ids[index];
            UIElement cell = id switch
            {
                "Name" => name,
                "Size" => bytes,
                "Modified" => Text(entry.Modified == DateTime.MinValue ? "" : entry.Modified.ToString("g"), 11.5, Muted),
                "Type" => Text(entry.Kind, 11.5, Muted),
                "Extension" => Text(entry.Folder ? "" : Path.GetExtension(entry.Path), 11.5, Muted),
                "Folder" => Text(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(entry.Path)) ?? "", 11.5, Muted),
                "Tags" => Text(prefs.Tags.GetValueOrDefault(entry.Path, ""), 11.5, Muted),
                _ => Text("", 11.5, Muted)
            };
            if (NeedsInfo(id)) pending.Add(((TextBlock)cell, id));
            At(row, cell, 0, index);
        }
        if (pending.Count > 0)
            _ = Task.Run(() =>
            {
                try
                {
                    FileSystemInfo info = entry.Folder ? new DirectoryInfo(entry.Path) : new FileInfo(entry.Path);
                    info.Refresh();
                    return info.Exists ? info : null;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
            }).ContinueWith(task =>
            {
                if (task.Result is not { } read) return;
                foreach (var (text, id) in pending)
                    text.Text = id switch
                    {
                        "Created" => read.CreationTime.ToString("g"),
                        "Accessed" => read.LastAccessTime.ToString("g"),
                        _ => AttributeLetters(read.Attributes)
                    };
            }, TaskScheduler.FromCurrentSynchronizationContext());
        detailsRowGrids.Add(row);
        return row;
    }

    static string AttributeLetters(FileAttributes attributes)
    {
        var letters = "";
        if (attributes.HasFlag(FileAttributes.ReadOnly)) letters += "R";
        if (attributes.HasFlag(FileAttributes.Hidden)) letters += "H";
        if (attributes.HasFlag(FileAttributes.System)) letters += "S";
        if (attributes.HasFlag(FileAttributes.Archive)) letters += "A";
        if (attributes.HasFlag(FileAttributes.Compressed)) letters += "C";
        if (attributes.HasFlag(FileAttributes.Encrypted)) letters += "E";
        if (attributes.HasFlag(FileAttributes.Offline)) letters += "O";
        return letters;
    }

    // Width that fits the widest value of one column among the listed items (dates and attributes use a sample).
    double FitDetailsColumn(string id)
    {
        var probe = Text("", 11.5, Muted);
        var column = DetailsColumnById(id);
        double Measure(string value, double padding)
        {
            probe.Text = value;
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return Math.Ceiling(probe.DesiredSize.Width) + padding;
        }
        var width = Measure(column.Label + "  ▾", 18);
        var sampleDate = new DateTime(2026, 12, 30, 23, 59, 0).ToString("g", CultureInfo.CurrentCulture);
        var kinds = new HashSet<string>();
        foreach (var entry in visible.Take(5000))
        {
            width = Math.Max(width, id switch
            {
                "Name" => Measure(DisplayFileName(entry), 58),
                "Modified" when entry.Modified != DateTime.MinValue => Measure(entry.Modified.ToString("g", CultureInfo.CurrentCulture), 12),
                "Type" when kinds.Add(entry.Kind) => Measure(entry.Kind, 12),
                "Size" when !entry.Folder => Measure(SizeText(entry.Bytes), 12),
                "Extension" when !entry.Folder => Measure(Path.GetExtension(entry.Path), 12),
                "Folder" => Measure(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(entry.Path)) ?? "", 12),
                "Tags" => Measure(prefs.Tags.GetValueOrDefault(entry.Path, ""), 12),
                _ => 0
            });
        }
        if (id is "Created" or "Accessed") width = Math.Max(width, Measure(sampleDate, 12));
        if (id == "Attributes") width = Math.Max(width, Measure("RHSA", 12));
        return Math.Max(column.Min, width);
    }
}
