using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    static (string Text, string Fill) SidebarStyle(string destination, string glyph) => destination switch
    {
        Home => ("#B7E9FF", "#9B184066"),
        Favorites => ("#FFE1A1", "#9B553B22"),
        Recent => ("#BDCEFF", "#9B283A65"),
        Tags => ("#AEECCA", "#9B1D5144"),
        Network => ("#D3C1FF", "#9B442C68"),
        Settings => ("#F0CBFF", "#9B522C5D"),
        _ => glyph switch
        {
            "\uE713" => ("#E2C9FF", "#9B4E3166"),
            "\uE74D" => ("#A8E9DF", "#9B184C4C"),
            "\uE749" => ("#FFD0AC", "#9B603C28"),
            "\uE968" => ("#A9DEFC", "#9B214960"),
            "\uE8F1" => ("#FDC1E6", "#9B5F2F50"),
            "\uEDA2" => ("#B9E1ED", "#9B2E4E60"),
            _ => ("#C6D4FF", "#9B353E68")
        }
    };

    FrameworkElement SidebarSymbol(string glyph, string tone, bool active)
    {
        if (SystemParameters.HighContrast) return Glyph(glyph, 20, SystemColors.WindowTextBrush);
        if (!ThemeColors.Vivid) return Glyph(glyph, 20, Muted);
        var palette = TileStyles.Palette(prefs.TileStyle);
        var hue = ThemeColors.Parse(active ? palette.Accent : tone);
        var lamp = Blend(hue, ThemeColors.Parse(palette.Highlight), active ? .68 : .34, 255);
        var shade = Blend(hue, ThemeColors.Parse(palette.Shadow), .48, 255);
        var ink = new LinearGradientBrush(lamp, shade, 70);
        ink.GradientStops.Add(new GradientStop(hue, .62));
        var icon = Glyph(glyph, 20, ink);
        icon.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Colors.Black, ShadowDepth = 1.2, BlurRadius = 2.5, Opacity = .78
        };
        return icon;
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
