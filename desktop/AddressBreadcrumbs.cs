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
    readonly StackPanel addressCrumbs = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    Grid? addressHost;
    ScrollViewer? addressBreadcrumbView;
    Button? addressLocationButton;
    Button? addressHistoryButton;

    void BeginAddressEdit(bool selectAll)
    {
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
    }

    bool IsAddressBreadcrumbButton(DependencyObject? element)
    {
        while (element != null && element != addressCrumbs)
        {
            if (element is Button button && addressCrumbs.Children.Contains(button)) return true;
            element = VisualTreeHelper.GetParent(element);
        }
        return false;
    }

    void RefreshAddressBreadcrumbs()
    {
        addressCrumbs.Children.Clear();
        var path = WindowsLocationPath(Location);
        if (path == null && Directory.Exists(Location)) path = Location;
        if (path == null || !Path.IsPathFullyQualified(path))
        {
            addressCrumbs.Children.Add(Text(LabelFor(Location), 12, Ink, FontWeights.SemiBold));
            return;
        }

        AddBreadcrumb("This PC", () => OpenThisPc(), "Go to This PC");
        try
        {
            var fullPath = Path.GetFullPath(path);
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root)) return;
            AddBreadcrumbSeparator();
            AddBreadcrumb(LabelFor(root), () => Navigate(root), "Go to " + root);
            var current = root;
            foreach (var part in fullPath[root.Length..].Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                AddBreadcrumbSeparator();
                var target = current;
                AddBreadcrumb(part, () => Navigate(target), "Go to " + target);
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            addressCrumbs.Children.Clear();
            addressCrumbs.Children.Add(Text(path, 12, Ink, FontWeights.SemiBold));
        }

        void AddBreadcrumbSeparator() => addressCrumbs.Children.Add(Text("›", 13, Muted));

        void AddBreadcrumb(string label, Action action, string accessibleName)
        {
            var button = ButtonFor(Text(label, 12, Ink, FontWeights.SemiBold), action, accessibleName);
            button.Padding = new Thickness(6, 3, 6, 3);
            button.Margin = new Thickness(0);
            button.MinHeight = 28;
            button.MinWidth = 0;
            button.Background = Brushes.Transparent;
            button.BorderBrush = Brushes.Transparent;
            AutomationProperties.SetName(button, accessibleName);
            addressCrumbs.Children.Add(button);
        }
    }

    Button AddressLocationButton()
    {
        var button = IconButton("\uE8B7", "Browse locations", () => { });
        var icons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        icons.Children.Add(new TextBlock
        {
            Text = "\uE8B7", FontFamily = IconFont, FontSize = 14, Foreground = ThemeBrush(FoundryTheme.Copper),
            VerticalAlignment = VerticalAlignment.Center
        });
        icons.Children.Add(new TextBlock
        {
            Text = "\uE70D", FontFamily = IconFont, FontSize = 8, Foreground = Muted,
            Margin = new Thickness(3, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center
        });
        button.Content = icons;
        button.Width = 43;
        button.Height = 39;
        button.Padding = new Thickness(4, 0, 4, 0);
        button.Margin = new Thickness(0, 0, 4, 0);
        SetDropdown(button, AddressLocationItems());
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

    Button AddressHistoryButton()
    {
        var button = IconButton("\uE70D", "Show recent paths", () => { });
        button.Width = 28;
        button.Height = 32;
        button.Margin = new Thickness(3, 0, 2, 0);
        SetDropdown(button, []);
        button.ContextMenu!.Opened += (_, _) => PopulateAddressHistoryMenu(button.ContextMenu, path => Navigate(path));
        addressHistoryButton = button;
        return button;
    }

    void PopulateAddressHistoryMenu(ContextMenu? menu, Action<string> openPath)
    {
        if (menu == null) return;
        menu.Items.Clear();
        var paths = prefs.PathHistory.Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(18).ToArray();
        if (paths.Length == 0)
        {
            var empty = MenuAction("No recent paths", () => { }, null, "\uE823");
            empty.IsEnabled = false;
            menu.Items.Add(empty);
            return;
        }
        foreach (var path in paths)
            menu.Items.Add(MenuAction(path, () => openPath(path), null, "\uE8B7"));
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
