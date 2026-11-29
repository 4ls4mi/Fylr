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
    bool GraphiteChrome => !SystemParameters.HighContrast && prefs.Material is "Graphite" or "Acrylic dark";
    bool ShowGraphiteGrain(bool media) => GraphiteChrome && !media && RGBFill() == null;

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
        var brush = new RadialGradientBrush
        {
            Center = new Point(.49, .34), GradientOrigin = new Point(.48, .32), RadiusX = .70, RadiusY = 1.04,
            Opacity = blend ? .84 : 1
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(50, 55, 60), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(40, 42, 47), .55));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(37, 34, 41), 1));
        brush.Freeze();
        return brush;
    }

    Brush GraphiteFrame(string solid, string tint)
    {
        var overlay = ThemeColors.Parse(tint).A;
        var baseColor = ThemeColors.Parse(solid);
        byte level = (byte)Math.Clamp((baseColor.R + baseColor.G + baseColor.B) / 3, 27, 75);
        // Subtle glass strips on the continuous background remain visible throughout the window.
        var color = Color.FromArgb((byte)Math.Clamp((int)overlay, 34, 166), level, level, (byte)(level + 4));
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

    Brush PartitionAccent(int index, double ratio)
    {
        if (SystemParameters.HighContrast) return SystemColors.HighlightBrush;
        var palette = TileStyles.Palette(prefs.TileStyle);
        string hex = index switch
        {
            0 when ratio >= .9 => "#FF838B",
            0 or 1 => palette.Accent,
            2 => "#E9B27F",
            3 => "#91AAFF",
            _ => "#E9A4CB"
        };
        return BrushOf(hex);
    }

    static Grid PartitionLed(double ratio, Brush accent)
    {
        ratio = Math.Clamp(ratio, 0, 1);
        var track = new Grid { Width = 4, ClipToBounds = true };
        track.Children.Add(new Border { Background = BrushOf("#303D4046"), CornerRadius = new CornerRadius(2) });
        if (Math.Round(ratio * 100) == 0) return track;
        track.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1 - ratio, GridUnitType.Star) });
        track.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ratio, GridUnitType.Star) });
        Grid.SetRowSpan(track.Children[0], 2);
        var tone = ((SolidColorBrush)accent).Color;
        var led = new LinearGradientBrush(Blend(tone, Colors.White, .44, 255), tone, 90);
        At(track, new Border { Background = led, CornerRadius = new CornerRadius(2) }, 1, 0);
        return track;
    }

    static FrameworkElement PartitionLight(Brush accent, double width, double height)
    {
        // Place the half-ellipse only to the right of the LED, on the same line as its name.
        var color = ((SolidColorBrush)accent).Color;
        var wash = new RadialGradientBrush
        {
            Center = new Point(0, .5), GradientOrigin = new Point(0, .5), RadiusX = 1, RadiusY = .5
        };
        wash.GradientStops.Add(new GradientStop(Color.FromArgb(91, color.R, color.G, color.B), 0));
        wash.GradientStops.Add(new GradientStop(Color.FromArgb(40, color.R, color.G, color.B), .43));
        wash.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1));
        return new Border
        {
            Background = wash, Width = width, Height = height, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
        };
    }
}
