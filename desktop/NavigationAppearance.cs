using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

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
    void RefreshInteractionBrushes(bool force = false)
    {
        var choice = (prefs.TileStyle, SystemParameters.HighContrast, ThemeColors.Vivid);
        if (!force && interactionStyle == choice) return;
        ThemeColors.FileStyle = prefs.TileStyle;
        interactionStyle = choice;
        var palette = TileStyles.Palette(prefs.TileStyle);
        var accent = ThemeColors.Vivid ? ThemeColors.Parse(palette.Accent) : Color.FromRgb(153, 169, 186);
        var light = ThemeColors.Vivid ? ThemeColors.Parse(palette.Highlight) : Colors.White;
        var dark = Color.FromRgb(28, 31, 36);
        var (tube, secondary) = ChromeTones(prefs.TileStyle);
        if (!ThemeColors.Vivid) tube = secondary = accent;
        var resources = Application.Current.Resources;
        Brush Tone(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
        var contrast = SystemParameters.HighContrast;
        resources["FylrLightMode"] = prefs.TileStyle;
        resources["FylrLightTone"] = contrast ? SystemColors.WindowTextColor : tube;
        resources["FylrLightSecondary"] = contrast ? SystemColors.HighlightTextColor : secondary;
        var glyphBrush = new LinearGradientBrush(Blend(tube, Colors.White, .35, 255), secondary, 68);
        glyphBrush.Freeze();
        resources["FylrNavigationGlyph"] = contrast ? SystemColors.WindowTextBrush : glyphBrush;
        var glow = new DropShadowEffect { Color = tube, BlurRadius = 1.6, Opacity = contrast || !ThemeColors.Vivid ? 0 : .27, ShadowDepth = 0, RenderingBias = RenderingBias.Quality };
        glow.Freeze();
        resources["FylrButtonLight"] = glow;
        var sidebarGlow = new DropShadowEffect { Color = tube, BlurRadius = 1.8, Opacity = contrast || !ThemeColors.Vivid ? 0 : .34, ShadowDepth = 0 };
        sidebarGlow.Freeze();
        resources["FylrSidebarLetterLight"] = sidebarGlow;
        var selected = contrast ? SystemColors.HighlightBrush : Tone(Blend(dark, accent, .48, 255));
        var hover = contrast ? SystemColors.ControlBrush : Tone(Blend(dark, accent, .35, 255));
        var edge = contrast ? SystemColors.ControlTextBrush : Tone(Blend(accent, light, .30, 255));
        var focus = contrast ? SystemColors.HighlightTextBrush : Tone(light);
        var hot = contrast ? SystemColors.WindowTextBrush : Tone(accent);
        var paletteText = ThemeColors.CustomText is Color customText ? Tone(customText) : null;
        var title = contrast ? SystemColors.WindowTextBrush : paletteText ?? Tone(Blend(accent, light, .12, 255));
        var label = contrast ? SystemColors.WindowTextBrush : paletteText ?? Tone(Blend(accent, light, .56, 255));
        resources["FylrItemHover"] = hover;
        resources["FylrThemeButtonHover"] = contrast ? SystemColors.ControlBrush : Tone(Blend(dark, tube, .055, 255));
        resources["FylrItemSelected"] = resources["FylrThemeFieldSelection"] = selected;
        resources["FylrThemeButtonPressed"] = contrast ? SystemColors.HighlightBrush : Tone(Blend(dark, tube, .105, 255));
        resources["FylrItemHoverEdge"] = resources["FylrThemeButtonHoverEdge"] = resources["FylrThemeToggleHoverEdge"] = edge;
        resources["FylrItemSelectedEdge"] = resources["FylrThemeWindowFocus"] = focus;
        resources["FylrItemHoverTint"] = contrast ? Brushes.Transparent : Tone(Color.FromArgb(46, accent.R, accent.G, accent.B));
        resources["FylrItemSelectedTint"] = contrast ? Brushes.Transparent : Tone(Color.FromArgb(62, accent.R, accent.G, accent.B));
        resources["FylrSideHeading"] = contrast ? SystemColors.WindowTextBrush : paletteText ?? Tone(Blend(tube, Colors.LightSteelBlue, .48, 255));
        resources["FylrPaletteTitle"] = title;
        resources["FylrPaletteLabel"] = label;
        resources["FylrPanelEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(Blend(dark, accent, .29, 255));
        resources["FylrPaletteActiveText"] = resources["FylrThemeButtonTextHighlight"] =
            contrast ? SystemColors.HighlightTextBrush : Tone(Colors.White);
        resources["FylrThemeMenuAccent"] = resources["FylrThemeFieldCaret"] = resources["FylrThemeToggleEnabledEdge"] = hot;
        resources["FylrThemeToggleEnabled"] = contrast ? SystemColors.HighlightBrush : Tone(Blend(dark, accent, .59, 255));
        resources["FylrThemeToggleEnabledKnob"] = contrast ? SystemColors.HighlightTextBrush : Tone(Blend(light, Colors.White, .22, 255));
        resources["FylrThemeToggleEdge"] = contrast ? SystemColors.WindowTextBrush : Tone(Blend(dark, accent, .48, 255));
        resources["FylrThemeToggleFill"] = contrast ? SystemColors.WindowBrush : Tone(Blend(dark, accent, .09, 255));
        foreach (int id in new[] { 1, 2, 3, 5, 6, 7, 8, 9 })
        {
            var categoryColor = ThemeColors.Vivid ? ControlPanelCategoryArtwork.Accent(id) : accent;
            resources[$"FylrCategory{id}Title"] = contrast ? SystemColors.WindowTextBrush : paletteText ?? Tone(categoryColor);
            resources[$"FylrCategory{id}Link"] = contrast ? SystemColors.HotTrackBrush : paletteText ??
                Tone(Blend(categoryColor, Colors.White, .53, 255));
            resources[$"FylrCategory{id}Icon"] = ControlPanelCategoryArtwork.Create(id);
        }
    }

    static (Color Primary, Color Secondary) ChromeTones(string style) => style switch
    {
        TileStyles.InkAndEnamel => (Color.FromRgb(190, 251, 65), Color.FromRgb(240, 255, 188)),
        TileStyles.SmokedViolet => (Color.FromRgb(255, 108, 166), Color.FromRgb(255, 197, 151)),
        _ => (Color.FromRgb(133, 209, 248), Color.FromRgb(244, 253, 255))
    };

    Color SidebarTone(string category, bool active)
    {
        var (tube, _) = ChromeTones(prefs.TileStyle);
        return Blend(tube, ThemeColors.Parse(category), active ? .05 : .16, 255);
    }

    FrameworkElement SidebarSymbol(string glyph, string destination, string tone, bool active)
    {
        if (SystemParameters.HighContrast) return Glyph(glyph, 20, SystemColors.WindowTextBrush);
        if (!ThemeColors.Vivid) return Glyph(glyph, 20, Muted);
        var (_, secondary) = ChromeTones(prefs.TileStyle);
        string symbol = destination switch
        {
            Home => "Fylr.Navigation.Home", Favorites => "Fylr.Navigation.Favourites", Recent => "Fylr.Navigation.Recent",
            Tags => "Fylr.Navigation.Tags", Settings => "Fylr.Navigation.Settings", Network => "NetworkAndSharingCenter",
            _ => glyph switch
            {
                "\uE713" => "ControlPanel", "\uE74D" => "Fylr.RecycleBin", "\uE749" => "DevicesAndPrinters",
                "\uE968" => "NetworkAndSharingCenter", "\uE8F1" => "Fylr.Navigation.Libraries",
                "\uEDA2" => "Fylr.Navigation.Drive", _ => "Fylr.Navigation.Workspace"
            }
        };
        return new Image { Width = 22, Height = 22, IsHitTestVisible = false,
            Source = ControlPanelIcons.SidebarMark(symbol, SidebarTone(tone, active), secondary),
            VerticalAlignment = VerticalAlignment.Center };
    }
}
