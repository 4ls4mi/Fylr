using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fylr;

sealed record FileEntry(string Path, string Name, bool Folder, long Bytes, DateTime Modified, string Kind);

sealed partial class FylrWindow
{
    const int PageSize = 160;
    readonly ConcurrentDictionary<string, Lazy<Task<long>>> sizes = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, Lazy<Task<ImageSource?>>> thumbnails = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, Lazy<Task<string>>> glimpses = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> collapsedGroups = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Threading.SemaphoreSlim previewWorkers = new(4);
    readonly System.Threading.SemaphoreSlim sizeWorkers = new(2);
    List<FileEntry> visible = [];
    int shown = PageSize;

    void RefreshDrives()
    {
        drives.Clear();
        drives.AddRange(DriveInfo.GetDrives());
    }

    static string DriveTitle(DriveInfo drive)
    {
        try
        {
            if (drive.IsReady && drive.VolumeLabel.Length > 0) return drive.VolumeLabel;
            return drive.DriveType switch { DriveType.Network => "Network drive", DriveType.Removable => "Removable drive", DriveType.CDRom => "Optical drive", _ => "Local Disk" };
        }
        catch (IOException) { return "Drive"; }
    }

    static string SizeText(long count)
    {
        double value = count;
        var units = new[] { "B", "KB", "MB", "GB", "TB", "PB" };
        var index = 0;
        while (value >= 1024 && index < units.Length - 1) { value /= 1024; index++; }
        return $"{value:0.#} {units[index]}";
    }

    static (long total, long free) Space(DriveInfo? drive)
    {
        try { return drive?.IsReady == true ? (drive.TotalSize, drive.AvailableFreeSpace) : (0, 0); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return (0, 0); }
    }

    FileEntry? ReadItem(string path)
    {
        try
        {
            var info = new FileInfo(path);
            var attrs = File.GetAttributes(path);
            var dir = attrs.HasFlag(FileAttributes.Directory);
            var name = LabelFor(path);
            var ext = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            return new(path, name, dir, dir ? 0 : info.Length, info.LastWriteTime,
                dir ? "Folder" : ext.Length == 0 ? "File" : ext + " file");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    List<FileEntry> ReadFolder(string path)
    {
        try
        {
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = prefs.Hidden ? 0 : FileAttributes.Hidden | FileAttributes.System };
            return Directory.EnumerateFileSystemEntries(path, "*", options).Select(ReadItem).OfType<FileEntry>().ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Notify(error.Message);
            return [];
        }
    }

    string ViewKey => Location == Home ? Home : "folders";
    string CurrentView => prefs.Layouts.GetValueOrDefault(ViewKey, Location == Home ? "Tiles" : "Details");

    void RenderContent(bool keepCount = false)
    {
        if (!keepCount) shown = PageSize;
        drawnItems.Clear();
        header.Children.Clear();
        scroll.Content = null;
        if (Location == Settings)
        {
            RenderHeading("Appearance", "Personalize your workspace", false);
            scroll.Content = SettingsPage();
            SetStatus("Appearance");
        }
        else if (Location == Home)
        {
            RenderHome();
            SetStatus($"{drives.Count} {(drives.Count == 1 ? "drive" : "drives")}  •  Home");
        }
        else
        {
            var subtitle = Location switch
            {
                Search => search.Text.Trim().Length > 0 ? "Matches for “" + search.Text.Trim() + "”" : "Search by filename or extension",
                Favorites => "Pinned files and folders",
                Recent => "Files and folders you opened",
                Tags => "Files organized by your tags",
                Network => "Open a shared folder or share an item on your local network",
                _ => Location
            };
            RenderHeading(Location == Search ? "Search results" : LabelFor(Location), subtitle, true);
            var body = PageBody();
            if (Location == Network)
            {
                body.Children.Add(NetworkPanel());
                SetStatus("Network");
            }
            else
            {
                var paths = Location switch
                {
                    Favorites => prefs.Favorites,
                    Recent => prefs.Recent,
                    Tags => prefs.Tags.Keys.ToList(),
                    Search => searchResults,
                    _ => null
                };
                visible = paths == null ? ReadFolder(Location) : paths.Select(ReadItem).OfType<FileEntry>().ToList();
                visible = prefs.Sort switch
                {
                    "Modified" => visible.OrderByDescending(e => e.Modified).ToList(),
                    "Size" => visible.OrderByDescending(e => e.Bytes).ToList(),
                    "Type" => visible.OrderBy(e => e.Kind).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                    _ when Location is Recent or Search => visible,
                    _ => visible.OrderByDescending(e => e.Folder).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList()
                };
                if (Location == Search && indexing)
                {
                    var note = Text($"Indexing drives · {IndexedCount:N0} paths ready", 12, Violet);
                    note.Margin = new Thickness(0, 0, 0, 13);
                    body.Children.Add(note);
                }
                if (Location == Tags)
                {
                    foreach (var group in visible.GroupBy(entry => prefs.Tags.GetValueOrDefault(entry.Path, "")))
                        AddFileGroup(body, group.Key, group.ToList());
                }
                else if (visible.Count == 0)
                    body.Children.Add(EmptyState(Location == Search ? "\uE721" : IconFor(Location), Location switch
                    {
                        Favorites => "Your favourites will appear here", Recent => "Your recently opened items will appear here",
                        Search when indexing => "Waiting for more indexed files", Search => "No matching files", _ => "This folder is empty"
                    }, Location switch
                    {
                        Favorites => "Right-click an item and choose Add to favourites.", Search => "Try another name or extension.",
                        Recent => "Items appear as you browse and open them.", _ => ""
                    }));
                else if (prefs.Group)
                {
                    foreach (var group in visible.Take(shown).GroupBy(e => e.Kind).OrderByDescending(g => g.Key == "Folder").ThenBy(g => g.Key))
                        AddFileGroup(body, group.Key, group.ToList());
                }
                else body.Children.Add(FileLayout(visible.Take(shown), CurrentView));
                if (visible.Count > shown)
                {
                    var more = ButtonFor($"Show {Math.Min(PageSize, visible.Count - shown)} more items", () => { shown += PageSize; RenderContent(true); });
                    more.HorizontalAlignment = HorizontalAlignment.Center;
                    more.Margin = new Thickness(0, 16, 0, 5);
                    body.Children.Add(more);
                }
                SetStatus($"{visible.Count:N0} {(visible.Count == 1 ? "item" : "items")}" + (Location == Search && indexing ? "  •  Indexing drives" : ""));
            }
            scroll.Content = body;
        }
        RefreshSelection();
    }

    StackPanel PageBody() => new() { Margin = new Thickness(30, 0, 30, 14) };

    void RenderHeading(string title, string subtitle, bool canChangeView, bool home = false)
    {
        var bar = Horizontal();
        bar.Margin = new Thickness(30, 20, 30, home ? 22 : 18);
        var commands = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (!Location.StartsWith('@'))
        {
            commands.Children.Add(Capsule("\uE710", "New", () => NewMenu(commands)));
            commands.Children.Add(Capsule("\uE77F", "Paste", () => Paste(Location)));
        }
        if (canChangeView)
        {
            var sort = Capsule("\uE8CB", "Sort", () => { });
            SetDropdown(sort, new[] { "Name", "Modified", "Size", "Type" }.Select(v => CheckedMenu(v, prefs.Sort == v, () => { prefs.Sort = v; Save(); RenderContent(); })).Append(
                CheckedMenu("Group by type", prefs.Group, () => { prefs.Group = !prefs.Group; Save(); RenderContent(); })));
            commands.Children.Add(sort);
            var view = Capsule("\uE80A", "View", () => { });
            SetDropdown(view, Views.Select(v => CheckedMenu(v, CurrentView == v, () => { prefs.Layouts[ViewKey] = v; Save(); RenderContent(); })));
            commands.Children.Add(view);
        }
        Put(bar, commands, Dock.Right);
        var labels = new StackPanel();
        var titleText = Text(title, home ? 38 : 32, Ink, FontWeights.SemiBold);
        labels.Children.Add(titleText);
        var note = Text(subtitle, 13, Muted);
        note.Margin = new Thickness(0, 4, 0, 0);
        labels.Children.Add(note);
        Put(bar, labels);
        header.Children.Add(bar);
    }

    Button Capsule(string glyph, string label, Action action)
    {
        var button = ButtonFor(Inline(glyph, label, Ink, 12), action, label);
        button.Background = BrushOf("#27233B");
        button.BorderBrush = BrushOf("#3A334E");
        button.Padding = Box(11, 7);
        button.Margin = new Thickness(7, 0, 0, 0);
        return button;
    }

    static MenuItem CheckedMenu(string label, bool on, Action action)
    {
        var menu = MenuAction(label, action);
        menu.IsCheckable = true;
        menu.IsChecked = on;
        return menu;
    }

    static void SetDropdown(Button button, IEnumerable<MenuItem> actions)
    {
        button.ContextMenu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, PlacementTarget = button };
        foreach (var action in actions) button.ContextMenu.Items.Add(action);
        button.Click += (_, _) => button.ContextMenu.IsOpen = true;
    }

    static DockPanel Section(string label, string detail = "")
    {
        var panel = Horizontal();
        panel.Margin = new Thickness(0, 0, 0, 11);
        if (detail.Length > 0) Put(panel, Text(detail, 11.5, Faint), Dock.Right);
        Put(panel, Text(label, 19, Ink, FontWeights.SemiBold));
        return panel;
    }

    void RenderHome()
    {
        RenderHeading("Home", "Your drives, folders, and recent files", true, true);
        var body = PageBody();
        body.Children.Add(Section("Drives & storage", $"{drives.Count} {(drives.Count == 1 ? "drive" : "drives")}"));
        if (drives.Count == 0) body.Children.Add(EmptyState("\uEDA2", "No drives are available", ""));
        else if (CurrentView == "Tiles")
        {
            var columns = new System.Windows.Controls.Primitives.UniformGrid { Columns = drives.Count == 1 ? 1 : drives.Count == 2 ? 2 : 3, HorizontalAlignment = drives.Count == 1 ? HorizontalAlignment.Left : HorizontalAlignment.Stretch };
            if (drives.Count == 1) columns.Width = 354;
            for (int i = 0; i < drives.Count; i++) columns.Children.Add(DriveCard(drives[i], i));
            body.Children.Add(columns);
        }
        else
        {
            body.Children.Add(FileLayout(drives.Select(d => ReadItem(d.Name) ?? new FileEntry(d.Name, LabelFor(d.Name), true, 0, DateTime.MinValue, "Drive")), CurrentView, true));
        }

        var favoritesSection = Section("Favourites");
        favoritesSection.Margin = new Thickness(0, 17, 0, 8);
        body.Children.Add(favoritesSection);
        var shortcuts = prefs.Favorites.Select(ReadItem).OfType<FileEntry>().ToList();
        if (prefs.Group && shortcuts.Count > 0)
        {
            foreach (var group in shortcuts.GroupBy(x => x.Kind)) AddFileGroup(body, "Favourites · " + group.Key, group.ToList());
        }
        else if (shortcuts.Count > 0) body.Children.Add(FileLayout(shortcuts, CurrentView));
        else body.Children.Add(HomeEmpty("\uE734", "Pin the items you use most", "Right-click a file or folder to add it to your favourites."));

        var recentsSection = Section("Recent activity");
        recentsSection.Margin = new Thickness(0, 17, 0, 8);
        body.Children.Add(recentsSection);
        var recents = prefs.Recent.Take(8).Select(ReadItem).OfType<FileEntry>().ToList();
        if (recents.Count == 0) body.Children.Add(HomeEmpty("\uE823", "No recent files", "Open a file or folder to see it here."));
        else if (prefs.Group)
        {
            foreach (var group in recents.GroupBy(x => x.Kind)) AddFileGroup(body, "Recent · " + group.Key, group.ToList());
        }
        else body.Children.Add(FileLayout(recents, CurrentView));

        var directoryTitle = Horizontal();
        Put(directoryTitle, Glyph(prefs.Directories ? "\uE70D" : "\uE76C", 13, Violet));
        var directoryLabel = Text("User directories", 13, Ink, FontWeights.SemiBold);
        directoryLabel.Margin = new Thickness(10, 0, 0, 0);
        Put(directoryTitle, Text("Desktop, Documents, Downloads and more", 11.5, Faint), Dock.Right);
        Put(directoryTitle, directoryLabel);
        var expand = ButtonFor(directoryTitle, () => { prefs.Directories = !prefs.Directories; Save(); RenderContent(); }, "Expand or collapse user directories");
        expand.Background = BrushOf("#222037");
        expand.BorderBrush = Edge;
        expand.Padding = Box(12, 10);
        expand.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        expand.Margin = new Thickness(0, 17, 0, 0);
        body.Children.Add(expand);
        if (prefs.Directories)
        {
            var folders = SpecialDirectories().Select(ReadItem).OfType<FileEntry>().ToList();
            var items = FileLayout(folders, CurrentView);
            items.Margin = new Thickness(0, 10, 0, 0);
            body.Children.Add(items);
        }
        scroll.Content = body;
    }

    static IEnumerable<string> SpecialDirectories()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Native.KnownFolder("374DE290-123F-4565-9164-39C4925E467B") ?? Path.Combine(user, "Downloads"), Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    Border DriveCard(DriveInfo drive, int index)
    {
        var accent = BrushOf(Accents[index % Accents.Length]);
        var panel = new StackPanel();
        var top = Horizontal();
        var icon = IconVisual(drive.Name, "\uEDA2", 23, accent);
        var iconPanel = Pill(icon, ColoredWash(accent, 30), 9);
        iconPanel.Width = 46;
        iconPanel.Height = 38;
        iconPanel.Margin = new Thickness(0, 0, 11, 0);
        Put(top, iconPanel);
        var open = IconButton("\uE72A", "Open " + drive.Name[..2], () => Navigate(drive.Name), accent);
        open.VerticalAlignment = VerticalAlignment.Center;
        Put(top, open, Dock.Right);
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(Text(DriveTitle(drive), 15, Ink, FontWeights.SemiBold));
        var letter = Text(drive.Name[..2], 12, accent, FontWeights.SemiBold);
        letter.Margin = new Thickness(0, 3, 0, 0);
        title.Children.Add(letter);
        Put(top, title);
        panel.Children.Add(top);
        var (total, free) = Space(drive);
        var ratio = total == 0 ? 0 : (double)(total - free) / total;
        var track = CapacityBar(ratio, accent, 7);
        track.Margin = new Thickness(0, 13, 0, 8);
        panel.Children.Add(track);
        var captions = Horizontal();
        if (total > 0)
        {
            Put(captions, Text($"{ratio:P0} used", 11, accent, FontWeights.SemiBold), Dock.Right);
            Put(captions, Text($"{SizeText(free)} free of {SizeText(total)}", 11.5, Muted));
        }
        else Put(captions, Text("Storage information unavailable", 11.5, Muted));
        panel.Children.Add(captions);
        var frame = Pill(panel, CardSurface, 13, new Thickness(13), ColoredWash(accent, 72));
        frame.Margin = new Thickness(0, 0, 9, 8);
        frame.Cursor = Cursors.Hand;
        frame.ToolTip = drive.Name;
        frame.ContextMenu = ItemMenu(drive.Name);
        ConfigureDrop(frame, () => drive.IsReady ? drive.Name : null);
        frame.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is not FrameworkElement f || FindButton(f) == null) Navigate(drive.Name); };
        frame.MouseEnter += (_, _) => { frame.Background = Hover; frame.BorderBrush = accent; };
        frame.MouseLeave += (_, _) => { frame.Background = CardSurface; frame.BorderBrush = ColoredWash(accent, 72); };
        return frame;
    }

    static Button? FindButton(DependencyObject? current)
    {
        while (current != null)
        {
            if (current is Button button) return button;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    static Brush ColoredWash(Brush accent, byte alpha)
    {
        var color = ((SolidColorBrush)accent).Color;
        return new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
    }

    static FrameworkElement CapacityBar(double ratio, Brush accent, double height)
    {
        var track = new Grid { Height = height };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(ratio, 0, 1), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - Math.Clamp(ratio, 0, 1), GridUnitType.Star) });
        var baseCoat = new Border { Background = BrushOf("#383249"), CornerRadius = new CornerRadius(height / 2) };
        Grid.SetColumnSpan(baseCoat, 2);
        At(track, baseCoat, 0, 0);
        if (ratio > 0) At(track, new Border { Background = accent, CornerRadius = new CornerRadius(height / 2), MinWidth = 2 }, 0, 0);
        return track;
    }

    Border HomeEmpty(string glyph, string heading, string text)
    {
        var row = Horizontal();
        var box = Pill(Glyph(glyph, 17, Violet), BrushOf("#32284C"), 8);
        box.Width = 34;
        box.Height = 34;
        box.Margin = new Thickness(0, 0, 13, 0);
        Put(row, box);
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        lines.Children.Add(Text(heading, 13, Ink, FontWeights.SemiBold));
        var note = Text(text, 11.5, Muted);
        note.Margin = new Thickness(0, 3, 0, 0);
        lines.Children.Add(note);
        Put(row, lines);
        return Pill(row, Surface, 10, new Thickness(10), Edge);
    }

    Border EmptyState(string glyph, string heading, string text)
    {
        var state = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        state.Children.Add(Glyph(glyph, 31, Violet));
        var title = Text(heading, 17, Ink, FontWeights.SemiBold);
        title.Margin = new Thickness(0, 13, 0, 5);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        state.Children.Add(title);
        if (text.Length > 0) state.Children.Add(Text(text, 12, Muted));
        return Pill(state, Surface, 12, new Thickness(25), Edge);
    }

    void AddFileGroup(StackPanel body, string name, List<FileEntry> items)
    {
        var key = Location + "\0" + name;
        var closed = collapsedGroups.Contains(key);
        var button = ButtonFor(Inline(closed ? "\uE76C" : "\uE70D", $"{name}    {items.Count:N0}", Violet), () =>
        {
            if (!collapsedGroups.Remove(key)) collapsedGroups.Add(key);
            RenderContent(true);
        });
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 8, 0, 4);
        body.Children.Add(button);
        if (!closed) body.Children.Add(FileLayout(items, CurrentView));
    }

    FrameworkElement FileLayout(IEnumerable<FileEntry> source, string layout, bool driveCards = false)
    {
        var entries = source.ToList();
        if (layout == "List")
        {
            var columns = new StackPanel { Orientation = Orientation.Horizontal };
            var available = scroll.ViewportHeight;
            var rows = Location == Home ? 4 : Math.Clamp(double.IsFinite(available) && available > 80 ? (int)(available - 30) / 54 : 9, 3, 24);
            foreach (var group in entries.Chunk(rows))
            {
                var column = new StackPanel();
                foreach (var entry in group) column.Children.Add(FileTile(entry, layout, driveCards));
                columns.Children.Add(column);
            }
            return new ScrollViewer
            {
                Content = columns, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
        }
        if (layout is "Details" or "Content")
        {
            var stack = new StackPanel();
            if (layout == "Details")
            {
                var headings = ItemColumns("Name", "Date modified", "Type", "Size", true);
                headings.Margin = new Thickness(12, 0, 12, 3);
                stack.Children.Add(Pill(headings, Surface, 7, Box(4, 7), Edge));
            }
            foreach (var entry in entries) stack.Children.Add(FileTile(entry, layout, driveCards));
            return stack;
        }
        var grid = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var entry in entries) grid.Children.Add(FileTile(entry, layout, driveCards));
        return grid;
    }

    Grid ItemColumns(object name, string date, string kind, string size, bool headings = false)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 120 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.24, GridUnitType.Star), MinWidth = 62 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.85, GridUnitType.Star), MinWidth = 48 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.68, GridUnitType.Star), MinWidth = 42 });
        var color = headings ? Violet : Muted;
        if (headings)
        {
            At(row, SortHeading((string)name, "Name"), 0, 0);
            At(row, SortHeading(date, "Modified"), 0, 1);
            At(row, SortHeading(kind, "Type"), 0, 2);
            At(row, SortHeading(size, "Size"), 0, 3);
        }
        else
        {
            At(row, (UIElement)name, 0, 0);
            At(row, Text(date, 11.5, color), 0, 1);
            At(row, Text(kind, 11.5, color), 0, 2);
            At(row, Text(size, 11.5, color), 0, 3);
        }
        return row;
    }

    Button SortHeading(string label, string sort)
    {
        var button = ButtonFor(Text(label + (prefs.Sort == sort ? "  ▾" : ""), 11.5, Violet, FontWeights.SemiBold), () =>
        {
            prefs.Sort = sort;
            Save();
            RenderContent(true);
        });
        button.Padding = Box(0, 1);
        button.MinWidth = 0;
        button.MinHeight = 18;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        return button;
    }

    Border FileTile(FileEntry entry, string layout, bool isDrive)
    {
        var accent = isDrive ? BrushOf(Accents[Math.Max(0, drives.FindIndex(d => d.Name == entry.Path)) % Accents.Length]) :
            entry.Folder ? BrushOf("#D3A3FF") : entry.Kind == "ZIP file" ? BrushOf("#F4B877") : BrushOf("#A6B9FF");
        var (width, height, iconSize) = layout switch
        {
            "Extra large icons" => (236d, 170d, 52d), "Large icons" => (186d, 141d, 40d),
            "Medium icons" => (141d, 114d, 31d), "Small icons" => (155d, 49d, 17d),
            "List" => (259d, 48d, 17d), "Tiles" => (272d, 96d, 29d),
            "Content" => (double.NaN, 83d, 24d), _ => (double.NaN, entry.Folder ? 54d : 37d, 17d)
        };
        var glyph = isDrive ? "\uEDA2" : entry.Folder ? "\uE8B7" : entry.Kind == "ZIP file" ? "\uF012" : "\uE7C3";
        var icon = IconVisual(entry.Path, glyph, iconSize, accent, entry.Kind);
        var name = Text(entry.Name, layout is "Small icons" or "List" ? 11.5 : 12.5, Ink, FontWeights.SemiBold);
        name.Margin = Box(8, 0);
        FrameworkElement content;
        if (layout is "Extra large icons" or "Large icons" or "Medium icons")
        {
            var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var graphic = Horizontal();
            graphic.HorizontalAlignment = HorizontalAlignment.Center;
            Put(graphic, icon);
            Put(graphic, MiniPreview(entry, layout == "Extra large icons" ? 91 : 65, layout == "Extra large icons" ? 56 : 34));
            column.Children.Add(graphic);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.Margin = new Thickness(5, 5, 5, 3);
            column.Children.Add(name);
            if (entry.Folder) column.Children.Add(FolderMeter(entry, accent, isDrive, true));
            content = column;
        }
        else
        {
            var namePanel = Horizontal();
            Put(namePanel, icon);
            if (layout is "Details" or "Content" or "Tiles")
            {
                var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                column.Children.Add(name);
                if (entry.Folder) column.Children.Add(FolderMeter(entry, accent, isDrive, layout == "Details"));
                else if (layout != "Details")
                {
                    var info = Text($"{entry.Kind}  ·  {SizeText(entry.Bytes)}", 11, Muted);
                    info.Margin = new Thickness(8, 4, 0, 0);
                    column.Children.Add(info);
                }
                Put(namePanel, MiniPreview(entry, layout == "Content" ? 136 : layout == "Tiles" ? 74 : 76, layout == "Content" ? 49 : 25), Dock.Right);
                Put(namePanel, column);
            }
            else
            {
                var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                column.Children.Add(name);
                if (entry.Folder) column.Children.Add(FolderMeter(entry, accent, isDrive, true));
                Put(namePanel, MiniPreview(entry, 33, 19), Dock.Right);
                Put(namePanel, column);
            }
            if (layout == "Details")
            {
                namePanel.Margin = new Thickness(0, 0, 12, 0);
                content = ItemColumns(namePanel, entry.Modified == DateTime.MinValue ? "" : entry.Modified.ToString("g"), entry.Kind, entry.Folder ? "" : SizeText(entry.Bytes));
            }
            else content = namePanel;
        }
        var panel = Pill(content, layout is "Details" or "List" or "Small icons" ? Surface : CardSurface,
            layout == "Details" ? 6 : 9, Box(layout == "Details" ? 12 : 7, 3), Edge);
        panel.Width = width;
        panel.Height = height;
        var spacing = prefs.WiderItems ? 7 : 3;
        panel.Margin = new Thickness(0, spacing, double.IsNaN(width) ? 0 : spacing + 4, spacing);
        panel.Cursor = Cursors.Hand;
        panel.Focusable = true;
        panel.ToolTip = entry.Path;
        panel.ContextMenu = ItemMenu(entry.Path);
        panel.ContextMenuOpening += (_, _) => { if (!selection.Contains(entry.Path)) SelectItem(entry.Path, ModifierKeys.None); };
        panel.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) OpenPath(entry.Path);
            else
            {
                Keyboard.Focus(panel);
                SelectItem(entry.Path, Keyboard.Modifiers);
                dragStart = e.GetPosition(this);
                dragItem = entry.Path;
            }
            e.Handled = true;
        };
        panel.MouseMove += (_, e) => BeginDrag(panel, entry.Path, e);
        panel.MouseLeftButtonUp += (_, _) => dragItem = null;
        if (entry.Folder) ConfigureDrop(panel, () => entry.Path);
        panel.KeyDown += (_, e) => { if (e.Key == Key.Enter) { OpenPath(entry.Path); e.Handled = true; } };
        panel.MouseEnter += (_, _) => PaintSelection(panel, entry.Path, true);
        panel.MouseLeave += (_, _) => PaintSelection(panel, entry.Path, false);
        panel.Tag = layout is "Details" or "List" or "Small icons" ? Surface : CardSurface;
        drawnItems[entry.Path] = panel;
        return panel;
    }

    void PaintSelection(Border panel, string path, bool hovered)
    {
        var selected = selection.Contains(path);
        panel.Background = selected ? BrushOf("#4F376F") : hovered ? Hover : (Brush)panel.Tag;
        panel.BorderBrush = selected ? Violet : hovered ? BrushOf("#8E6BBF") : Edge;
    }

    void SelectItem(string path, ModifierKeys modifiers)
    {
        if (modifiers.HasFlag(ModifierKeys.Shift) && firstSelection != null)
        {
            var names = drawnItems.Keys.ToList();
            var a = names.IndexOf(firstSelection);
            var b = names.IndexOf(path);
            if (a >= 0 && b >= 0)
            {
                if (!modifiers.HasFlag(ModifierKeys.Control)) selection.Clear();
                selection.UnionWith(names.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1));
            }
        }
        else
        {
            if (!modifiers.HasFlag(ModifierKeys.Control)) selection.Clear();
            if (!selection.Add(path)) selection.Remove(path);
            firstSelection = path;
        }
        RefreshSelection();
    }

    void RefreshSelection()
    {
        foreach (var (path, panel) in drawnItems) PaintSelection(panel, path, panel.IsMouseOver);
        if (selection.Count > 0) status.Text = $"{selection.Count:N0} selected";
        else if (!toastTimer.IsEnabled) status.Text = defaultStatus;
        UpdatePreview();
    }

    FrameworkElement IconVisual(string path, string glyph, double size, Brush color, string? kind = null)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (prefs.Icons.TryGetValue(path, out var icon) || (kind != null && prefs.Icons.TryGetValue("ext:" + ext, out icon)))
        {
            var picture = Bitmap(icon, 128);
            if (picture != null) return new Image { Source = picture, Width = size + 3, Height = size + 3, VerticalAlignment = VerticalAlignment.Center, Stretch = Stretch.Uniform };
        }
        return Glyph(glyph, size, color);
    }

    FrameworkElement FolderMeter(FileEntry entry, Brush accent, bool drive, bool compact)
    {
        var section = new StackPanel { Margin = new Thickness(8, 2, 5, 0), MaxWidth = compact ? 225 : double.PositiveInfinity };
        var owner = drives.FirstOrDefault(d => entry.Path.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase));
        var (total, free) = Space(owner);
        if (drive)
        {
            section.Children.Add(CapacityBar(total == 0 ? 0 : (double)(total - free) / total, accent, 4));
            section.Children.Add(Text(total == 0 ? "Storage unavailable" : $"{SizeText(free)} free of {SizeText(total)}", 9, Muted));
            return section;
        }
        var freeText = total > 0 ? $"  ·  {SizeText(free)} free" : "";
        var track = new ContentControl { Content = CapacityBar(0, accent, 4) };
        var note = Text($"Calculating…{freeText}", 9, Muted);
        section.Children.Add(track);
        section.Children.Add(note);
        section.Loaded += async (_, _) =>
        {
            var size = await sizes.GetOrAdd(entry.Path, path => new Lazy<Task<long>>(() => ScanSize(path))).Value;
            track.Content = CapacityBar(total == 0 ? 0 : (double)size / total, accent, 4);
            note.Text = $"{SizeText(size)}{freeText}";
            note.ToolTip = note.Text + (owner != null ? $" on {owner.Name[..2]}" : "");
        };
        return section;
    }

    async Task<long> ScanSize(string path)
    {
        await sizeWorkers.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                long value = 0;
                if (new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint)) return value;
                var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true, RecurseSubdirectories = true };
                try
                {
                    foreach (var item in new DirectoryInfo(path).EnumerateFiles("*", options))
                    {
                        try { value += item.Length; } catch (IOException) { }
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                return value;
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return 0; }
        finally { sizeWorkers.Release(); }
    }

    static BitmapSource? Bitmap(string path, int width)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (Path.GetExtension(path).Equals(".ico", StringComparison.OrdinalIgnoreCase))
            {
                var frame = new IconBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.OrderByDescending(x => x.PixelWidth).First();
                frame.Freeze();
                return frame;
            }
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = width;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or System.Runtime.InteropServices.COMException or ArgumentException)
        { return null; }
    }

    static bool IsImage(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".webp" or ".ico";
    static bool IsText(string path) => Path.GetExtension(path).ToLowerInvariant() is ".txt" or ".md" or ".csv" or ".log" or ".json" or ".xml" or ".ini" or ".yaml" or ".yml" or ".rs" or ".cs" or ".js" or ".css" or ".html" or ".ps1";
    static bool IsVideo(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".wmv" or ".avi" or ".mov" or ".m4v" or ".mpg" or ".mkv" or ".webm";
    static bool IsZip(string path) => Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);

    FrameworkElement MiniPreview(FileEntry entry, double width, double height)
    {
        var host = new Border { Width = width, Height = height, Margin = new Thickness(4, 0, 3, 0), CornerRadius = new CornerRadius(5), ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
        if (entry.Path.Equals(Path.GetPathRoot(entry.Path), StringComparison.OrdinalIgnoreCase)) return host;
        host.Loaded += async (_, _) =>
        {
            var image = await GetThumb(entry);
            if (image != null)
            {
                host.Child = new Image { Source = image, Stretch = Stretch.UniformToFill, Opacity = .9 };
                host.Background = BrushOf("#493961");
                return;
            }
            if (!entry.Folder && !IsText(entry.Path) && !IsZip(entry.Path)) return;
            var text = await GetGlimpse(entry);
            if (text.Length == 0) return;
            host.Background = BrushOf("#342A46");
            host.Child = new TextBlock
            {
                Text = text, FontSize = width < 45 ? 6 : 8, TextWrapping = TextWrapping.NoWrap, Foreground = BrushOf("#DBCBEE"),
                FontFamily = new FontFamily("Cascadia Mono"), Margin = Box(4, 2), ClipToBounds = true
            };
        };
        return host;
    }

    Task<ImageSource?> GetThumb(FileEntry entry) => thumbnails.GetOrAdd(entry.Path, _ => new Lazy<Task<ImageSource?>>(() => PreviewWork<ImageSource?>(() =>
    {
        try
        {
            if (entry.Folder)
            {
                var found = Directory.EnumerateFiles(entry.Path).Take(36).FirstOrDefault(IsImage);
                return found == null ? null : Bitmap(found, 240) ?? Native.Thumbnail(found, 240);
            }
            if (IsImage(entry.Path)) return Bitmap(entry.Path, 380) ?? Native.Thumbnail(entry.Path, 320);
            return IsVideo(entry.Path) || Path.GetExtension(entry.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? Native.Thumbnail(entry.Path, 320) : null;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { return null; }
    }))).Value;

    Task<string> GetGlimpse(FileEntry entry) => glimpses.GetOrAdd(entry.Path, _ => new Lazy<Task<string>>(() => PreviewWork(() =>
    {
        try
        {
            if (entry.Folder) return string.Join("\n", Directory.EnumerateFileSystemEntries(entry.Path).Take(9).Select(Path.GetFileName));
            if (IsZip(entry.Path))
            {
                using var zip = ZipFile.OpenRead(entry.Path);
                return string.Join("\n", zip.Entries.Take(12).Select(item => item.FullName));
            }
            if (IsText(entry.Path))
            {
                using var file = new StreamReader(entry.Path);
                var buffer = new char[1400];
                var used = file.ReadBlock(buffer, 0, buffer.Length);
                return new string(buffer, 0, used);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException) { return ""; }
        return "";
    }))).Value;

    async Task<T> PreviewWork<T>(Func<T> read)
    {
        await previewWorkers.WaitAsync();
        try { return await Task.Run(read); }
        finally { previewWorkers.Release(); }
    }

    async void UpdatePreview()
    {
        if (previewBorder == null) return;
        var path = selection.Count == 1 ? selection.First() : null;
        var entry = path == null ? null : ReadItem(path);
        previewBorder.Visibility = entry != null && prefs.Preview ? Visibility.Visible : Visibility.Collapsed;
        if (entry == null || !prefs.Preview) { preview.Content = null; return; }
        var pane = new StackPanel();
        pane.Children.Add(Text("Preview", 16, Violet, FontWeights.SemiBold));
        var title = Text(entry.Name, 18, Ink, FontWeights.SemiBold);
        title.Margin = new Thickness(0, 10, 0, 6);
        title.TextWrapping = TextWrapping.Wrap;
        pane.Children.Add(title);
        pane.Children.Add(Text(entry.Kind + (entry.Folder ? "" : "  ·  " + SizeText(entry.Bytes)), 11.5, Muted));
        if (entry.Folder) pane.Children.Add(FolderMeter(entry, Violet, drives.Any(d => d.Name == entry.Path), false));
        var open = Capsule("\uE8A7", "Quick view", () => QuickView(entry.Path));
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Margin = new Thickness(0, 12, 0, 4);
        pane.Children.Add(open);
        preview.Content = pane;
        var thumb = await GetThumb(entry);
        if (thumb != null)
            pane.Children.Add(new Image { Source = thumb, MaxHeight = 180, Margin = new Thickness(0, 10, 0, 5), Stretch = Stretch.Uniform });
        var words = await GetGlimpse(entry);
        if (words.Length > 0)
        {
            var details = Text(words, 11.5, Muted);
            details.Margin = new Thickness(0, 7, 0, 0);
            details.TextWrapping = TextWrapping.Wrap;
            pane.Children.Add(details);
        }
    }
}
