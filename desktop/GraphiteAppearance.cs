using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fylr;

sealed partial class FylrWindow
{
    static ImageBrush? graphiteGrain;
    Border? windowGrain;

    // Retain the native backdrop choice of existing installations while giving the original
    // dark acrylic preset the same neutral topcoat when no personal wallpaper is showing.
    bool GraphiteChrome => !SystemParameters.HighContrast;
    bool ShowGraphiteGrain(bool media) => false;

    static ImageBrush GraphiteGrain()
    {
        if (graphiteGrain != null) return graphiteGrain;
        const int side = 96;
        var random = new Random(24047);
        var noise = new byte[side * side];
        random.NextBytes(noise);
        var bits = BitmapSource.Create(side, side, 96, 96, PixelFormats.Gray8, null, noise, side);
        bits.Freeze();
        var brush = new ImageBrush(bits)
        {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, side * .5, side * .5), Opacity = .05
        };
        brush.Freeze();
        return graphiteGrain = brush;
    }

    static Brush GraphiteBase(bool blend)
    {
        var color = ThemeColors.Parse(FoundryTheme.Background);
        if (blend) color.A = 232;
        return new SolidColorBrush(color);
    }

    Brush GraphiteFrame(string solid, string tint)
    {
        var original = ThemeColors.Parse(solid);
        var level = (original.R + original.G + original.B) / 3;
        var selected = level < 35 ? FoundryTheme.Background : level < 49 ? FoundryTheme.Chrome : level < 66 ? FoundryTheme.Surface : FoundryTheme.Elevated;
        var color = ThemeColors.Parse(selected);
        return new SolidColorBrush(color);
    }

    void UpdateWindowGrain()
    {
        if (!ShowGraphiteGrain(backgroundMedia != null))
        {
            if (windowGrain != null) background.Children.Remove(windowGrain);
            return;
        }
        windowGrain ??= new Border { Background = GraphiteGrain(), IsHitTestVisible = false };
        if (!background.Children.Contains(windowGrain)) background.Children.Add(windowGrain);
    }
}
