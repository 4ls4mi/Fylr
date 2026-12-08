using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    void RenderThisPc()
    {
        visible = [];
        var body = new StackPanel { Margin = new Thickness(14, 6, 14, 12) };
        var group = HomeDisclosure("ThisPcDrives", "Devices and drives", prefs.ThisPcDrivesExpanded, () =>
        {
            prefs.ThisPcDrivesExpanded = !prefs.ThisPcDrivesExpanded;
            Save();
            ApplyToBrowsers(window => window.ForEachExplorerPane(pane =>
            {
                if (pane != this && pane.Location == ThisPc) pane.RenderContent(keepCount: true);
            }));
        });
        group.Padding = new Thickness(5, 3, 8, 3);
        group.Margin = new Thickness(0, 0, 0, 5);
        group.MinHeight = 24;
        group.BorderThickness = new Thickness(0);
        group.Background = Clear;
        group.HorizontalAlignment = HorizontalAlignment.Left;
        body.Children.Add(group);
        if (prefs.ThisPcDrivesExpanded)
        {
            if (drives.Count == 0) body.Children.Add(Text("No drives are available", 12, Muted));
            else
            {
                var entries = drives.Select(drive => new FileEntry(drive.Name, LabelFor(drive.Name), true, 0, DateTime.MinValue, "Drive")).ToList();
                if (CurrentView == "Tiles")
                {
                    var tiles = new WrapPanel { Margin = new Thickness(4, 0, 0, 0) };
                    foreach (var entry in entries)
                    {
                        var tile = FileTile(entry, "Tiles", isDrive: true);
                        tile.Width = 230;
                        tile.MinHeight = 62;
                        tile.Margin = new Thickness(0, 0, 8, 4);
                        tiles.Children.Add(tile);
                    }
                    body.Children.Add(tiles);
                }
                else body.Children.Add(FileLayout(entries, CurrentView, driveCards: true));
            }
        }
        selection.RemoveWhere(path => !drawnItems.ContainsKey(path));
        keyboardRangeBase?.RemoveWhere(path => !drawnItems.ContainsKey(path));
        scroll.Content = body;
    }
}
