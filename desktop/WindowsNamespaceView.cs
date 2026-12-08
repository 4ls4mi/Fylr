using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    const string RecycleBinFolder = "shell:RecycleBinFolder", NetworkPlacesFolder = "shell:NetworkPlacesFolder";
    const int NamespaceTilePageSize = 150;
    static readonly StringComparer NamespaceTextOrder = StringComparer.CurrentCultureIgnoreCase;
    Action? repaintWindowsItemList;
    NamespaceListBox? activeWindowsItemList;

    bool SelectAllRecycleBinItems()
    {
        if (activeWindowsItemList is not { IsLoaded: true, IsVisible: true, SelectEveryRow: { } select }) return false;
        select();
        return true;
    }

    static bool IsRecycleBinFolder(string path) => path.Equals(RecycleBinFolder, StringComparison.OrdinalIgnoreCase) ||
        path.Equals("shell:::{645FF040-5081-101B-9F08-00AA002F954E}", StringComparison.OrdinalIgnoreCase);

    static bool IsWindowsNetworkFolder(string path) => path.Equals(NetworkPlacesFolder, StringComparison.OrdinalIgnoreCase) ||
        path.Equals("shell:::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", StringComparison.OrdinalIgnoreCase);

    static string NamespaceLocationKey(string path) => IsRecycleBinFolder(path) ? RecycleBinFolder :
        IsWindowsNetworkFolder(path) ? NetworkPlacesFolder : path.ToUpperInvariant();

    bool SupportsWindowsItemViews(string path) => ControlPanelAppletAt(Location) == null &&
        !ControlPanelView.Handles(path) && OpenedArchive(Location) == null;

    string WindowsItemView(string path) => prefs.Layouts.TryGetValue("namespace:" + NamespaceLocationKey(path), out var value) &&
        Views.Contains(value) ? value : "Details";

    void SetWindowsItemView(string path, string value)
    {
        if (!Views.Contains(value) || WindowsItemView(path) == value) return;
        prefs.Layouts["namespace:" + NamespaceLocationKey(path)] = value;
        Save();
        repaintWindowsItemList?.Invoke();
    }

    bool WindowsItemSystemIcons(string path) =>
        prefs.Layouts.TryGetValue("namespace-icons:" + NamespaceLocationKey(path), out var value)
            ? value == "Windows" : FollowsWindowsAppearance;

    string? WindowsLocationArtKey(string destination)
    {
        var path = WindowsLocationPath(destination);
        if (path == null) return null;
        return ControlPanelAppletAt(destination) is { } applet ? AppletLocation(applet.Canonical) :
            WindowsLocationPrefix + NamespaceLocationKey(path);
    }

    static string NamespaceItemArtKey(string path, WindowsNamespaceItem item)
    {
        var type = item.IsFolder ? "folders" : Path.GetExtension(item.Name).ToUpperInvariant();
        var identity = IsWindowsNetworkFolder(path) || IsUncComputer(path) ? item.Name.ToUpperInvariant() : type;
        return "namespace-item:" + NamespaceLocationKey(path) + ":" + identity;
    }

    IEnumerable<MenuItem> NamespaceItemIconMenu(string path, WindowsNamespaceItem item)
    {
        var key = NamespaceItemArtKey(path, item);
        var name = IsWindowsNetworkFolder(path) || IsUncComputer(path) ? "Change item icon…" : "Change icon for this item type…";
        yield return MenuAction(name, () => { ChangeIcon(key); repaintWindowsItemList?.Invoke(); }, null, "\uE790");
        var reset = MenuAction("Restore default item icon", () =>
        {
            if (!prefs.Icons.Remove(key)) return;
            Save();
            repaintWindowsItemList?.Invoke();
        }, null, "\uE777");
        reset.IsEnabled = prefs.Icons.ContainsKey(key);
        yield return reset;
    }

    IEnumerable<MenuItem> WindowsItemViewMenu(string path)
    {
        foreach (var mode in Views)
            yield return CheckedMenu(mode, WindowsItemView(path) == mode, () => SetWindowsItemView(path, mode));
        var icons = MenuEntry("Item icons");
        icons.Items.Add(CheckedMenu("Fylr artwork", !WindowsItemSystemIcons(path), () => SetIcons("Fylr")));
        icons.Items.Add(CheckedMenu("Windows icons", WindowsItemSystemIcons(path), () => SetIcons("Windows")));
        yield return icons;
        var key = WindowsLocationArtKey(Location);
        if (key != null)
        {
            yield return MenuAction("Change location icon…", () => ChangeIcon(key), null, "\uE790");
            var reset = MenuAction("Restore default location icon", () =>
            {
                if (!prefs.Icons.Remove(key)) return;
                Save();
                ApplyToBrowsers(window => window.RenderAll());
            }, null, "\uE777");
            reset.IsEnabled = prefs.Icons.ContainsKey(key);
            yield return reset;
        }

        void SetIcons(string mode)
        {
            prefs.Layouts["namespace-icons:" + NamespaceLocationKey(path)] = mode;
            Save();
            repaintWindowsItemList?.Invoke();
        }
    }

    sealed record NamespaceRow(WindowsNamespaceItem Item, string Glyph, string Detail);
    sealed record NamespaceColumn(string Label, double Weight, Func<NamespaceRow, string> Format, Func<NamespaceRow, IComparable?> Sort);

    FrameworkElement WindowsItemList(string path, WindowsNamespaceResult? result,
        List<(string Name, string Status, string Device)>? details = null)
    {
        repaintWindowsItemList = null;
        activeWindowsItemList = null;
        var recycle = IsRecycleBinFolder(path);
        var view = new DockPanel { Margin = new Thickness(14, 3, 14, 10) };
        AutomationProperties.SetAutomationId(view, "FylrWindowsItemsPane");
        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var open = Capsule("\uE8E5", "Open", () => { });
        var actions = Capsule("\uE712", "Actions", () => { });
        var refresh = Capsule("\uE72C", "Refresh", () => Refresh());
        foreach (var button in new[] { open, refresh, actions }) tools.Children.Add(button);
        if (recycle)
        {
            var empty = Capsule("\uE74D", "Empty Recycle Bin", EmptyRecycleBin);
            empty.IsEnabled = result is { Success: true } && result.Items.Count > 0;
            tools.Children.Add(empty);
        }
        Put(view, tools, Dock.Top);
        if (result?.Success != true || result.Items.Count == 0)
        {
            open.IsEnabled = result?.Success != true && !IsWindowsLibrary(path);
            if (open.IsEnabled)
            {
                open.Content = Inline("\uE8A7", "Open in Windows");
                AutomationProperties.SetName(open, "Open in Windows");
                open.Click += (_, _) => OpenWindowsItem(path, null);
            }
            actions.IsEnabled = result?.Success == true || !IsWindowsLibrary(path);
            actions.Click += (_, _) => ShowWindowsItemMenu(actions, path, null);
            var message = result?.Success != true ? "Windows could not load the items here." :
                recycle ? "The Recycle Bin is empty." : "No items are available here.";
            Put(view, Text(message, 13, Muted));
            return view;
        }
        var rows = CreateNamespaceRows(path, result.Items, details);
        var columns = WindowsItemColumns(path);
        var sortColumn = recycle ? 2 : 0;
        var descending = recycle;
        var heading = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Put(view, heading, Dock.Top);
        var paging = new WrapPanel();
        var counter = Text("", 11, Muted);
        var more = Capsule("\uE710", "Show more", () => { });
        paging.Children.Add(counter);
        paging.Children.Add(more);
        Put(view, paging, Dock.Bottom);
        NamespaceListBox? list = null;
        var offscreenSelection = new HashSet<NamespaceRow>();
        NamespaceRow[] displayed = [];
        var shown = NamespaceTilePageSize;
        var mode = WindowsItemView(path);
        more.Click += (_, _) => { shown += NamespaceTilePageSize; UpdateRows(); };
        open.Click += (_, _) => OpenSelected();
        actions.Click += (_, _) => ShowWindowsItemMenu(actions, path, (list?.SelectedItem as NamespaceRow)?.Item, SelectedItems());
        repaintWindowsItemList = Redraw;
        Redraw();
        return view;

        NamespaceRow[] SelectedRows() => list?.SelectedItems.Cast<NamespaceRow>().Concat(offscreenSelection).ToArray() ?? [];

        IReadOnlyList<WindowsNamespaceItem>? SelectedItems() =>
            recycle ? SelectedRows().Select(row => row.Item).ToArray() : null;

        void SelectEveryRow()
        {
            list?.EndMarquee();
            offscreenSelection = rows.Except(displayed).ToHashSet();
            list?.SelectAll();
            UpdateStatus();
        }

        void ClearOffscreenSelection()
        {
            if (offscreenSelection.Count == 0) return;
            offscreenSelection.Clear();
            UpdateStatus();
        }

        void UpdateStatus()
        {
            open.IsEnabled = list?.SelectedItem != null;
            var selectionCount = (list?.SelectedItems.Count ?? 0) + offscreenSelection.Count;
            var count = displayed.Length == rows.Length ? $"{rows.Length:N0} items" : $"{displayed.Length:N0} of {rows.Length:N0} items";
            counter.Text = recycle && selectionCount > 0 ? $"{count} · {selectionCount:N0} selected" : count;
        }

        void OpenSelected(NamespaceRow? selected = null)
        {
            selected ??= list?.SelectedItem as NamespaceRow;
            if (selected != null) OpenWindowsItem(path, selected.Item);
        }

        void Redraw()
        {
            var selected = SelectedRows();
            var focus = list?.IsKeyboardFocusWithin == true;
            if (list != null)
            {
                list.EndMarquee();
                view.Children.Remove(list);
            }
            mode = WindowsItemView(path);
            list = new NamespaceListBox(row => BuildNamespaceTile(path, mode, row, columns), recycle)
            {
                SelectEveryRow = recycle ? SelectEveryRow : null,
                ClearOffscreenSelection = ClearOffscreenSelection
            };
            list.Configure(mode);
            activeWindowsItemList = list;
            AutomationProperties.SetAutomationId(list, "FylrWindowsItemsList");
            AutomationProperties.SetName(list, LabelFor(Location) + " items");
            list.SelectionChanged += (_, _) => UpdateStatus();
            list.MouseDoubleClick += (_, args) =>
            {
                if (args.OriginalSource is DependencyObject target && list.RowAt(target) is { } row)
                    OpenSelected(row);
            };
            list.KeyDown += (_, args) =>
            {
                if (!list.IsKeyboardFocusWithin) return;
                var focused = Keyboard.FocusedElement as DependencyObject;
                var focusRow = list.RowAt(focused);
                if (args.Key == Key.Enter) { OpenSelected(focusRow); args.Handled = true; }
                else if (recycle && args.Key == Key.Delete && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
                {
                    if (SelectedItems() is { Count: > 0 } items) DeleteRecycleBinItems(items);
                    args.Handled = true;
                }
                else if (args.Key == Key.Apps || args.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)
                {
                    var target = focusRow != null && list.SelectedItems.Contains(focusRow) ? focusRow : list.SelectedItem as NamespaceRow;
                    ShowWindowsItemMenu(list, path, target?.Item, SelectedItems());
                    args.Handled = true;
                }
            };
            list.PreviewMouseRightButtonDown += (_, args) =>
            {
                if (list.RowAt(args.OriginalSource as DependencyObject) is { } row && !list.SelectedItems.Contains(row))
                    ClearOffscreenSelection();
            };
            list.PreviewMouseRightButtonUp += (_, args) =>
            {
                var container = args.OriginalSource is DependencyObject target ? ItemsControl.ContainerFromElement(list, target) as ListBoxItem : null;
                var row = list.RowAt(container);
                if (row != null && !list.SelectedItems.Contains(row))
                {
                    ClearOffscreenSelection();
                    list.SelectRows([row]);
                }
                ShowWindowsItemMenu((FrameworkElement?)container ?? list, path, row?.Item, row != null ? SelectedItems() : null);
                args.Handled = true;
            };
            Put(view, list);
            UpdateRows(selected);
            if (focus) list.Focus();
        }

        void UpdateRows(NamespaceRow[]? keep = null)
        {
            if (list == null) return;
            list.EndMarquee();
            keep ??= SelectedRows();
            var retained = keep.ToHashSet();
            var key = columns[sortColumn].Sort;
            var ordered = (descending ? rows.OrderByDescending(key, NamespaceColumnOrder.Instance) : rows.OrderBy(key, NamespaceColumnOrder.Instance))
                .ThenBy(row => row.Item.Name, NamespaceTextOrder).ToArray();
            var rowMode = NamespaceRowMode(mode);
            if (!rowMode && !recycle && keep.FirstOrDefault() is { } previous &&
                Array.IndexOf(ordered, previous) is var selectedIndex && selectedIndex >= shown)
                shown = (selectedIndex / NamespaceTilePageSize + 1) * NamespaceTilePageSize;
            displayed = rowMode ? ordered : ordered.Take(shown).ToArray();
            var visibleSelection = displayed.Where(retained.Contains).ToArray();
            retained.ExceptWith(visibleSelection);
            offscreenSelection = retained;
            list.ItemsSource = displayed;
            list.SelectRows(visibleSelection);
            UpdateStatus();
            more.Visibility = displayed.Length < rows.Length ? Visibility.Visible : Visibility.Collapsed;
            heading.Content = null;
            if (mode != "Details") return;
            var header = NamespaceGrid(columns);
            header.Margin = new Thickness(7, 0, 17, 3);
            for (var index = 0; index < columns.Length; index++)
            {
                var current = index;
                var button = ButtonFor(Text(columns[index].Label + (sortColumn == index ? (descending ? " ↓" : " ↑") : ""), 11, Muted), () =>
                {
                    descending = sortColumn == current && !descending;
                    sortColumn = current;
                    UpdateRows();
                }, "Sort by " + columns[index].Label);
                button.Padding = Box(3, 1);
                button.MinHeight = 24;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                At(header, button, 0, index);
            }
            heading.Content = header;
        }
    }

    static bool NamespaceRowMode(string mode) => mode is "Details" or "List" or "Content";

    static NamespaceRow[] CreateNamespaceRows(string path, IReadOnlyList<WindowsNamespaceItem> items,
        List<(string Name, string Status, string Device)>? details)
    {
        static string Plain(string name) => name.Replace("\u200E", "").Replace("\u200F", "").Trim();
        return items.Select(item =>
        {
            var info = details?.Find(entry => Plain(entry.Name).Equals(Plain(item.Name), StringComparison.OrdinalIgnoreCase));
            if (info is { Name.Length: > 0 } adapter)
                return new NamespaceRow(item, ConnectionGlyph(item.Name, adapter.Device),
                    string.Join(" · ", new[] { adapter.Status, adapter.Device }.Where(part => part.Length > 0)));
            var glyph = IsWindowsNetworkFolder(path) ? "\uE968" : IsUncComputer(path) ? "\uE8B7" :
                item.IsFolder ? "\uE8B7" : "\uE7C3";
            return new NamespaceRow(item, glyph, item.Details?.OriginalLocation ?? item.FileSystemPath ?? "");
        }).ToArray();
    }

    static NamespaceColumn[] WindowsItemColumns(string path)
    {
        NamespaceColumn name = new("Name", 2, row => row.Item.Name, row => row.Item.Name);
        return IsRecycleBinFolder(path)
            ? [name, new("Original location", 2, row => row.Item.Details?.OriginalLocation ?? "", row => row.Item.Details?.OriginalLocation),
                new("Date deleted", 1.25, row => row.Item.Details?.DeletedAt?.ToString("g") ?? "", row => row.Item.Details?.DeletedAt),
                new("Type", 1, row => row.Item.Details?.Type ?? NamespaceFileType(row.Item), row => row.Item.Details?.Type ?? NamespaceFileType(row.Item)),
                new("Size", .7, row => row.Item.Details?.Bytes is { } bytes ? SizeText(bytes) : "", row => row.Item.Details?.Bytes)]
            : [name, new(path == NetworkConnectionsFolder ? "Status and device" : "Location", 2, row => row.Detail, row => row.Detail),
                new("Type", 1, row => NamespaceFileType(row.Item), row => NamespaceFileType(row.Item))];
    }

    static string NamespaceFileType(WindowsNamespaceItem item) => item.IsFolder ? "Folder" :
        Path.GetExtension(item.Name) is { Length: > 1 } extension ? extension[1..].ToUpperInvariant() + " file" : "Item";

    Border BuildNamespaceTile(string path, string mode, NamespaceRow row, NamespaceColumn[] columns)
    {
        var (iconSize, width, height) = mode switch
        {
            "Extra large icons" => (94d, 156d, 135d), "Large icons" => (62d, 128d, 100d),
            "Medium icons" => (42d, 116d, 79d), "Small icons" => (22d, 145d, 32d),
            "Tiles" => (34d, 220d, 56d), "Content" => (34d, double.NaN, 56d),
            _ => (19d, double.NaN, 29d)
        };
        var icon = NamespaceItemIcon(path, row, iconSize);
        var name = Text(row.Item.Name, 12, Ink);
        name.ToolTip = row.Item.Name;
        var line = Horizontal();
        icon.Margin = new Thickness(0, 0, 6, 0);
        Put(line, icon);
        FrameworkElement content = line;
        if (mode is "Extra large icons" or "Large icons" or "Medium icons")
        {
            name.TextAlignment = TextAlignment.Center;
            name.TextWrapping = TextWrapping.Wrap;
            name.MaxHeight = 35;
            icon.Margin = new Thickness(0, 2, 0, 4);
            line.Children.Clear();
            content = new StackPanel { Children = { icon, name }, VerticalAlignment = VerticalAlignment.Center };
        }
        else if (mode == "Details")
        {
            Put(line, name);
            var grid = NamespaceGrid(columns);
            At(grid, line, 0, 0);
            for (var index = 1; index < columns.Length; index++)
            {
                var value = columns[index].Format(row);
                var label = Text(value, 11.5, Muted);
                label.ToolTip = value;
                label.Margin = new Thickness(5, 0, 6, 0);
                At(grid, label, 0, index);
            }
            content = grid;
        }
        else if (mode is "Tiles" or "Content")
        {
            var info = row.Detail.Length == 0 ? NamespaceFileType(row.Item) : row.Detail;
            Put(line, new StackPanel { Children = { name, Text(info, 11, Muted) }, VerticalAlignment = VerticalAlignment.Center });
        }
        else Put(line, name);
        var card = Pill(content, Clear, 7, Box(6, 2), Clear);
        card.Width = width;
        card.MinHeight = height;
        card.Margin = new Thickness(0, 1, NamespaceRowMode(mode) ? 0 : 4, 1);
        UseItemAccent(card, icon, IconAccent.Brush(NavigationArtwork.ColorFor(row.Glyph)));
        return card;
    }

    FrameworkElement NamespaceItemIcon(string path, NamespaceRow row, double size)
    {
        var source = row.Item.FileSystemPath ?? row.Item.ParsingName;
        if (SystemParameters.HighContrast) return Glyph(row.Glyph, size * .85, SystemColors.WindowTextBrush);
        if (FindPresetIcon(NamespaceItemArtKey(path, row.Item), false, Math.Max(32, (int)size)) is { } custom)
            return new Image { Source = custom, Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        var typeTone = row.Item.IsFolder ? null : FileAccent(new(source, row.Item.Name, false, 0, DateTime.MinValue, NamespaceFileType(row.Item))) as SolidColorBrush;
        var artwork = row.Item.IsFolder && row.Glyph == "\uE8B7" ? NavigationArtwork.Place(row.Glyph, source, size, true, false) :
            NavigationArtwork.Command(row.Glyph, size, typeTone?.Color);
        if (WindowsItemSystemIcons(path))
        {
            artwork.Loaded += LoadIcon;
            async void LoadIcon(object sender, RoutedEventArgs args)
            {
                artwork.Loaded -= LoadIcon;
                await CompleteAuxiliaryArtwork(async () =>
                {
                    var pixels = Math.Clamp((int)Math.Ceiling(size * Native.SystemDpiScale), 16, 256);
                    var identity = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(row.Item.IdList));
                    var picture = await systemIcons.Get($"namespace-icon:{pixels}:{identity}:{source}", () => PreviewWork<ImageSource?>(() =>
                        Native.NamespaceIcon(row.Item.IdList, pixels) ?? (source.Length == 0 ? null : Native.SystemIcon(source, pixels))));
                    if (picture != null)
                        artwork.SetArtwork(picture, IconAccent.ForImage(picture, typeTone?.Color ?? NavigationArtwork.ColorFor(row.Glyph)));
                });
            }
        }
        return artwork;
    }

    static Grid NamespaceGrid(NamespaceColumn[] columns)
    {
        var grid = new Grid { ClipToBounds = true };
        foreach (var column in columns) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(column.Weight, GridUnitType.Star) });
        return grid;
    }

    sealed class NamespaceListBox(Func<NamespaceRow, Border> create, bool recycle) : MarqueeListBox
    {
        internal Action? SelectEveryRow { get; init; }
        internal Action? ClearOffscreenSelection { get; init; }
        protected override bool CanStartMarqueeOnItem => recycle;
        protected override void ReplaceOffscreenSelection() => ClearOffscreenSelection?.Invoke();

        internal void Configure(string mode)
        {
            var rows = NamespaceRowMode(mode);
            SelectionMode = recycle ? SelectionMode.Extended : SelectionMode.Single;
            Background = Clear;
            Foreground = Ink;
            BorderThickness = new Thickness(0);
            ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(rows ? typeof(VirtualizingStackPanel) : typeof(WrapPanel)));
            ScrollViewer.SetCanContentScroll(this, rows);
            ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(this, ScrollBarVisibility.Auto);
            VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
        }

        internal NamespaceRow? RowAt(DependencyObject? element) =>
            element != null && ItemsControl.ContainerFromElement(this, element) is ListBoxItem container
                ? ItemContainerGenerator.ItemFromContainer(container) as NamespaceRow : null;

        internal void SelectRows(NamespaceRow[] rows)
        {
            if (recycle) SetSelectedItems(rows);
            else SelectedItem = rows.FirstOrDefault();
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Handled || !recycle || !IsKeyboardFocusWithin) return;
            if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SelectEveryRow?.Invoke();
                e.Handled = true;
            }
            else if (Keyboard.Modifiers == ModifierKeys.None &&
                e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.PageUp or Key.PageDown or Key.Home or Key.End or Key.Space)
                ClearOffscreenSelection?.Invoke();
        }

        protected override DependencyObject GetContainerForItemOverride() => new PickerListItem { Template = PickerListBox.RowTemplate };

        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            var row = (NamespaceRow)item;
            ((PickerListItem)element).ShowTile(create(row));
            AutomationProperties.SetName(element, row.Item.Name);
        }
    }

    sealed class NamespaceColumnOrder : IComparer<IComparable?>
    {
        internal static readonly NamespaceColumnOrder Instance = new();
        public int Compare(IComparable? first, IComparable? second) => first is string a && second is string b ? NamespaceTextOrder.Compare(a, b) :
            first != null ? (second == null ? 1 : first.CompareTo(second)) : (second == null ? 0 : -1);
    }
}
