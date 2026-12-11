using System;
using System.Windows;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    bool UsesWindowsIconGrid(string layout, bool isDrive) =>
        FollowsWindowsAppearance && !isDrive && layout is ("Extra large icons" or "Large icons" or "Medium icons");

    static double WindowsIconTileWidth(string layout, double iconSize) => layout switch
    {
        "Medium icons" => 68,
        "Large icons" => 102,
        _ => Math.Max(150, iconSize + 12)
    };

    Grid WindowsIconTileContent(FileEntry entry, FrameworkElement graphic, double iconSize)
    {
        var scale = AppTypography.NormalizeScale(prefs.FontScale) / 100d;
        var nameLineHeight = Math.Ceiling(16 * scale);
        // Full names, as Explorer shows a selected item: the name wraps over as many lines as it needs and is never
        // clipped or cut with "…". Every item's icon and name start at the same top line, so rows stay level.
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(iconSize) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2 + Math.Ceiling(15 * scale)) });

        graphic.HorizontalAlignment = HorizontalAlignment.Center;
        graphic.VerticalAlignment = VerticalAlignment.Top;
        At(grid, graphic, 0, 0);

        var name = Text(Breakable(DisplayFileName(entry)), 12, entry.Hidden ? HiddenItemForeground : Ink);
        name.Tag = NameTag;
        name.TextAlignment = TextAlignment.Center;
        name.TextWrapping = TextWrapping.Wrap;
        name.LineHeight = nameLineHeight;
        name.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        name.Margin = new Thickness(1, 5, 1, 0);
        name.VerticalAlignment = VerticalAlignment.Top;
        At(grid, name, 1, 0);

        var size = Text(entry.Folder ? "…" : SizeText(entry.Bytes), 11, Muted);
        size.TextAlignment = TextAlignment.Center;
        size.VerticalAlignment = VerticalAlignment.Top;
        size.Margin = new Thickness(1, 2, 1, 0);
        At(grid, size, 2, 0);
        if (entry.Folder) BindFolderMetrics(grid, entry, size);
        return grid;
    }
}
