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
    bool GraphiteChrome => !FollowsWindowsAppearance && !SystemParameters.HighContrast && prefs.Material is "Graphite" or "Acrylic dark";
    bool ShowGraphiteGrain(bool media) => !ModernDesign.Active && GraphiteChrome && !media && RGBFill() == null;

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

    static Brush GraphiteBase(bool blend, bool aurora)
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(.49, .34), GradientOrigin = new Point(.48, .32), RadiusX = .70, RadiusY = 1.04,
            Opacity = blend ? .84 : 1
        };
        if (aurora)
        {
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(42, 52, 63), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(27, 32, 41), .55));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(23, 29, 38), 1));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(50, 55, 60), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(40, 42, 47), .55));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(37, 34, 41), 1));
        }
        brush.Freeze();
        return brush;
    }

    Brush GraphiteFrame(string solid, string tint)
    {
        var overlay = ThemeColors.Parse(tint).A;
        var baseColor = ThemeColors.Parse(solid);
        byte level = (byte)Math.Clamp((baseColor.R + baseColor.G + baseColor.B) / 3, 27, 75);
        // Subtle glass strips on the continuous background remain visible throughout the window.
        var aurora = prefs.WholeAppPreset == WholeAppPresets.Aurora;
        var color = aurora
            ? Color.FromArgb((byte)Math.Clamp((int)overlay, 48, 184),
                (byte)Math.Clamp((int)level - 4, 17, 72), (byte)Math.Clamp((int)level, 27, 82), (byte)Math.Clamp((int)level + 9, 35, 96))
            : Color.FromArgb((byte)Math.Clamp((int)overlay, 34, 166), level, level, (byte)(level + 4));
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
