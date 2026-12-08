using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    bool showHomeShared;

    void AppendHomeFavouritesAndShared(StackPanel body)
    {
        body.Children.Add(HomeDisclosure("HomeFavouritesAndShared", "Favourites & shared", prefs.HomeFavouritesExpanded,
            () => { prefs.HomeFavouritesExpanded = !prefs.HomeFavouritesExpanded; Save(); }));
        if (!prefs.HomeFavouritesExpanded) return;
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 8) };
        var favorites = Capsule("\uE734", "Favourites", () => SetSharedMode(false));
        var shared = Capsule("\uE72D", "Shared", () => SetSharedMode(true));
        NeonChrome.SetSelected(favorites, !showHomeShared);
        NeonChrome.SetSelected(shared, showHomeShared);
        controls.Children.Add(favorites);
        controls.Children.Add(shared);
        body.Children.Add(controls);

        if (showHomeShared)
        {
            body.Children.Add(BuildHomeShares());
            return;
        }
        var shortcuts = prefs.Favorites.Select(ReadVisibleItem).OfType<FileEntry>().ToList();
        if (prefs.Group && shortcuts.Count > 0)
            foreach (var group in shortcuts.GroupBy(item => item.Kind)) AddFileGroup(body, "Favourites · " + group.Key, group.ToList());
        else if (shortcuts.Count > 0) body.Children.Add(FileLayout(shortcuts, CurrentView));
        else body.Children.Add(HomeEmpty("\uE734", "Pin the items you use most", "Right-click a file or folder to add it to your favourites."));

        void SetSharedMode(bool value)
        {
            if (showHomeShared == value) return;
            showHomeShared = value;
            RenderContent(keepCount: true, refreshCommands: false);
        }
    }

    FrameworkElement BuildHomeShares()
    {
        var rows = new StackPanel();
        var active = new List<LanShare>();
        ApplyToBrowsers(window => window.ForEachExplorerPane(pane => active.AddRange(pane.shares.Where(share => !share.Expired))));
        if (active.Count == 0) return HomeEmpty("\uE72D", "No active Fylr shares", "Share a file or folder over LAN to see it here.");
        foreach (var share in active)
        {
            var row = Horizontal();
            Put(row, Capsule("\uE8C8", "Copy link", () =>
            {
                if (share.Expired) { Notify("This share expired."); RefreshExplorerHomeViews(); }
                else CopyText(share.Url);
            }), Dock.Right);
            Put(row, Capsule("\uE711", "Stop sharing", () => { share.Dispose(); RefreshExplorerHomeViews(); }), Dock.Right);
            Put(row, Text(share.Name, 13, Ink));
            rows.Children.Add(row);
        }
        return rows;
    }

    FrameworkElement ExpandedHomeStorage()
    {
        if (drives.Count == 0) return EmptyState("\uEDA2", "No drives are available", "");
        const double preferredSlot = 310;
        const double minimumSlot = 235;
        var cards = new WrapPanel { ItemWidth = preferredSlot, Margin = new Thickness(0, 9, 0, 0) };
        cards.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged || e.NewSize.Width <= 0) return;
            int perRow = Math.Max(1, Math.Min(drives.Count, (int)(e.NewSize.Width / minimumSlot)));
            cards.ItemWidth = Math.Min(preferredSlot, Math.Floor(e.NewSize.Width / perRow));
        };
        foreach (var drive in drives) cards.Children.Add(DriveCard(drive));
        return cards;
    }
}
