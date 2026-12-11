using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fylr;

sealed record FileEntry(string Path, string Name, bool Folder, long Bytes, DateTime Modified, string Kind)
{
    public bool Hidden { get; init; }
}

sealed partial class FylrWindow
{
    const int PageSize = 160;
    ContextMenu? fileItemMenu;
    readonly HashSet<string> paintedSelection = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Border> repeatedHomeTiles = [];
    readonly ConcurrentDictionary<string, Lazy<Task<ImageSource?>>> thumbnails = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, Lazy<Task<string>>> glimpses = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> collapsedGroups = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Threading.SemaphoreSlim previewWorkers = new(4);
    readonly Dictionary<string, (long ReadAt, long Total, long Free)> driveSpace = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> driveTitles = new(StringComparer.OrdinalIgnoreCase);
    static readonly object fileItemsPanel = new();
    List<FileEntry> visible = [];
    TextBlock? searchIndexProgress;
    int shown = PageSize;
    string? focusHomeDisclosure;

    void RefreshDrives()
    {
        driveSpace.Clear();
        driveTitles.Clear();
        drives.Clear();
        DriveProbe.Forget();
        drives.AddRange(DriveInfo.GetDrives());
    }

    string DriveTitle(DriveInfo drive)
    {
        if (driveTitles.TryGetValue(drive.Name, out var title)) return title;
        var state = DriveProbe.Read(drive);
        if (state.Failed) title = "Drive";
        else title = state.Ready && state.Label is { Length: > 0 } label ? label : drive.DriveType switch { DriveType.Network => "Network drive", DriveType.Removable => "Removable drive", DriveType.CDRom => "Optical drive", _ => "Local Disk" };
        // A drive that is still answering gets its real name on a later visit.
        if (!state.Pending) driveTitles[drive.Name] = title;
        return title;
    }

    static string SizeText(long count)
    {
        double value = count;
        var units = new[] { "B", "KB", "MB", "GB", "TB", "PB" };
        var index = 0;
        while (value >= 1024 && index < units.Length - 1) { value /= 1024; index++; }
        return $"{value:0.#} {units[index]}";
    }

    (long total, long free) Space(DriveInfo? drive)
    {
        if (drive == null) return (0, 0);
        var now = Environment.TickCount64;
        if (driveSpace.TryGetValue(drive.Name, out var cached) && now - cached.ReadAt < 5_000)
            return (cached.Total, cached.Free);
        var state = DriveProbe.Read(drive);
        long total = state.Ready ? state.Total : 0, free = state.Ready ? state.Free : 0;
        driveSpace[drive.Name] = (now, total, free);
        return (total, free);
    }

    FileEntry? ReadItem(string path)
    {
        try { return ReadFileEntry(path, LabelFor(path)); }
        catch (ArgumentException) { return null; }
    }

    string ViewKey => Location is Home or ThisPc or Gallery ? Location : "folders";
    string CurrentView => WindowsLocationPath(Location) is { } path && SupportsWindowsItemViews(path)
        ? WindowsItemView(path) : CurrentExplorerView.Layout;
    void SetBrowserView(string view)
    {
        if (WindowsLocationPath(Location) is { } path)
        {
            if (SupportsWindowsItemViews(path)) SetWindowsItemView(path, view);
            return;
        }
        if (Location is Settings or Network) return;
        if ((splitOwner ?? this).splitTree != null) splitView = view;
        else StoreBrowserLayout(view);
        Save();
        RenderContent();
        (splitOwner ?? this).SaveSplitWorkspace();
        if (splitOwner != null) splitOwner.RenderFolderCommands();
    }

    void RenderContent(bool keepCount = false, bool refreshCommands = true)
    {
        BeginBrowserScrollRender(keepCount);
        RenderContentView(refreshCommands);
        RestoreBrowserScroll();
        ApplyPendingReveal();
        ApplyPendingKeyboardReveal();
    }

    void RenderContentView(bool refreshCommands)
    {
        fileBuildGeneration++;
        ClearViewportWork();
        if (!string.Equals(metricsLocation, Location, StringComparison.OrdinalIgnoreCase)) ResetFolderMetrics(clearCache: false);
        searchIndexProgress = null;
        if (requestedListing != null && !string.Equals(requestedListing.Location, Location, StringComparison.OrdinalIgnoreCase))
            InvalidateBrowserListing();
        CancelFileSelectionGesture();
        ResetFileKeyboardFocus();
        drawnItems.Clear();
        ResetDetailsGrids();
        repeatedHomeTiles.Clear();
        paintedSelection.Clear();
        header.Children.Clear();
        previewPaneSetting = null;
        scroll.Content = null;
        scroll.ContextMenu = null;
        scroll.HorizontalScrollBarVisibility = fittedDetailsWidths != null && CurrentView == "Details" && Location is not (Home or Settings or Network)
            ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        if (refreshCommands)
        {
            RenderFolderCommands();
            RenderFolderCapacity();
        }
        if (WindowsLocationPath(Location) is { } shellPath)
        {
            RenderWindowsLocation(shellPath);
            return;
        }
        if (shownWindowsLocation != null) ClearWindowsLocation();
        scroll.Visibility = Visibility.Visible;
        if (Location == Settings)
        {
            RenderHeading("Settings", "");
            scroll.Content = SettingsPage();
            SetStatus("Settings");
        }
        else if (Location is Home or ThisPc)
        {
            if (Location == ThisPc) RenderThisPc();
            else RenderHome();
            SetStatus($"{drives.Count} {(drives.Count == 1 ? "drive" : "drives")}  •  {LabelFor(Location)}");
        }
        else
        {
            var subtitle = Location switch
            {
                Search => search.Text.Trim().Length > 0 ? "Matches for “" + search.Text.Trim() + "”" : "Search by filename or extension",
                Favorites => "Pinned files and folders",
                Recent => "Files and folders you opened",
                Tags => "Files organized by your tags",
                Gallery => "Photos and videos from Pictures and Videos, newest first",
                Network => "Open a shared folder or share an item on your local network",
                _ => Location
            };
            var body = PageBody();
            if (Directory.Exists(Location))
            {
                AttachFileBackgroundMenu(body);
                scroll.ContextMenu = FileBackgroundContextMenu();
            }
            else scroll.ContextMenu = null;
            if (Location.StartsWith('@'))
                RenderHeading(Location == Search ? "Search results" : LabelFor(Location), subtitle);
            else
                body.Margin = new Thickness(8, 8, 8, 8);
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
                    Gallery => GalleryPaths(),
                    Search => searchResults,
                    _ => null
                };
                var listing = Location == Gallery && paths == null ? null : BrowserListing(paths);
                visible = FilterExplorerItems(listing?.Entries ?? []);
                if (Location == Search && IndexHost.indexing)
                {
                    var note = searchIndexProgress = Text("", 12, Violet);
                    UpdateSearchIndexProgress();
                    note.Margin = new Thickness(0, 0, 0, 13);
                    body.Children.Add(note);
                }
                if (listing == null)
                    body.Children.Add(Text(Location == Search ? "Loading search results…" : "Loading items…", 13, Muted));
                else if (visible.Count == 0 && ExplorerFilterActive)
                    body.Children.Add(EmptyState("\uE71C", "No items match the filter", "Change or clear the filter to see more items."));
                else if (visible.Count == 0)
                    body.Children.Add(EmptyState(Location == Search ? "\uE721" : IconFor(Location), Location switch
                    {
                        Favorites => "Your favourites will appear here", Recent => "Your recently opened items will appear here",
                        Gallery => "No photos or videos yet",
                        Search when IndexHost.indexing => "Waiting for more indexed files", Search => "No matching files", _ => "This folder is empty"
                    }, Location switch
                    {
                        Favorites => "Right-click an item and choose Add to favourites.", Search => "Try another name or extension.",
                        Recent => "Items appear as you browse and open them.", _ => ""
                    }));
                else if (Location == Gallery) AddGalleryGroups(body, visible.Take(shown));
                else if (Location == Tags || CurrentExplorerView.Group != NoExplorerGroup)
                {
                    foreach (var group in GroupExplorerItems(visible.Take(shown)))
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
                SetStatus(listing == null ? "Loading…" :
                    $"{visible.Count:N0} {(visible.Count == 1 ? "item" : "items")}" + (Location == Search && IndexHost.indexing ? "  •  Indexing drives" : "") + ExplorerFilterStatus);
            }
            scroll.Content = body;
        }
        RefreshSelection();
    }

    StackPanel PageBody() => new() { Margin = new Thickness(30, 0, 30, 14) };

    void UpdateSearchIndexProgress()
    {
        if (searchIndexProgress != null) searchIndexProgress.Text = $"Indexing drives · {IndexedCount:N0} paths ready";
    }

    void RenderFolderCommands()
    {
        fileCommands.Children.Clear();
        explorerSelectionCommands.Clear();
        var browser = ActiveSplitBrowser;
        UpdateSharedPreviewButton();
        var windowsPath = WindowsLocationPath(browser.Location);
        var show = browser.Location is not (Settings or Network) && windowsPath == null;
        fileCommands.Visibility = Visibility.Visible;
        if (!show)
        {
            if (windowsPath != null && browser.SupportsWindowsItemViews(windowsPath))
            {
                var namespaceView = Capsule("\uE80A", "View", () => { });
                SetDropdown(namespaceView, []);
                namespaceView.ContextMenu!.Opened += (_, _) =>
                {
                    namespaceView.ContextMenu.Items.Clear();
                    foreach (var item in browser.WindowsItemViewMenu(windowsPath)) namespaceView.ContextMenu.Items.Add(item);
                };
                fileCommands.Children.Add(namespaceView);
            }
            fileCommands.Children.Add(browser.BuildSplitButton());
            ResizeFolderCommands();
            return;
        }

        if (!browser.Location.StartsWith('@'))
        {
            var create = Capsule("\uE710", "New", () => { });
            create.Click += (_, _) => browser.NewMenu(create);
            fileCommands.Children.Add(create);
            AddExplorerEditCommands(browser, afterPaste: false);
            fileCommands.Children.Add(Capsule("\uE77F", "Paste", () => browser.Paste(browser.Location)));
            AddExplorerEditCommands(browser, afterPaste: true);
        }

        var sort = Capsule("\uE8CB", "Sort", () => { });
        SetDropdown(sort, []);
        sort.ContextMenu!.Opened += (_, _) =>
        {
            var menu = sort.ContextMenu;
            menu.Items.Clear();
            foreach (var item in browser.ExplorerSortMenu(() => browser.RenderContent(keepCount: true))) menu.Items.Add(item);
        };
        fileCommands.Children.Add(sort);
        var view = Capsule("\uE80A", "View", () => { });
        SetDropdown(view, []);
        view.ContextMenu!.Opened += (_, _) =>
        {
            var menu = view.ContextMenu;
            menu.Items.Clear();
            foreach (var value in Views) menu.Items.Add(CheckedMenu(value, browser.CurrentView == value, () => browser.SetBrowserView(value)));
            menu.Items.Add(new Separator());
            foreach (var item in browser.ExplorerPaneMenuItems()) menu.Items.Add(item);
            menu.Items.Add(browser.ExplorerDisplayMenu());
            foreach (var item in browser.ExplorerFolderViewMenu()) menu.Items.Add(item);
        };
        fileCommands.Children.Add(view);
        fileCommands.Children.Add(ExplorerFilterButton(browser));
        fileCommands.Children.Add(ExplorerSeeMoreButton(browser));
        fileCommands.Children.Add(browser.BuildSplitButton());
        ResizeFolderCommands();
    }

    void ResizeFolderCommands()
    {
        const bool compact = true; // Commands are icon-only; each one keeps a tooltip and accessible name.
        foreach (var button in fileCommands.Children.OfType<Button>())
        {
            if (button.Content is Panel panel && panel.Children[^1] is TextBlock caption)
            {
                caption.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                System.Windows.Automation.AutomationProperties.SetName(button, caption.Text);
            }
            button.Padding = compact ? Box(8, 5) : Box(10, 6);
            button.Margin = new Thickness(5, 0, 0, 0);
        }
    }

    void RenderHeading(string title, string subtitle, bool home = false)
    {
        var labels = new StackPanel();
        labels.Margin = new Thickness(30, 20, 30, home ? 12 : 18);
        var titleText = Text(title, home ? 26 : 32, Ink, FontWeights.SemiBold);
        labels.Children.Add(titleText);
        if (subtitle.Length > 0)
        {
            var note = Text(subtitle, 13, Muted);
            note.Margin = new Thickness(0, 4, 0, 0);
            labels.Children.Add(note);
        }
        header.Children.Add(labels);
    }

    Button Capsule(string glyph, string label, Action action)
    {
        var button = ButtonFor(Inline(glyph, label, Ink, 12, ActionIconColor(label)), action, label);
        button.Background = SurfaceBrush("#27233B", "#32282042");
        button.BorderBrush = ThemeBrush("#64585078");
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

    void SetDropdown(Button button, IEnumerable<MenuItem> actions)
    {
        button.ContextMenu = AcrylicMenu();
        button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        button.ContextMenu.PlacementTarget = button;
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
        visible = [];
        RenderHeading("Home", "", true);
        var body = PageBody();
        if (BuildHomeBanner() is { } banner) body.Children.Add(banner);
        AppendQuickAccessHome(body);
        AppendHomeFavouritesAndShared(body);

        if (prefs.ShowHomeRecentFiles)
            body.Children.Add(HomeDisclosure("HomeRecentActivity", "Recent activity", prefs.HomeRecentActivityExpanded,
                () => { prefs.HomeRecentActivityExpanded = !prefs.HomeRecentActivityExpanded; Save(); }));
        if (prefs.ShowHomeRecentFiles && prefs.HomeRecentActivityExpanded)
        {
            var recents = prefs.Recent.Select(ReadVisibleItem).OfType<FileEntry>().Take(8).ToList();
            var items = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            if (recents.Count == 0) items.Children.Add(HomeEmpty("\uE823", "No recent files", "Open a file or folder to see it here."));
            else if (prefs.Group)
            {
                foreach (var group in recents.GroupBy(x => x.Kind)) AddFileGroup(items, "Recent · " + group.Key, group.ToList());
            }
            else items.Children.Add(FileLayout(recents, CurrentView));
            body.Children.Add(items);
        }
        body.Children.Add(HomeDisclosure("HomeStorage", "Drives & storage", prefs.HomeStorageExpanded,
            () => { prefs.HomeStorageExpanded = !prefs.HomeStorageExpanded; Save(); }));
        if (prefs.HomeStorageExpanded) body.Children.Add(ExpandedHomeStorage());

        body.Children.Add(HomeDisclosure("HomeUserDirectories", "User directories", prefs.Directories,
            () => { prefs.Directories = !prefs.Directories; Save(); }, "Desktop, Documents, Downloads and more"));
        if (prefs.Directories)
        {
            var folders = SpecialDirectories().Select(ReadVisibleItem).OfType<FileEntry>().ToList();
            var items = FileLayout(folders, CurrentView);
            items.Margin = new Thickness(0, 10, 0, 0);
            body.Children.Add(items);
        }
        // Only paths with visible Home tiles can remain targets for file actions.
        selection.RemoveWhere(path => !drawnItems.ContainsKey(path));
        keyboardRangeBase?.RemoveWhere(path => !drawnItems.ContainsKey(path));
        scroll.Content = body;
    }

    Button HomeDisclosure(string id, string title, bool expanded, Action toggle, string? detail = null)
    {
        var content = Horizontal();
        Put(content, Glyph(expanded ? "\uE70D" : "\uE76C", 13, Violet));
        if (detail != null) Put(content, Text(detail, 11.5, Faint), Dock.Right);
        var label = Text(title, 13, Ink, FontWeights.SemiBold);
        label.Margin = new Thickness(10, 0, 0, 0);
        Put(content, label);
        var button = ButtonFor(content, () =>
        {
            focusHomeDisclosure = id;
            toggle();
            RenderContent(keepCount: true, refreshCommands: false);
        }, (expanded ? "Collapse " : "Expand ") + title);
        button.Background = SurfaceBrush("#222037", "#2E25223E");
        button.BorderBrush = Edge;
        button.Padding = Box(12, 10);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Margin = new Thickness(0, 17, 0, 0);
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, title);
        AutomationProperties.SetItemStatus(button, expanded ? "Expanded" : "Collapsed");
        if (focusHomeDisclosure == id)
        {
            focusHomeDisclosure = null;
            button.Loaded += (_, _) => button.Focus();
        }
        return button;
    }

    static IEnumerable<string> SpecialDirectories() =>
        SpecialDirectoryIcons().Select(folder => folder.Path).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);

    static (string Path, string Glyph)[] SpecialDirectoryIcons()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return
        [
            (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "\uE7F4"),
            (Native.KnownFolder("374DE290-123F-4565-9164-39C4925E467B") ?? Path.Combine(user, "Downloads"), "\uE896"),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "\uE8A5"),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "\uEB9F"),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "\uEC4F"),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "\uE714")
        ];
    }

    Border DriveCard(DriveInfo drive)
    {
        var entry = new FileEntry(drive.Name, LabelFor(drive.Name), true, 0, DateTime.MinValue, "Drive");
        var frame = BuildDriveCapacityCard(entry);
        frame.MinHeight = 64;
        frame.Margin = new Thickness(0, 0, 12, 9);
        frame.Cursor = Cursors.Hand;
        frame.ToolTip = "Double-click to open " + drive.Name;
        frame.Focusable = true;
        AutomationProperties.SetName(frame, entry.Name);
        frame.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            Navigate(drive.Name);
        };
        frame.ContextMenu = ItemMenu(drive.Name);
        ConfigureDrop(frame, () => drive.IsReady ? drive.Name : null);
        AddMiddleClickFolderGesture(frame, drive.Name);
        frame.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement f && FindButton(f) != null) return;
            if (e.ClickCount >= 2) Navigate(drive.Name); else frame.Focus();
        };
        void PaintCard() => PaintDriveCapacityCard(frame, selected: false, frame.IsMouseOver || frame.IsKeyboardFocusWithin);
        frame.MouseEnter += (_, _) => PaintCard();
        frame.MouseLeave += (_, _) => PaintCard();
        frame.IsKeyboardFocusWithinChanged += (_, _) => PaintCard();
        return frame;
    }

    void RenderFolderCapacity()
    {
        folderCapacity.Children.Clear();
        var root = Location.StartsWith('@') ? null : Path.GetPathRoot(Location);
        var drive = drives.FirstOrDefault(volume => volume.Name.Equals(root, StringComparison.OrdinalIgnoreCase));
        if (drive == null)
        {
            folderCapacity.Visibility = Visibility.Collapsed;
            return;
        }

        var (total, free) = Space(drive);
        var title = $"{DriveTitle(drive)} ({drive.Name.TrimEnd(Path.DirectorySeparatorChar)})";
        var details = title + " · Storage unavailable";
        var readout = new Grid { ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
        readout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        readout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        string percentage = "—";
        folderCapacityDetail.Text = "Storage unavailable";
        if (total > 0)
        {
            var ratio = DriveUsedRatio(total, free);
            var meter = DriveCapacityBar(total, free, height: 4, bottomEdge: true);
            meter.Width = 39;
            meter.Margin = new Thickness(0);
            meter.VerticalAlignment = VerticalAlignment.Center;
            At(readout, meter, 0, 0);
            percentage = $"{ratio:P0}";
            folderCapacityDetail.Text = "· " + SizeText(free) + " free";
            details = $"{title} · {SizeText(total - free)} used · {SizeText(free)} free of {SizeText(total)}";
        }
        var caption = Text(title, 11.5, Ink, FontWeights.SemiBold);
        caption.Margin = new Thickness(8, 0, 0, 0);
        caption.MaxWidth = 112;
        At(readout, caption, 0, 1);
        Put(folderCapacity, readout);
        var used = Text(percentage + (total > 0 ? " used" : ""), 11, Muted);
        used.Margin = new Thickness(6, 0, 0, 0);
        Put(folderCapacity, used);
        folderCapacityDetail.Margin = new Thickness(4, 0, 0, 0);
        folderCapacity.Children.Add(folderCapacityDetail);
        folderCapacity.ToolTip = details;
        AutomationProperties.SetName(folderCapacity, details);
        RefreshAddressCapacityLayout();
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

    Border HomeEmpty(string glyph, string heading, string text)
    {
        var row = Horizontal();
        var box = Pill(Glyph(glyph, 17, Violet), ThemeBrush("#32284C"), 8);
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

    int fileBuildGeneration;

    // A folder opens with its first screenful of items; the rest are added in small batches while the window stays
    // responsive. Building every tile in one go froze the window for a few hundred milliseconds on each open,
    // refresh and "Show more".
    void FillFileTiles(Panel panel, List<FileEntry> entries, string layout, bool driveCards)
    {
        const int first = 36, batch = 24;
        var next = 0;
        for (; next < Math.Min(visualTest ? entries.Count : first, entries.Count); next++)
            panel.Children.Add(FileTile(entries[next], layout, driveCards));
        if (next >= entries.Count) return;
        var generation = fileBuildGeneration;
        void Continue()
        {
            if (generation != fileBuildGeneration || shuttingDown) return;
            var end = Math.Min(next + batch, entries.Count);
            for (; next < end; next++) panel.Children.Add(FileTile(entries[next], layout, driveCards));
            if (next < entries.Count) { Dispatcher.BeginInvoke(Continue, System.Windows.Threading.DispatcherPriority.Background); return; }
            RefreshSelection();
            ApplyPendingReveal();
            ApplyPendingKeyboardReveal();
        }
        Dispatcher.BeginInvoke(Continue, System.Windows.Threading.DispatcherPriority.Background);
    }

    FrameworkElement FileLayout(IEnumerable<FileEntry> source, string layout, bool driveCards = false)
    {
        var entries = source.ToList();
        void Prepare(Panel panel)
        {
            if (!Directory.Exists(Location)) return;
            AttachFileBackgroundMenu(panel);
        }
        if (layout == "List")
        {
            var list = new StackPanel { Tag = fileItemsPanel };
            list.Children.Add(BrowserListHeading());
            FillFileTiles(list, entries, layout, driveCards);
            Prepare(list);
            return list;
        }
        if (layout is "Details" or "Content")
        {
            var stack = new StackPanel { Tag = fileItemsPanel };
            if (layout == "Details")
            {
                stack.Children.Add(FileDetailsHeading());
            }
            FillFileTiles(stack, entries, layout, driveCards);
            Prepare(stack);
            return stack;
        }
        if (layout == "Small icons" && !driveCards) smallIconWidth = NameWidth(entries, 12);
        var grid = driveCards && LargerDriveCardLayout(layout) != null ? new DriveCardWrapPanel() : new WrapPanel();
        grid.Tag = fileItemsPanel;
        FillFileTiles(grid, entries, layout, driveCards);
        Prepare(grid);
        return grid;
    }

    void AttachFileBackgroundMenu(Panel panel)
    {
        panel.Background = Brushes.Transparent;
        panel.ContextMenu = FileBackgroundContextMenu();
    }

    bool HasFileClipboard()
    {
        if (FileClipboard.Paths.Length > 0) return true;
        try { return Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList().Count > 0; }
        catch (Exception error) when (error is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        { return false; }
    }

    ContextMenu FileBackgroundContextMenu()
    {
        var menu = AcrylicMenu();
        menu.MinWidth = 245;
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            if (!Directory.Exists(Location)) return;
            var folder = Location;
            selectionBeforeMenu = new HashSet<string>(selection, StringComparer.OrdinalIgnoreCase);
            ClearFileSelection();
            // Compact, Windows 11 style: an icon row (Paste, Undo, Redo, Refresh, Select all), then View, Sort by, New,
            // Terminal, Properties and "More options" for the rest. Shift+right-click lists everything flat.
            var extended = forceExtendedMenu ?? Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            var actions = new UniformActionRow();
            var paste = ActionButton("Paste", () => Paste(folder), menu, "Paste (Ctrl+V)");
            paste.IsEnabled = HasFileClipboard();
            actions.Add(paste);
            actions.Add(ActionButton("Undo", () => UndoOrRedo(redo: false), menu, "Undo (Ctrl+Z)"));
            actions.Add(ActionButton("Redo", () => UndoOrRedo(redo: true), menu, "Redo (Ctrl+Y)"));
            actions.Add(ActionButton("Refresh", () =>
            {
                InvalidateBrowserListing();
                RefreshDrives();
                RenderContent(keepCount: true);
            }, menu, "Refresh (F5)"));
            var selectAllButton = ActionButton("Select all", SelectAllFiles, menu, "Select all (Ctrl+A)");
            selectAllButton.IsEnabled = drawnItems.Count > 0;
            actions.Add(selectAllButton);
            menu.Items.Add(actions);

            var view = MenuEntry("View");
            foreach (var value in Views)
                view.Items.Add(CheckedMenu(value, CurrentView == value, () =>
                {
                    SetBrowserView(value);
                }));
            view.Items.Add(new Separator());
            view.Items.Add(ExplorerDisplayMenu());
            foreach (var item in ExplorerFolderViewMenu()) view.Items.Add(item);
            menu.Items.Add(view);

            var sort = MenuEntry("Sort by", "\uE8CB");
            foreach (var item in ExplorerSortMenu(() => RenderContent(keepCount: true))) sort.Items.Add(item);
            menu.Items.Add(sort);
            var create = MenuEntry("New", "\uE710");
            FillNewMenu(create, folder);
            menu.Items.Add(create);
            menu.Items.Add(MenuAction("Open in Terminal", () => OpenTerminal(folder), null, "\uE756"));
            menu.Items.Add(MenuAction("Properties", () => ShowItemProperties(folder), "Alt+Enter", "\uE946"));

            var more = MenuEntry("More options", "\uE712");
            ItemsControl overflow = extended ? menu : more;
            if (extended) menu.Items.Add(new Separator());
            var invert = MenuAction("Invert selection", InvertFileSelection, null, "\uE8B3");
            invert.IsEnabled = drawnItems.Count > 0;
            overflow.Items.Add(invert);
            overflow.Items.Add(MenuAction("Copy folder path", () => CopyText(folder), null, "\uE8C8"));
            var pinned = IsQuickAccessFolder(folder);
            overflow.Items.Add(MenuAction(pinned ? "Unpin from Quick access" : "Pin to Quick access", () => ToggleQuickAccessFolder(folder), null, "\uE718"));
            if (!extended)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(more);
            }
            _ = AddInterruptedFileActions(menu, folder);
        };
        return menu;
    }

    Border FileDetailsHeading(bool sortable = true)
    {
        if (sortable) return DetailsHeading();
        var headings = ItemColumns("Name", "Date modified", "Type", "Size", true, sortable);
        headings.Margin = new Thickness(12, 0, 12, 3);
        return Pill(headings, Surface, 7, Box(4, 7), Edge);
    }

    Grid ItemColumns(object name, string date, string kind, object size, bool headings = false, bool sortable = true)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 120 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.24, GridUnitType.Star), MinWidth = 62 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.85, GridUnitType.Star), MinWidth = 48 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.68, GridUnitType.Star), MinWidth = 42 });
        if (sortable && fittedDetailsWidths is { } widths)
            for (var index = 0; index < widths.Length; index++)
                row.ColumnDefinitions[index].Width = new GridLength(widths[index]);
        var color = headings ? Violet : Muted;
        if (headings)
        {
            FrameworkElement Heading(string label, string sort) => sortable ? SortHeading(label, sort) : Text(label, 11.5, color, FontWeights.SemiBold);
            At(row, Heading((string)name, "Name"), 0, 0);
            At(row, Heading(date, "Modified"), 0, 1);
            At(row, Heading(kind, "Type"), 0, 2);
            At(row, Heading((string)size, "Size"), 0, 3);
        }
        else
        {
            At(row, (UIElement)name, 0, 0);
            At(row, Text(date, 11.5, color), 0, 1);
            At(row, Text(kind, 11.5, color), 0, 2);
            At(row, size is UIElement visual ? visual : Text((string)size, 11.5, color), 0, 3);
        }
        return row;
    }

    Button SortHeading(string label, string sort)
    {
        var direction = CurrentExplorerView.Sort == sort ? (FileSortDescending ? "  ▾" : "  ▴") : "";
        var button = ButtonFor(Text(label + direction, 11.5, Violet, FontWeights.SemiBold), () =>
            SetSort(sort, CurrentExplorerView.Sort == sort ? !FileSortDescending : null, () => RenderContent(keepCount: true)));
        button.Padding = Box(0, 1);
        button.MinWidth = 0;
        button.MinHeight = 18;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        return button;
    }

    // Base view dimensions are in device-independent pixels. Width or height can be left to the layout.
    static (double width, double height, double iconSize) FileTileDimensions(string layout, bool folder)
    {
        // Explorer's Extra large icons are 256 physical pixels at any display scale.
        var extraLarge = 256 / Native.SystemDpiScale;
        return layout switch
        {
            // Measured against Explorer at 150%: items repeat every 78 (Medium) and 112 (Large) DIP; 10 of that is spacing.
            "Extra large icons" => (extraLarge + 12.6, double.NaN, extraLarge),
            "Large icons" => (102d, double.NaN, 96d),
            "Medium icons" => (68d, double.NaN, 48d),
            "Small icons" => (double.NaN, 26d, 20d),
            "List" => (double.NaN, 32d, 16d),
            "Tiles" => (250d, 78d, 48d),
            "Content" => (double.NaN, 67.3, 32d),
            _ => (double.NaN, 31.3, 16d)
        };
    }

    static bool UsesArtworkTiles(string layout, bool isDrive) =>
        !isDrive && layout is ("Extra large icons" or "Large icons" or "Medium icons");

    // Width of a Small icons item: the longest name plus the icon, like Explorer's column. Set when a folder is laid out.
    double smallIconWidth = 220;

    double NameWidth(IEnumerable<FileEntry> entries, double fontSize)
    {
        var width = 0d;
        foreach (var entry in entries.OrderByDescending(entry => entry.Name.Length).Take(24))
        {
            var probe = new TextBlock { Text = DisplayFileName(entry), FontSize = fontSize, FontWeight = FontWeights.SemiBold };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            width = Math.Max(width, probe.DesiredSize.Width);
        }
        return Math.Clamp(width + 36, 110, 250) + (prefs.ShowItemCheckBoxes ? 21 : 0);
    }

    Border FileTileVisual(FileEntry entry, string layout, bool isDrive)
    {
        if (layout == "List") return BrowserListRow(entry, isDrive);
        var accent = isDrive ? DriveIconTone(entry.Path) : FileAccent(entry);
        var (width, height, iconSize) = FileTileDimensions(layout, entry.Folder);
        var windowsIconGrid = UsesWindowsIconGrid(layout, isDrive);
        if (windowsIconGrid) width = WindowsIconTileWidth(layout, iconSize);
        if (layout == "Small icons") width = smallIconWidth;
        var useBackdrop = !FollowsWindowsAppearance && UsesArtworkTiles(layout, isDrive);
        var driveLayout = isDrive ? LargerDriveCardLayout(layout) : null;
        if (driveLayout != null) (width, height) = (driveLayout.Width, driveLayout.Height);
        var panel = isDrive && (layout == "Tiles" || driveLayout != null) ? BuildDriveCapacityCard(entry, selectable: true, layout: driveLayout) :
            useBackdrop ? FileBackdrop(entry, width, iconSize) :
            Pill(FileTileContent(entry, layout, isDrive, iconSize), Clear, layout == "Details" ? 6 : 9,
                windowsIconGrid ? Box(4, 4) : Box(layout == "Details" ? 10 : 7, 3), Clear);
        if (panel is not DriveCapacityCard && panel.Child is FrameworkElement artwork)
            UseItemAccent(panel, panel is MaterialTile tile ? tile.Artwork : artwork, accent);
        panel.Width = width;
        panel.Height = double.NaN;
        if (!useBackdrop && !double.IsNaN(height)) panel.MinHeight = height;
        // Explorer leaves about 4 DIP between items.
        var spacing = prefs.WiderItems ? 5 : 2;
        panel.Margin = new Thickness(0, spacing, double.IsNaN(width) ? 0 : spacing * 2, spacing);
        // Icon views: names are shown in full, so items with short names keep their own height instead of stretching
        // to the row's longest name, and every icon starts on the same top line.
        if (windowsIconGrid || useBackdrop) panel.VerticalAlignment = VerticalAlignment.Top;
        if (windowsIconGrid)
        {
            AutomationProperties.SetName(panel, entry.Name);
            panel.ToolTip = entry.Name + Environment.NewLine + entry.Path;
        }
        if (layout == "Tiles" && !isDrive && !FollowsWindowsAppearance) MakeCard(panel, entry);
        return panel;
    }

    Border FileTile(FileEntry entry, string layout, bool isDrive)
    {
        var panel = FileTileVisual(entry, layout, isDrive);
        ApplyCompactSpacing(panel, layout);
        AttachSlowClickRename(panel, entry.Path);
        AddCloudBadge(panel, entry, layout);
        AddFileSelectionCheckBox(panel, entry, panel is DriveCapacityCard || layout is "Extra large icons" or "Large icons" or "Medium icons");
        // Each item is drawn once into a bitmap and then only moved. Redrawing every tile's vector artwork on each frame
        // held scrolling to 8 to 30 frames per second; cached, it keeps up with a 144 Hz display.
        panel.CacheMode = new BitmapCache(Native.SystemDpiScale);
        panel.Cursor = Cursors.Hand;
        panel.Focusable = true;
        panel.Tag = entry.Path;
        panel.DataContext = entry;
        if (!UsesWindowsIconGrid(layout, isDrive))
        {
            panel.ToolTip = layout is "Extra large icons" or "Large icons" or "Medium icons" ? entry.Name + Environment.NewLine + entry.Path : entry.Path;
            AutomationProperties.SetName(panel, DisplayFileName(entry));
        }
        if (entry.Hidden) AutomationProperties.SetItemStatus(panel, "Hidden");
        panel.ContextMenu = fileItemMenu ??= ItemMenu();
        panel.ContextMenuOpening += (_, _) => { if (!selection.Contains(entry.Path)) SelectItem(entry.Path, ModifierKeys.None); };
        panel.GotKeyboardFocus += (_, _) => focusedFile = entry.Path;
        panel.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) OpenPath(entry.Path);
            else
            {
                Keyboard.Focus(panel);
                itemSelectionModifiers = Keyboard.Modifiers & SelectionModifiers;
                deferItemSelection = selection.Contains(entry.Path) &&
                    (itemSelectionModifiers == ModifierKeys.Control ||
                     itemSelectionModifiers == ModifierKeys.None && selection.Count > 1);
                if (!deferItemSelection) SelectItem(entry.Path, itemSelectionModifiers);
                dragStart = e.GetPosition(root);
                dragItem = entry.Path;
                panel.CaptureMouse();
            }
            e.Handled = true;
        };
        panel.MouseMove += (_, e) => BeginDrag(panel, entry.Path, e);
        panel.MouseLeftButtonUp += (_, _) =>
        {
            if (dragItem != entry.Path) return;
            dragItem = null;
            if (deferItemSelection) SelectItem(entry.Path, itemSelectionModifiers);
            if (panel.IsMouseCaptured) panel.ReleaseMouseCapture();
        };
        panel.LostMouseCapture += (_, _) =>
        {
            if (dragItem == entry.Path) dragItem = null;
        };
        if (entry.Folder)
        {
            ConfigureDrop(panel, () => entry.Path);
            AddMiddleClickFolderGesture(panel, entry.Path);
        }
        panel.KeyDown += (_, e) => { if (e.Key == Key.Enter) { OpenPath(entry.Path); e.Handled = true; } };
        panel.MouseEnter += (_, _) => PaintSelection(panel, entry.Path, true);
        panel.MouseLeave += (_, _) => PaintSelection(panel, entry.Path, false);
        if (Location != Home) drawnItems[entry.Path] = panel;
        else if (!drawnItems.TryAdd(entry.Path, panel)) repeatedHomeTiles.Add(panel);
        return panel;
    }

    static Brush FileAccent(FileEntry entry)
    {
        if (entry.Folder) return ThemeColors.IconBrush("#D3A3FF", "#F7C47C");
        return Path.GetExtension(entry.Path).ToLowerInvariant() switch
        {
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => ThemeColors.IconBrush("#F4B877", "#FFB477"),
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".svg" or ".ico" => ThemeColors.IconBrush("#A6B9FF", "#89E9B5"),
            ".mp4" or ".mov" or ".mkv" or ".webm" or ".avi" => ThemeColors.IconBrush("#A6B9FF", "#FF9ED1"),
            ".mp3" or ".m4a" or ".wav" or ".flac" or ".ogg" => ThemeColors.IconBrush("#A6B9FF", "#C7AEFF"),
            ".pdf" => ThemeColors.IconBrush("#A6B9FF", "#FF9EAA"),
            ".exe" or ".msi" or ".msix" => ThemeColors.IconBrush("#A6B9FF", "#89DFFF"),
            ".txt" or ".md" or ".docx" or ".odt" => ThemeColors.IconBrush("#A6B9FF", "#91CCFF"),
            ".csv" or ".xlsx" or ".ods" => ThemeColors.IconBrush("#A6B9FF", "#89E4C5"),
            _ => ThemeBrush("#A6B9FF")
        };
    }

    // Long names wrap and are never cut off. WPF only wraps at spaces, so unbroken names get break
    // opportunities (zero-width spaces) after separators and every few characters. Display only.
    internal static string Breakable(string name)
    {
        var text = new System.Text.StringBuilder(name.Length + 8);
        var run = 0;
        foreach (var letter in name)
        {
            text.Append(letter);
            run = char.IsWhiteSpace(letter) ? 0 : run + 1;
            if (letter is '_' or '-' or '.' or '(' or ')' or '[' or ']' || run >= 14) { text.Append('​'); run = 0; }
        }
        return text.ToString();
    }

    FrameworkElement FileTileContent(FileEntry entry, string layout, bool isDrive, double iconSize)
    {
        var graphic = isDrive ? DriveTileGraphic(entry.Path, iconSize) :
            CompactEntryGraphic(entry, iconSize, thumbnails: true);
        if (UsesWindowsIconGrid(layout, isDrive)) return WindowsIconTileContent(entry, graphic, iconSize);
        var name = Text(Breakable(DisplayFileName(entry)), 12, entry.Hidden ? HiddenItemForeground : Ink,
            FollowsWindowsAppearance ? FontWeights.Normal : FontWeights.SemiBold);
        name.Tag = NameTag;
        name.Margin = Box(8, 0);
        name.TextWrapping = TextWrapping.Wrap;
        FrameworkElement content;
        if (layout is "Extra large icons" or "Large icons" or "Medium icons")
        {
            var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            graphic.HorizontalAlignment = HorizontalAlignment.Center;
            column.Children.Add(graphic);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.Margin = new Thickness(5, 5, 5, 3);
            column.Children.Add(name);
            if (isDrive) column.Children.Add(DriveMeter(entry, true));
            content = column;
        }
        else
        {
            var namePanel = Horizontal();
            Put(namePanel, graphic);
            if (layout is "Details" or "Content" or "Tiles")
            {
                var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                column.Children.Add(name);
                if (isDrive) column.Children.Add(DriveMeter(entry, layout == "Details"));
                else if (layout != "Details")
                {
                    // Tiles and Content list the type first and the size below it, as Explorer does.
                    var kind = Text(entry.Kind, 11, Muted);
                    kind.Margin = new Thickness(8, 2, 0, 0);
                    kind.TextTrimming = TextTrimming.CharacterEllipsis;
                    column.Children.Add(kind);
                    var info = Text(entry.Folder ? "…" : SizeText(entry.Bytes), 11, Muted);
                    if (entry.Folder) BindFolderMetrics(info, entry, info);
                    info.Margin = new Thickness(8, 1, 0, 0);
                    column.Children.Add(info);
                }
                Put(namePanel, column);
            }
            else
            {
                // Small icons, as in Explorer: the icon and the name on one line, in even columns; long names end in "…"
                // and show in full in the tooltip.
                var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                if (!isDrive)
                {
                    name.Text = DisplayFileName(entry);
                    name.TextWrapping = TextWrapping.NoWrap;
                    name.TextTrimming = TextTrimming.CharacterEllipsis;
                    name.Margin = new Thickness(7, 0, 4, 0);
                }
                column.Children.Add(name);
                if (isDrive) column.Children.Add(DriveMeter(entry, true));
                Put(namePanel, column);
            }
            if (layout == "Details")
            {
                namePanel.Margin = new Thickness(0, 0, 12, 0);
                var bytes = Text(entry.Folder ? "…" : SizeText(entry.Bytes), 11.5, Muted);
                if (entry.Folder) BindFolderMetrics(bytes, entry, bytes);
                content = DetailsRow(entry, namePanel, bytes);
            }
            else content = namePanel;
        }
        return content;
    }

    void PaintSelection(Border panel, string path, bool hovered) => PaintSelectionState(panel, selection.Contains(path), hovered);

    // Tiles view: every file and folder sits on its own card, tinted by the active material and tile style, with an
    // accent bar in the item's colour. Hover and selection take over the card's fill and edge.
    internal const string CardUid = "fylr-card";

    static void MakeCard(Border card, FileEntry entry)
    {
        var inner = card.Child;
        card.Child = null;
        var bar = new Border
        {
            Width = 4, CornerRadius = new CornerRadius(2), Background = entry.Hidden ? HiddenItemForeground : FileAccent(entry),
            Margin = new Thickness(0, 6, 10, 6), VerticalAlignment = VerticalAlignment.Stretch
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(bar, 0);
        grid.Children.Add(bar);
        if (inner != null) { Grid.SetColumn(inner, 1); grid.Children.Add(inner); }
        card.Child = grid;
        card.CornerRadius = new CornerRadius(12);
        card.BorderThickness = new Thickness(1);
        card.Padding = new Thickness(7, 3, 9, 3);
        card.Margin = new Thickness(0, 4, 8, 4);
        card.Uid = CardUid;
        if (inner is FrameworkElement artwork && !entry.Hidden && !WindowsAppearance.Active && !SystemParameters.HighContrast)
        {
            var fallback = FileAccent(entry);
            IconAccent.Observe(card, artwork, fallback is SolidColorBrush color ? color.Color : Colors.Silver,
                tone => bar.Background = IconAccent.Brush(tone));
        }
        PaintCard(card);
    }

    // At rest a Tiles card is clear, like items in the other views; the icon-coloured fill, edge and glow appear only on
    // hover and selection. (Drive cards in This PC keep their own bordered style.)
    static void PaintCard(Border card)
    {
        card.Background = Clear;
        card.BorderBrush = Clear;
    }

    static void PaintSelectionState(Border panel, bool selected, bool hovered)
    {
        if (ItemAccents.TryGetValue(panel, out var accent))
            (accent.Selected, accent.Hovered) = (selected, hovered);
        if (selectionBoxes.TryGetValue(panel, out var box)) box.IsChecked = selected;
        if (panel is DriveCapacityCard drive)
        {
            PaintDriveCapacityCard(drive, selected, hovered);
            return;
        }
        if (panel is MaterialTile tile)
        {
            tile.Highlight(selected, hovered);
            // Keep the full item fill and border visible as well as the artwork contour.
        }
        if (!selected && !hovered)
        {
            if (panel.Uid == CardUid) { PaintCard(panel); GlowCard(panel, false, false); return; }
            panel.Background = Clear;
            panel.BorderBrush = Clear;
            return;
        }
        ApplyItemAccent(panel, panel, selected);
        if (panel.Uid == CardUid) GlowCard(panel, selected, hovered);
    }

    void RefreshSelection()
    {
        paintedSelection.RemoveWhere(path =>
        {
            if (selection.Contains(path)) return false;
            if (drawnItems.TryGetValue(path, out var panel)) PaintSelectionState(panel, false, panel.IsMouseOver);
            return true;
        });
        // A single click only visits the selection. Select All in a large folder only visits the loaded page.
        IEnumerable<string> candidates = selection.Count <= drawnItems.Count ? selection : drawnItems.Keys;
        foreach (var path in candidates)
        {
            if (selection.Contains(path) && drawnItems.TryGetValue(path, out var panel) && paintedSelection.Add(path))
                PaintSelectionState(panel, true, panel.IsMouseOver);
        }
        foreach (var tile in repeatedHomeTiles)
            if (tile.Tag is string path) PaintSelection(tile, path, tile.IsMouseOver);
        (splitOwner ?? this).UpdateExplorerCommandStates();
        if (selection.Count > 0) status.Text = SelectionStatusText();
        else if (!toastTimer.IsEnabled) status.Text = defaultStatus;
        UpdatePreview();
    }

    FrameworkElement IconVisual(string path, string glyph, double size, Brush color)
    {
        if (prefs.Icons.TryGetValue(path, out var icon) && Bitmap(icon, 128) is { } picture)
            return new Image { Source = picture, Width = size + 3, Height = size + 3, Stretch = Stretch.Uniform };
        return Glyph(glyph, size, color);
    }

    FrameworkElement DriveMeter(FileEntry entry, bool compact)
    {
        var section = new StackPanel { Margin = new Thickness(8, 2, 5, 0), MaxWidth = compact ? 225 : double.PositiveInfinity };
        var owner = drives.Find(d => string.Equals(d.Name, entry.Path, StringComparison.OrdinalIgnoreCase));
        var (total, free) = Space(owner);
        section.Children.Add(Text(total == 0 ? "Storage unavailable" : $"{SizeText(free)} free of {SizeText(total)}", 9, Muted));
        section.Children.Add(DriveCapacityBar(total, free, 4));
        return section;
    }

    static BitmapSource? Bitmap(string path, int width, bool capLongestEdge = false)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (Path.GetExtension(path).Equals(".ico", StringComparison.OrdinalIgnoreCase))
            {
                var frame = new IconBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad)
                    .Frames.MaxBy(x => x.PixelWidth);
                if (frame == null) return null;
                frame.Freeze();
                return frame;
            }
            var decodeWidth = width;
            var decodeHeight = 0;
            if (capLongestEdge && width > 0)
            {
                var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand).Frames[0];
                decodeWidth = frame.PixelWidth >= frame.PixelHeight && frame.PixelWidth > width ? width : 0;
                decodeHeight = frame.PixelHeight > frame.PixelWidth && frame.PixelHeight > width ? width : 0;
                stream.Position = 0;
            }
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = decodeWidth;
            bitmap.DecodePixelHeight = decodeHeight;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
            or System.Runtime.InteropServices.COMException or ArgumentException or FormatException or InvalidOperationException or OverflowException)
        { return null; }
    }

    static bool IsImage(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".webp" or ".ico";
    static bool IsText(string path) => Path.GetExtension(path).ToLowerInvariant() is ".txt" or ".md" or ".csv" or ".log" or ".json" or ".xml" or ".ini" or ".yaml" or ".yml" or ".rs" or ".cs" or ".js" or ".css" or ".html" or ".ps1";
    static bool IsVideo(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".wmv" or ".avi" or ".mov" or ".m4v" or ".mpg" or ".mkv" or ".webm";
    static bool IsZip(string path) => Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);

    Task<ImageSource?> GetThumb(FileEntry entry) => thumbnails.GetOrAdd(entry.Path, _ => new Lazy<Task<ImageSource?>>(() => PreviewWork<ImageSource?>(() =>
    {
        try
        {
            if (entry.Folder)
            {
                foreach (var item in Directory.EnumerateFiles(entry.Path, "*", VisiblePreviewFiles).Where(ShowInFolderPreview).Take(48))
                {
                    ImageSource? preview = IsImage(item) ? Bitmap(item, 240) ?? Native.Thumbnail(item, 240)
                        : IsVideo(item) || HasExtension(item, ".pdf") ? Native.Thumbnail(item, 240) : null;
                    if (preview != null) return preview;
                }
                return null;
            }
            if (HasExtension(entry.Path, ".ico")) return null;
            if (IsImage(entry.Path)) return Bitmap(entry.Path, 380) ?? Native.Thumbnail(entry.Path, 320);
            return IsVideo(entry.Path) || Path.GetExtension(entry.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? Native.Thumbnail(entry.Path, 320) : null;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { return null; }
    }))).Value;

    Task<string> GetGlimpse(FileEntry entry) => glimpses.GetOrAdd(entry.Path, _ => new Lazy<Task<string>>(() => PreviewWork(() =>
    {
        try
        {
            if (entry.Folder) return string.Join("\n", Directory.EnumerateFileSystemEntries(entry.Path, "*", VisiblePreviewFiles)
                .Where(ShowInFolderPreview).Take(9).Select(Path.GetFileName));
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

    void SetPreviewPane(bool show) => SetExplorerPane(previewEnabled: show, detailsEnabled: false);

    void SetExplorerPane(bool previewEnabled, bool detailsEnabled)
    {
        showExplorerDetails = detailsEnabled;
        previewPaneEnabled = previewEnabled;
        prefs.Preview = previewEnabled;
        if (previewPaneSetting != null) previewPaneSetting.IsChecked = previewEnabled;
        UpdatePreview();
        QueueWindowLayoutCapture();
    }

    void UpdatePreview()
    {
        if (previewBorder == null || previewPaneButton == null) return;
        (splitOwner ?? this).UpdateSharedPreviewButton();
        var showControls = CanShowExplorerPane;
        var enabled = IsPreviewPaneEnabled;
        ShowPreviewPaneColumn((enabled || showExplorerDetails) && showControls);
        if ((!enabled && !showExplorerDetails) || !showControls) { CloseContentsListing(); preview.Content = null; return; }
        FileEntry? entry = null;
        if (selection.Count == 1)
        {
            var path = selection.First();
            entry = drawnItems.TryGetValue(path, out var tile) && tile.DataContext is FileEntry item ? item : ReadItem(path);
        }
        if (showExplorerDetails)
        {
            ShowExplorerDetails(entry);
            return;
        }
        if (entry is { Folder: true })
        {
            ShowContentsListing(entry);
            return;
        }
        CloseContentsListing();
        var pane = new StackPanel();
        pane.Children.Add(Text("Preview", 16, Violet, FontWeights.SemiBold));
        if (entry == null)
        {
            var hint = Text("Select a single file or folder to see its preview.", 12, Muted);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(0, 10, 0, 0);
            pane.Children.Add(hint);
            preview.Content = pane;
            return;
        }
        var title = Text(entry.Name, 18, Ink, FontWeights.SemiBold);
        title.Margin = new Thickness(0, 10, 0, 6);
        title.TextWrapping = TextWrapping.Wrap;
        pane.Children.Add(title);
        pane.Children.Add(Text(entry.Kind + (entry.Folder ? "" : "  ·  " + SizeText(entry.Bytes)), 11.5, Muted));
        StackPanel? infoHost = null;
        var open = Capsule("\uE8A7", "Quick view", () =>
        {
            if (!IsVideo(entry.Path)) { QuickView(entry.Path); return; }
            if (infoHost == null) { infoHost = new StackPanel(); pane.Children.Add(infoHost); }
            PlayInfoMedia(entry.Path, infoHost, true);
        });
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Margin = new Thickness(0, 12, 0, 4);
        pane.Children.Add(open);
        preview.Content = pane;
        infoHost = AddInfoPreview(entry, pane);
    }
}

// Asking Windows about a drive can hang for seconds, or for a minute, when it is a disconnected network share, a sleeping
// USB disk or an empty card reader. Local fixed disks answer at once and are read directly as before. Any other drive gets a
// short time limit; if it has not answered, the window carries on with what is known about it and the answer is kept
// for the next time the drive is drawn.
static class DriveProbe
{
    internal readonly record struct State(bool Ready, string? Label, long Total, long Free, bool Failed = false, bool Pending = false);

    static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(250);
    static readonly ConcurrentDictionary<string, Task<State>> inFlight = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, (long ReadAt, State State)> answers = new(StringComparer.OrdinalIgnoreCase);

    static State Query(DriveInfo drive)
    {
        try
        {
            if (!drive.IsReady) return new(false, null, 0, 0);
            string? label = null;
            var failed = false;
            try { label = drive.VolumeLabel; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed = true; }
            long total = 0, free = 0;
            try { total = drive.TotalSize; free = drive.AvailableFreeSpace; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { total = free = 0; }
            return new(true, label, total, free, Failed: failed);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new(false, null, 0, 0, Failed: true); }
    }

    // A refresh asks the drives again (a card may have been inserted).
    internal static void Forget() => answers.Clear();

    internal static State Read(DriveInfo drive)
    {
        DriveType type;
        try { type = drive.DriveType; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new(false, null, 0, 0, Failed: true); }
        if (type is DriveType.Fixed or DriveType.Ram) return Query(drive);

        var name = drive.Name;
        // A slow drive's last answer stands in for a few seconds, so drawing it again does not wait again.
        if (answers.TryGetValue(name, out var known) && Environment.TickCount64 - known.ReadAt < 5_000) return known.State;
        if (inFlight.TryGetValue(name, out var running) && !running.IsCompleted)
            return known.ReadAt != 0 ? known.State with { Pending = true } : new(false, null, 0, 0, Pending: true);
        var probe = Task.Run(() => Query(drive));
        inFlight[name] = probe;
        _ = probe.ContinueWith(done =>
        {
            inFlight.TryRemove(new KeyValuePair<string, Task<State>>(name, done));
            if (done.IsCompletedSuccessfully) answers[name] = (Environment.TickCount64, done.Result);
        }, TaskScheduler.Default);
        try { if (probe.Wait(Patience)) return probe.Result; }
        catch (AggregateException) { return new(false, null, 0, 0, Failed: true); }
        return known.ReadAt != 0 ? known.State with { Pending = true } : new(false, null, 0, 0, Pending: true);
    }
}

