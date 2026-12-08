using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    readonly StackPanel addressCrumbs = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    Grid? addressHost;
    ScrollViewer? addressBreadcrumbView;
    Button? addressLocationButton;
    const string AddressChevronRight = "\uE76C", AddressChevronDown = "\uE70D";

    void BeginAddressEdit(bool selectAll)
    {
        var alreadyFocused = address.IsKeyboardFocusWithin;
        folderCapacity.Visibility = Visibility.Collapsed;
        if (addressBreadcrumbView != null) addressBreadcrumbView.Visibility = Visibility.Collapsed;
        address.Visibility = Visibility.Visible;
        if (address.IsReadOnly)
        {
            address.IsReadOnly = false;
            address.Text = WindowsLocationPath(Location) ?? (Location.StartsWith('@') ? "" : Location);
        }
        address.Focus();
        if (selectAll) address.SelectAll();
        else address.CaretIndex = address.Text.Length;
        if (alreadyFocused) addressHistory?.Show();
    }

    bool IsAddressBreadcrumbButton(DependencyObject? element) => IsBreadcrumbButton(addressCrumbs, element);

    static bool IsBreadcrumbButton(StackPanel crumbs, DependencyObject? element)
    {
        while (element != null && element != crumbs)
        {
            if (element is Button button && crumbs.Children.Contains(button)) return true;
            element = element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    void RefreshAddressBreadcrumbs()
    {
        FillAddressBreadcrumbs(addressCrumbs, Location, destination => Navigate(destination), item =>
        {
            if (item.IsArchive && IsZip(item.Path) && NavigateWindowsLocation(item.Path)) return;
            OpenPath(item.Path);
        }, allowBrowserGestures: true);
    }

    void FillAddressBreadcrumbs(StackPanel crumbs, string location, Action<string> navigate,
        Action<BreadcrumbBranchEntry> openItem, bool allowBrowserGestures, Func<BreadcrumbBranchEntry, bool>? canOpenItem = null)
    {
        crumbs.Children.Clear();
        if (location == ThisPc)
        {
            AddBreadcrumb("This PC", ThisPc, hasBranch: true);
            return;
        }
        var windowsPath = WindowsLocationPath(location);
        var path = windowsPath ?? (Path.IsPathFullyQualified(location) ? location : null);
        if (path == null || !Path.IsPathFullyQualified(path))
        {
            crumbs.Children.Add(Text(LabelFor(location), 12, Ink, FontWeights.SemiBold));
            return;
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root)) return;
            AddBreadcrumb("This PC", ThisPc, hasBranch: true);
            AddBreadcrumb(LabelFor(root), root, hasBranch: true);
            var current = root;
            foreach (var part in fullPath[root.Length..].Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                var isShellFile = windowsPath != null && current.Equals(fullPath, StringComparison.OrdinalIgnoreCase);
                AddBreadcrumb(part, isShellFile ? location : current, hasBranch: !isShellFile);
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            crumbs.Children.Clear();
            crumbs.Children.Add(Text(path, 12, Ink, FontWeights.SemiBold));
        }

        void AddBreadcrumb(string label, string destination, bool hasBranch)
        {
            var button = ButtonFor(Text(label, 12, Ink, FontWeights.SemiBold), () => navigate(destination), "Go to " + label);
            button.Padding = new Thickness(6, 3, 6, 3);
            button.Margin = new Thickness(0);
            button.MinHeight = 28;
            button.MinWidth = 0;
            button.Background = Brushes.Transparent;
            button.BorderBrush = Brushes.Transparent;
            button.ToolTip = destination == ThisPc ? label : WindowsLocationPath(destination) ?? destination;
            if (allowBrowserGestures)
            {
                AddMiddleClickFolderGesture(button, destination);
                if (hasBranch && destination != ThisPc) ConfigureDrop(button, () => Directory.Exists(destination) ? destination : null);
            }
            crumbs.Children.Add(button);
            if (hasBranch) crumbs.Children.Add(BreadcrumbBranchButton(label, destination, navigate, openItem, allowBrowserGestures, canOpenItem));
        }
    }

    Button BreadcrumbBranchButton(string label, string destination, Action<string> navigate, Action<BreadcrumbBranchEntry> openItem,
        bool allowBrowserGestures, Func<BreadcrumbBranchEntry, bool>? canOpenItem)
    {
        var icon = Glyph(AddressChevronRight, 9, Muted);
        var button = ButtonFor(icon, () => { }, "Browse " + label);
        button.Width = 21;
        button.MinWidth = 0;
        button.Height = 28;
        button.Margin = new Thickness(0);
        button.Padding = new Thickness(0);
        button.Background = Brushes.Transparent;
        button.BorderBrush = Brushes.Transparent;
        AutomationProperties.SetHelpText(button, "Open folders and archives in " + label);
        SetDropdown(button, []);
        var menu = button.ContextMenu!;
        menu.MaxHeight = 340;
        menu.MinWidth = 180;
        AutomationProperties.SetName(menu, label + " folders and archives");
        SetAddressChevron(menu, icon);
        if (allowBrowserGestures && destination != ThisPc) ConfigureDrop(button, () => Directory.Exists(destination) ? destination : null);
        CancellationTokenSource? load = null;
        menu.Closed += (_, _) => load?.Cancel();
        button.Unloaded += (_, _) => { menu.IsOpen = false; load?.Cancel(); };
        menu.Opened += (_, _) =>
        {
            load?.Cancel();
            menu.Items.Clear();
            if (destination == ThisPc)
            {
                foreach (var drive in drives)
                {
                    var root = drive.Name;
                    menu.Items.Add(MenuAction(LabelFor(root), () => navigate(root), null, "\uEDA2"));
                }
                if (menu.Items.Count == 0) menu.Items.Add(BranchMessage("No drives"));
                return;
            }
            var request = load = new CancellationTokenSource();
            menu.Items.Add(BranchMessage("Loading…"));
            _ = PopulateBranch(request, CurrentFileVisibility);
        };
        menu.Items.Add(BranchMessage("Loading…"));
        return button;

        async Task PopulateBranch(CancellationTokenSource request, ExplorerFileVisibility visibility)
        {
            BreadcrumbBranchEntry[] items;
            var inaccessible = false;
            try
            {
                items = await Task.Run(() => ReadBreadcrumbBranch(destination, visibility, request.Token), request.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { items = []; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                inaccessible = true;
                items = [];
            }
            await Dispatcher.InvokeAsync(() =>
            {
                var active = ReferenceEquals(load, request) && !request.IsCancellationRequested && menu.IsOpen;
                if (ReferenceEquals(load, request)) load = null;
                request.Dispose();
                if (!active) return;
                menu.Items.Clear();
                foreach (var item in items)
                {
                    var child = MenuAction(item.Name, () => openItem(item), null, item.IsArchive ? "\uF012" : "\uE8B7");
                    child.IsEnabled = canOpenItem?.Invoke(item) != false;
                    child.ToolTip = item.Path;
                    AutomationProperties.SetName(child, item.Name);
                    if (FollowsWindowsAppearance && !item.IsArchive) child.Icon = WindowsItemGraphic(item.Path, 15, folder: true);
                    if (item.Hidden)
                    {
                        child.Foreground = HiddenItemForeground;
                        if (child.Icon is FrameworkElement icon) FadeHiddenArtwork(icon, true);
                        AutomationProperties.SetItemStatus(child, "Hidden");
                    }
                    menu.Items.Add(child);
                }
                if (menu.Items.Count == 0) menu.Items.Add(BranchMessage(inaccessible ? "Cannot read this folder" : "No folders or archives"));
            });
        }
    }

    static MenuItem BranchMessage(string label) => new() { Header = label, IsEnabled = false };

    sealed record BreadcrumbBranchEntry(string Path, string Name, bool IsArchive, bool Hidden);

    static BreadcrumbBranchEntry[] ReadBreadcrumbBranch(string path, ExplorerFileVisibility visibility, CancellationToken cancellation)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = false,
            AttributesToSkip = visibility.AttributesToSkip,
        };
        var entries = new List<BreadcrumbBranchEntry>();
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
        {
            cancellation.ThrowIfCancellationRequested();
            var attributes = entry.Attributes;
            if (!visibility.Includes(attributes)) continue;
            var hidden = attributes.HasFlag(FileAttributes.Hidden);
            if (entry is DirectoryInfo) entries.Add(new BreadcrumbBranchEntry(entry.FullName, entry.Name, false, hidden));
            else if (IsZip(entry.Name) || IsTar(entry.Name) || Path.GetExtension(entry.Name).ToLowerInvariant() is ".rar" or ".7z" or ".gz")
                entries.Add(new BreadcrumbBranchEntry(entry.FullName, entry.Name, true, hidden));
        }
        return entries.OrderBy(entry => entry.IsArchive).ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    static void SetAddressChevron(ContextMenu menu, TextBlock icon)
    {
        icon.Text = AddressChevronRight;
        menu.Opened += (_, _) => icon.Text = AddressChevronDown;
        menu.Closed += (_, _) => icon.Text = AddressChevronRight;
    }

    Button AddressLocationButton()
    {
        var button = IconButton("\uE8B7", "Browse locations", () => { });
        var icons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        icons.Children.Add(new TextBlock
        {
            Text = "\uE8B7", FontFamily = IconFont, FontSize = 14, Foreground = ThemeBrush("#70D1C1"),
            VerticalAlignment = VerticalAlignment.Center
        });
        var chevron = new TextBlock
        {
            FontFamily = IconFont, FontSize = 8, Foreground = Muted,
            Margin = new Thickness(3, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center
        };
        icons.Children.Add(chevron);
        button.Content = icons;
        button.Width = 43;
        button.Height = 39;
        button.Padding = new Thickness(4, 0, 4, 0);
        button.Margin = new Thickness(0, 0, 4, 0);
        SetDropdown(button, AddressLocationItems());
        SetAddressChevron(button.ContextMenu!, chevron);
        addressLocationButton = button;
        return button;
    }

    IEnumerable<MenuItem> AddressLocationItems()
    {
        var items = new List<MenuItem>
        {
            MenuAction("Desktop", () => Navigate(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)), null, "\uE8FC"),
            MenuAction("Home", () => Navigate(Home), null, "\uE80F"),
            MenuAction("Documents", () => Navigate(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)), null, "\uE8A5"),
            MenuAction("Downloads", () =>
            {
                if (Native.KnownFolder("374DE290-123F-4565-9164-39C4925E467B") is { Length: > 0 } downloads) Navigate(downloads);
            }, null, "\uE896"),
            MenuAction("Music", () => Navigate(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)), null, "\uE8D6"),
            MenuAction("Pictures", () => Navigate(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)), null, "\uEB9F"),
            MenuAction("Videos", () => Navigate(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)), null, "\uE714"),
            MenuAction("This PC", OpenThisPc, null, "\uEDA2"),
            MenuAction("Favourites", () => Navigate(Favorites), null, "\uE734"),
            MenuAction("Recent", () => Navigate(Recent), null, "\uE823"),
            MenuAction("Network", () => Navigate(Network), null, "\uE968")
        };
        foreach (var drive in drives)
        {
            var root = drive.Name;
            items.Add(MenuAction(LabelFor(root), () => Navigate(root), null, "\uEDA2"));
        }
        foreach (var location in WindowsLocations)
            items.Add(MenuAction(location.Label, () => Navigate(WindowsLocationPrefix + location.Path), null, location.Glyph));
        return items;
    }

    void RememberPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        string fullPath;
        try { fullPath = Path.GetFullPath(path); }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return; }
        prefs.PathHistory.RemoveAll(item => string.Equals(item, fullPath, StringComparison.OrdinalIgnoreCase));
        prefs.PathHistory.Insert(0, fullPath);
        if (prefs.PathHistory.Count > 40) prefs.PathHistory.RemoveRange(40, prefs.PathHistory.Count - 40);
        Save();
    }
}
