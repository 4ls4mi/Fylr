using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

// A coordinated surface and icon system; older presets retain their rendering path.
static class ModernDesign
{
    internal static string Current = "";
    internal static bool Active => WholeAppPresets.IsModern(Current) && !SystemParameters.HighContrast;
    internal static bool Light => Current == WholeAppPresets.Porcelain;
    internal static Color Base => ThemeColors.Parse(Light ? "#F7F5F1" : Current == WholeAppPresets.Obsidian ? "#171717" : "#171B3C");
    internal static Color Surface => ThemeColors.Parse(Light ? "#FFFFFF" : Current == WholeAppPresets.Obsidian ? "#232323" : "#242B55");
    internal static Color Edge => ThemeColors.Parse(Light ? "#D4DCE7" : Current == WholeAppPresets.Obsidian ? "#41403D" : "#535C94");
    internal static Color Text => ThemeColors.Parse(Light ? "#233650" : Current == WholeAppPresets.Obsidian ? "#EAE4DA" : "#EFF0FF");
    internal static Color Accent => ThemeColors.Parse(Light ? "#2674E8" : Current == WholeAppPresets.Obsidian ? "#F58232" : "#82DFFF");
    internal static Color Selection => ThemeColors.Parse(Light ? "#D6E6FF" : Current == WholeAppPresets.Obsidian ? "#644026" : "#49477E");
    internal static Brush IconBrush => Current == WholeAppPresets.Chromatic
        ? new LinearGradientBrush(ThemeColors.Parse("#66DFFF"), ThemeColors.Parse("#AC86FF"), 55)
        : new SolidColorBrush(Light ? Accent : Text);
    internal static Brush SurfaceBrush(string source)
    {
        var original = ThemeColors.Parse(source);
        var luminance = (original.R + original.G + original.B) / 3;
        return new SolidColorBrush(luminance > 33 ? Surface : Base);
    }
    internal static Color Map(Color original, bool text)
    {
        if (original.A == 0) return original;
        var high = Math.Max(original.R, Math.Max(original.G, original.B));
        var low = Math.Min(original.R, Math.Min(original.G, original.B));
        if (text) return Text;
        if (high < 85) return high < 40 ? Base : Surface;
        if (high - low < 35 && high < 175) return Edge;
        // Semantic red/green actions keep their meaning, adjusted for light surfaces.
        if (original.R > original.G * 1.5 && original.R > original.B * 1.3) return Light ? ThemeColors.Parse("#BB3145") : original;
        return Light ? Accent : Current == WholeAppPresets.Obsidian ? Text : Accent;
    }
    internal static FrameworkElement Symbol(string glyph, double size)
    {
        var text = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe MDL2 Assets"), FontStyles.Normal,
                Current == WholeAppPresets.Obsidian ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), size * .68,
            IconBrush, 1);
        var geometry = text.BuildGeometry(new Point(0, 0));
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            if (Current != WholeAppPresets.Obsidian)
            {
                var fill = Light ? new LinearGradientBrush(ThemeColors.Parse("#ECF5FF"), ThemeColors.Parse("#B7D8FF"), 90)
                    : new LinearGradientBrush(ThemeColors.Parse("#385F99"), ThemeColors.Parse("#5F3C99"), 55);
                dc.DrawRoundedRectangle(fill, new Pen(new SolidColorBrush(Edge), .6), new Rect(-4,-3,size,size), 5,5);
            }
            dc.DrawGeometry(IconBrush, Current == WholeAppPresets.Obsidian ? new Pen(IconBrush,.35) : null, geometry);
        }
        var drawing = new DrawingImage(group);
        drawing.Freeze();
        return new Image { Source = drawing, Width = size, Height = size, IsHitTestVisible = false };
    }
}
