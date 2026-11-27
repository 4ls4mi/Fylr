using System;
using System.Windows;
using System.Windows.Controls;

namespace Fylr;

sealed class AdaptiveTilePanel(double preferredWidth, double aspectRatio, double gap) : Panel
{
    (int Columns, Size Tile) Fit(double width)
    {
        if (!double.IsFinite(width)) width = preferredWidth;
        var columns = Math.Max(1, (int)Math.Floor((width + gap) / (preferredWidth + gap)));
        var tileWidth = Math.Max(0, (width - (columns - 1) * gap) / columns);
        return (columns, new Size(tileWidth, tileWidth * aspectRatio));
    }

    protected override Size MeasureOverride(Size available)
    {
        var (columns, tile) = Fit(available.Width);
        foreach (UIElement child in InternalChildren) child.Measure(tile);
        var rows = (InternalChildren.Count + columns - 1) / columns;
        return new Size(double.IsFinite(available.Width) ? available.Width : preferredWidth,
            rows == 0 ? 0 : rows * tile.Height + (rows - 1) * gap);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (columns, tile) = Fit(finalSize.Width);
        for (var index = 0; index < InternalChildren.Count; index++)
        {
            var left = index % columns * (tile.Width + gap);
            var top = index / columns * (tile.Height + gap);
            InternalChildren[index].Arrange(new Rect(new Point(left, top), tile));
        }
        return finalSize;
    }
}
