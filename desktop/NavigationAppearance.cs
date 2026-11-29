using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    static (string Text, string Fill) SidebarStyle(string destination, string glyph) => destination switch
    {
        Home => ("#77E4FF", "#9B184066"),
        Favorites => ("#FFCC6A", "#9B553B22"),
        Recent => ("#A6BFFF", "#9B283A65"),
        Tags => ("#65F1BE", "#9B1D5144"),
        Network => ("#C2A1FF", "#9B442C68"),
        Settings => ("#F6ADFF", "#9B522C5D"),
        _ => glyph switch
        {
            "\uE713" => ("#CFADFF", "#9B4E3166"),
            "\uE74D" => ("#76E7D9", "#9B184C4C"),
            "\uE749" => ("#FFBE87", "#9B603C28"),
            "\uE968" => ("#7FD9FF", "#9B214960"),
            "\uE8F1" => ("#FFA2DC", "#9B5F2F50"),
            "\uEDA2" => ("#B9E1ED", "#9B2E4E60"),
            _ => ("#C6D4FF", "#9B353E68")
        }
    };

    // These are brushes, shared by all rendered items. A style change replaces them once.
    static (string Style, bool Contrast, bool Vivid)? interactionStyle;
    void RefreshInteractionBrushes()
    {
        var choice = (prefs.TileStyle, SystemParameters.HighContrast, ThemeColors.Vivid);
        if (interactionStyle == choice) return;
        interactionStyle = choice;
        var palette = TileStyles.Palette(prefs.TileStyle);
        var accent = ThemeColors.Vivid ? ThemeColors.Parse(palette.Accent) : Color.FromRgb(153, 169, 186);
        var light = ThemeColors.Vivid ? ThemeColors.Parse(palette.Highlight) : Colors.White;
        var dark = Color.FromRgb(28, 31, 36);
        var resources = Application.Current.Resources;
        Brush Tone(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
        var contrast = SystemParameters.HighContrast;
        resources["FylrItemHover"] = contrast ? SystemColors.ControlBrush : Tone(Blend(dark, accent, .25, 255));
        resources["FylrItemSelected"] = contrast ? SystemColors.HighlightBrush : Tone(Blend(dark, accent, .44, 255));
        resources["FylrItemHoverEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(Blend(dark, accent, .78, 255));
        resources["FylrItemHoverTint"] = contrast ? Brushes.Transparent : Tone(Color.FromArgb(26, accent.R, accent.G, accent.B));
        resources["FylrItemSelectedTint"] = contrast ? Brushes.Transparent : Tone(Color.FromArgb(50, accent.R, accent.G, accent.B));
        resources["FylrItemSelectedEdge"] = contrast ? SystemColors.HighlightTextBrush : Tone(light);
        resources["FylrPaletteTitle"] = contrast ? SystemColors.WindowTextBrush : ThemeColors.TextBrush(light.ToString());
        resources["FylrPaletteLabel"] = contrast ? SystemColors.WindowTextBrush : ThemeColors.TextBrush(Blend(light, Colors.White, .40, 255).ToString());
        resources["FylrPaletteActiveText"] = contrast ? SystemColors.HighlightTextBrush : Tone(Colors.White);
    }

    FrameworkElement SidebarSymbol(string glyph, string tone, bool active)
    {
        if (SystemParameters.HighContrast) return Glyph(glyph, 20, SystemColors.WindowTextBrush);
        if (!ThemeColors.Vivid) return Glyph(glyph, 20, Muted);
        var palette = TileStyles.Palette(prefs.TileStyle);
        var hue = ThemeColors.Parse(tone);
        var edge = Blend(hue, ThemeColors.Parse(palette.Highlight), active ? .62 : .28, 255);
        var shade = Blend(hue, ThemeColors.Parse(palette.Accent), active ? .7 : .36, 255);
        var ink = new LinearGradientBrush(edge, shade, 78);
        ink.Freeze();
        return Glyph(glyph, 20, ink);
    }

    static Brush NavigationButtonColor(string glyph) => ThemeColors.IconBrush("#A6A3BE", glyph switch
    {
        "\uE72B" or "\uE72A" => "#91C9FF",
        "\uE74A" or "\uE72C" => "#7BDFC4",
        "\uE80F" or "\uE8C8" => "#9CDDFF",
        "\uE77F" or "\uE710" => "#9FE8BA",
        "\uE8BB" or "\uE711" or "\uE74D" => "#FFA8BF",
        "\uE713" => "#E0B4FB",
        "\uE921" or "\uE922" or "\uE923" => "#BACCFF",
        "\uE895" or "\uE896" => "#9FD6FF",
        "\uE734" => "#FFDA88",
        _ => "#CCBEFF"
    });
}
