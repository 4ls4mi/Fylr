using System;
using System.Windows;
using System.Windows.Controls;

namespace Fylr;

sealed class AdaptiveTilePanel : Panel
{
    public static readonly DependencyProperty PreferredWidthProperty = DependencyProperty.Register(
        "PreferredWidth", typeof(double), typeof(AdaptiveTilePanel), new FrameworkPropertyMetadata(141d));
    public static readonly DependencyProperty AspectRatioProperty = DependencyProperty.Register(
        "AspectRatio", typeof(double), typeof(AdaptiveTilePanel), new FrameworkPropertyMetadata(1d));
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        "Gap", typeof(double), typeof(AdaptiveTilePanel), new FrameworkPropertyMetadata(7d));

    public AdaptiveTilePanel() { }

    public AdaptiveTilePanel(double preferredWidth, double aspectRatio, double gap)
    {
        SetValue(PreferredWidthProperty, preferredWidth);
        SetValue(AspectRatioProperty, aspectRatio);
        SetValue(GapProperty, gap);
    }

    double PreferredWidth => (double)GetValue(PreferredWidthProperty);
    double AspectRatio => (double)GetValue(AspectRatioProperty);
    double Gap => (double)GetValue(GapProperty);

    (int Columns, Size Tile) Fit(double width)
    {
        if (!double.IsFinite(width)) width = PreferredWidth;
        var columns = Math.Max(1, (int)Math.Floor((width + Gap) / (PreferredWidth + Gap)));
        var tileWidth = Math.Max(0, (width - (columns - 1) * Gap) / columns);
        return (columns, new Size(tileWidth, tileWidth * AspectRatio));
    }

    protected override Size MeasureOverride(Size available)
    {
        var (columns, tile) = Fit(available.Width);
        foreach (UIElement child in InternalChildren) child.Measure(tile);
        var rows = (InternalChildren.Count + columns - 1) / columns;
        return new Size(double.IsFinite(available.Width) ? available.Width : PreferredWidth,
            rows == 0 ? 0 : rows * tile.Height + (rows - 1) * Gap);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (columns, tile) = Fit(finalSize.Width);
        for (var index = 0; index < InternalChildren.Count; index++)
        {
            var left = index % columns * (tile.Width + Gap);
            var top = index / columns * (tile.Height + Gap);
            InternalChildren[index].Arrange(new Rect(new Point(left, top), tile));
        }
        return finalSize;
    }
}
