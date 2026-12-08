using System;
using System.Windows;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    // Retain the native backdrop choice of existing installations while giving the original
    // dark acrylic preset the same neutral topcoat when no personal wallpaper is showing.
    bool GraphiteChrome => !FollowsWindowsAppearance && !SystemParameters.HighContrast && prefs.Material is "Graphite" or "Acrylic dark";

    static Brush GraphiteBase(bool blend, bool aurora)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(.12, 0), EndPoint = new Point(.54, 1),
            Opacity = blend ? .84 : 1
        };
        if (aurora)
        {
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(33, 43, 53), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(27, 33, 42), .49));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(23, 29, 38), 1));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(42, 47, 54), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(36, 39, 46), .49));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(32, 31, 39), 1));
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

}
