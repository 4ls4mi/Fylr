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
    static (
        string WholeApp, string Tile, string Partition, string Sidebar, string Button, string Text,
        string SidebarIcon, string SidebarText, string SidebarHover, string SidebarSelected, bool SidebarGlow,
        string ButtonHover, string ButtonPressed, bool ButtonGlow, string ButtonShape, string TextHighlight,
        bool TextShadow, bool Contrast, bool Vivid)? interactionStyle;
    void RefreshInteractionBrushes(bool force = false)
    {
        var choice = (prefs.WholeAppPreset, prefs.TileStyle, prefs.PartitionStyle, prefs.SidebarPreset, prefs.ButtonPreset, prefs.TextPreset,
            prefs.SidebarIconColor, prefs.SidebarTextColor, prefs.SidebarHoverColor, prefs.SidebarSelectedColor, prefs.SidebarGlow,
            prefs.ButtonHoverColor, prefs.ButtonPressedColor, prefs.ButtonGlow, prefs.ButtonShape,
            prefs.TextHighlightColor, prefs.TextShadow, SystemParameters.HighContrast, ThemeColors.Vivid);
        if (!force && interactionStyle == choice) return;
        interactionStyle = choice;
        ThemeColors.FileStyle = prefs.TileStyle;

        var resources = Application.Current.Resources;
        var contrast = SystemParameters.HighContrast;
        resources["FylrButtonBase"] = ModernDesign.Active ? new SolidColorBrush(ModernDesign.Surface) : Brushes.Transparent;
        var aurora = prefs.WholeAppPreset == WholeAppPresets.Aurora;
        var dark = ModernDesign.Active ? ModernDesign.Base : aurora ? Color.FromRgb(21, 28, 37) : Color.FromRgb(22, 25, 31);

        SolidColorBrush Tone(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        DropShadowEffect Glow(Color color, double radius, double opacity, bool enabled = true)
        {
            var effect = new DropShadowEffect
            {
                Color = color, BlurRadius = radius, ShadowDepth = 0,
                Opacity = contrast || !enabled ? 0 : opacity,
                RenderingBias = RenderingBias.Quality
            };
            effect.Freeze();
            return effect;
        }

        Color BlendSafe(Color first, Color second, double amount) =>
            Blend(first, second, amount, 255);
        Color PreferenceColor(string value, Color fallback) =>
            ThemeColors.NormalizeHex(value) is { } hex ? ThemeColors.Parse(hex) : fallback;

        // File/folder lighting owns only the tile artwork and item-selection treatment.
        var tilePalette = TileStyles.Palette(prefs.TileStyle);
        var tileAccent = ThemeColors.Vivid ? ThemeColors.Parse(tilePalette.Accent) : Color.FromRgb(153, 169, 186);
        var tileHighlight = ThemeColors.Vivid ? ThemeColors.Parse(tilePalette.Highlight) : Colors.White;
        var (tileTube, tileSecondary) = ChromeTones(prefs.TileStyle);
        if (!ThemeColors.Vivid) tileTube = tileSecondary = tileAccent;

        resources["FylrLightMode"] = prefs.TileStyle;
        resources["FylrLightTone"] = contrast ? SystemColors.WindowTextColor : tileTube;
        resources["FylrLightSecondary"] = contrast ? SystemColors.HighlightTextColor : tileSecondary;
        resources["FylrItemHover"] = contrast ? SystemColors.ControlBrush : Tone(BlendSafe(dark, tileAccent, .35));
        resources["FylrItemSelected"] = contrast ? SystemColors.HighlightBrush : Tone(BlendSafe(dark, tileAccent, .48));
        resources["FylrItemHoverEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(BlendSafe(tileAccent, tileHighlight, .30));
        resources["FylrItemSelectedEdge"] = contrast ? SystemColors.HighlightTextBrush : Tone(tileHighlight);
        resources["FylrItemHoverTint"] = contrast ? Brushes.Transparent : Tone(Color.FromArgb(46, tileAccent.R, tileAccent.G, tileAccent.B));
        resources["FylrItemSelectedTint"] = contrast ? Brushes.Transparent : Tone(Color.FromArgb(62, tileAccent.R, tileAccent.G, tileAccent.B));
        resources["FylrTileCard"] = contrast ? SystemColors.WindowBrush : Tone(Color.FromArgb(40, tileAccent.R, tileAccent.G, tileAccent.B));
        resources["FylrTileCardEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(Color.FromArgb(105, tileHighlight.R, tileHighlight.G, tileHighlight.B));

        // Buttons and command controls use their own preset, never the file/folder tile style.
        var buttonPreset = InterfaceLightingPresets.Find(prefs.ButtonPreset);
        var presetButtonAccent = ThemeColors.Parse(buttonPreset.Accent);
        var buttonAccent = PreferenceColor(prefs.ButtonHoverColor, presetButtonAccent);
        var buttonPressed = PreferenceColor(prefs.ButtonPressedColor, presetButtonAccent);
        var buttonSecondary = ThemeColors.Parse(buttonPreset.Secondary);
        var buttonBright = ThemeColors.Parse(buttonPreset.Bright);
        resources["FylrButtonLightMode"] = buttonPreset.ChromeStyle;
        resources["FylrButtonLightTone"] = contrast ? SystemColors.WindowTextColor : buttonAccent;
        resources["FylrButtonLightSecondary"] = contrast ? SystemColors.HighlightTextColor : buttonSecondary;
        var buttonGlyph = new LinearGradientBrush(buttonAccent, buttonBright, 42);
        buttonGlyph.GradientStops.Add(new GradientStop(buttonSecondary, .72));
        buttonGlyph.Freeze();
        resources["FylrButtonGlyph"] = contrast ? SystemColors.WindowTextBrush : buttonGlyph;
        resources["FylrButtonLight"] = Glow(buttonAccent, 2.2, .43, prefs.ButtonGlow);
        resources["FylrButtonCornerRadius"] = prefs.ButtonShape switch
        {
            "Square" => new CornerRadius(4),
            "Pill" => new CornerRadius(18),
            _ => new CornerRadius(6)
        };
        resources["FylrThemeButtonHover"] = contrast ? SystemColors.ControlBrush : Tone(BlendSafe(dark, buttonAccent, .24));
        resources["FylrThemeButtonHoverEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(buttonAccent);
        resources["FylrThemeButtonPressed"] = contrast ? SystemColors.HighlightBrush : Tone(BlendSafe(dark, buttonPressed, .39));
        resources["FylrThemeButtonTextHighlight"] = contrast ? SystemColors.HighlightTextBrush : Tone(buttonBright);
        resources["FylrThemeWindowFocus"] = contrast ? SystemColors.HighlightTextBrush : Tone(buttonBright);
        resources["FylrThemeFieldSelection"] = contrast ? SystemColors.HighlightBrush : Tone(BlendSafe(dark, buttonAccent, .48));
        resources["FylrThemeMenuAccent"] = contrast ? SystemColors.HighlightTextBrush : Tone(buttonAccent);
        resources["FylrThemeMenuArrow"] = contrast ? SystemColors.HighlightTextBrush : Tone(buttonBright);
        resources["FylrThemeFieldCaret"] = contrast ? SystemColors.WindowTextBrush : Tone(buttonBright);
        resources["FylrThemeToggleEnabled"] = contrast ? SystemColors.HighlightBrush : Tone(BlendSafe(dark, buttonAccent, .52));
        resources["FylrThemeToggleEnabledEdge"] = contrast ? SystemColors.HighlightTextBrush : Tone(buttonBright);
        resources["FylrThemeToggleEnabledKnob"] = contrast ? SystemColors.HighlightTextBrush : Tone(buttonBright);
        resources["FylrThemeToggleHoverEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(buttonBright);
        resources["FylrThemeToggleEdge"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(dark, buttonAccent, .48));
        resources["FylrThemeToggleFill"] = contrast ? SystemColors.WindowBrush : Tone(BlendSafe(dark, buttonAccent, .09));
        resources["FylrThemeMenuFill"] = contrast ? SystemColors.WindowBrush : Tone(BlendSafe(dark, buttonAccent, .10));
        resources["FylrThemeMenuEdge"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(dark, buttonAccent, .32));
        resources["FylrThemeTooltipFill"] = contrast ? SystemColors.InfoBrush : Tone(BlendSafe(dark, buttonAccent, .13));
        resources["FylrThemeTooltipEdge"] = contrast ? SystemColors.InfoTextBrush : Tone(BlendSafe(dark, buttonAccent, .36));
        resources["FylrThemeMenuSeparator"] = contrast ? SystemColors.ControlDarkBrush : Tone(Color.FromArgb(92, buttonAccent.R, buttonAccent.G, buttonAccent.B));
        resources["FylrChromeSurface"] = contrast ? SystemColors.WindowBrush : Tone(BlendSafe(dark, buttonAccent, .075));
        resources["FylrToolbarSurface"] = contrast ? SystemColors.ControlBrush : Tone(BlendSafe(dark, buttonAccent, .115));
        resources["FylrTabSurface"] = contrast ? SystemColors.ControlBrush : Tone(BlendSafe(dark, buttonAccent, .09));
        resources["FylrTabSelected"] = contrast ? SystemColors.HighlightBrush : Tone(BlendSafe(dark, buttonAccent, .25));
        resources["FylrTabEdge"] = contrast ? SystemColors.HighlightTextBrush : Tone(BlendSafe(buttonAccent, buttonBright, .32));
        resources["FylrChromeEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(BlendSafe(dark, buttonAccent, .28));
        resources["FylrThemeScrollThumbEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(BlendSafe(dark, buttonBright, .42));
        resources["FylrThemeScrollThumbHover"] = contrast ? SystemColors.HighlightBrush : Tone(buttonAccent);
        resources["FylrThemeScrollThumbLight"] = contrast ? SystemColors.HighlightColor : buttonBright;
        resources["FylrThemeScrollThumbDark"] = contrast ? SystemColors.ControlDarkColor : BlendSafe(dark, buttonAccent, .58);
        resources["FylrPanelEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(BlendSafe(dark, buttonAccent, .29));

        // Sidebar colors, glyphs, labels and hover lighting are independent from buttons.
        var sidebarPreset = InterfaceLightingPresets.Find(prefs.SidebarPreset);
        var sidebarAccent = PreferenceColor(prefs.SidebarIconColor, ThemeColors.Parse(sidebarPreset.Accent));
        var sidebarSecondary = ThemeColors.Parse(sidebarPreset.Secondary);
        var sidebarBright = PreferenceColor(prefs.SidebarTextColor, ThemeColors.Parse(sidebarPreset.Bright));
        var sidebarHover = PreferenceColor(prefs.SidebarHoverColor, sidebarAccent);
        var sidebarSelected = PreferenceColor(prefs.SidebarSelectedColor, sidebarAccent);
        var sidebarGradient = new LinearGradientBrush(sidebarAccent, sidebarBright, 42);
        sidebarGradient.GradientStops.Add(new GradientStop(sidebarSecondary, .72));
        sidebarGradient.Freeze();
        resources["FylrNavigationGlyph"] = contrast ? SystemColors.WindowTextBrush : sidebarGradient;
        resources["FylrSidebarLetterLight"] = Glow(sidebarAccent, 2.2, .40, prefs.SidebarGlow);
        resources["FylrSidebarButtonLight"] = Glow(sidebarAccent, 2.1, .42, prefs.SidebarGlow);
        resources["FylrSidebarTextHighlight"] = contrast ? SystemColors.HighlightTextBrush : Tone(sidebarBright);
        resources["FylrSidebarChromeMode"] = sidebarPreset.ChromeStyle;
        resources["FylrSidebarChromeTone"] = contrast ? SystemColors.WindowTextColor : sidebarAccent;
        resources["FylrSidebarChromeSecondary"] = contrast ? SystemColors.HighlightTextColor : sidebarSecondary;
        resources["FylrSideHeading"] = contrast ? SystemColors.WindowTextBrush : Tone(sidebarBright);
        resources["FylrThemeSidebarDivider"] = contrast ? SystemColors.ControlDarkBrush : Tone(BlendSafe(dark, sidebarAccent, .34));
        resources["FylrThemeSidebarDividerHover"] = contrast ? SystemColors.HighlightBrush : Tone(sidebarAccent);
        resources["FylrThemeSidebarDividerFocus"] = contrast ? SystemColors.HighlightTextBrush : Tone(sidebarBright);
        resources["FylrSidebarSurface"] = contrast ? SystemColors.WindowBrush : Tone(BlendSafe(dark, sidebarAccent, .085));
        resources["FylrSidebarEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(BlendSafe(dark, sidebarAccent, .30));
        resources["FylrSidebarHover"] = contrast ? SystemColors.ControlBrush : Tone(BlendSafe(dark, sidebarHover, .23));
        resources["FylrSidebarSelected"] = contrast ? SystemColors.HighlightBrush : Tone(BlendSafe(dark, sidebarSelected, .34));

        if (ModernDesign.Active && !contrast)
        {
            resources["FylrButtonGlyph"] = ModernDesign.IconBrush;
            resources["FylrNavigationGlyph"] = ModernDesign.IconBrush;
            resources["FylrSidebarSurface"] = Tone(ModernDesign.Surface);
            resources["FylrSidebarSelected"] = Tone(ModernDesign.Selection);
        }
        // Text styling has its own palette and does not feed back into the other three systems.
        var textPreset = InterfaceLightingPresets.Find(prefs.TextPreset);
        var textAccent = PreferenceColor(prefs.TextHighlightColor, ThemeColors.Parse(textPreset.Accent));
        var textSecondary = ThemeColors.Parse(textPreset.Secondary);
        var textBright = !string.IsNullOrWhiteSpace(prefs.FontColor) && ThemeColors.CustomText is Color customText
            ? customText : ThemeColors.Parse(textPreset.Bright);
        resources["FylrPaletteTitle"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(textBright, textAccent, .20));
        resources["FylrPaletteLabel"] = contrast ? SystemColors.WindowTextBrush : Tone(textAccent);
        resources["FylrThemeText"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(Colors.White, textAccent, .32));
        resources["FylrThemeMenuShortcut"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(textSecondary, textAccent, .30));
        resources["FylrPaletteActiveText"] = contrast ? SystemColors.HighlightTextBrush : Tone(Colors.White);
        var textShadow = new DropShadowEffect
        {
            Color = Colors.Black, BlurRadius = 2.25, ShadowDepth = 1, Direction = 270,
            Opacity = contrast || !prefs.TextShadow ? 0 : .72,
            RenderingBias = RenderingBias.Quality
        };
        textShadow.Freeze();
        resources["FylrTextShadow"] = textShadow;

        if (ModernDesign.Active && !contrast)
        {
            foreach (var key in new[] { "FylrThemeText", "FylrPaletteLabel", "FylrPaletteTitle", "FylrSideHeading", "FylrThemeMenuShortcut" })
                resources[key] = Tone(ModernDesign.Text);
            resources["FylrThemeMenuFill"] = Tone(ModernDesign.Surface);
            resources["FylrChromeSurface"] = Tone(ModernDesign.Surface);
            resources["FylrToolbarSurface"] = Tone(ModernDesign.Surface);
            resources["FylrTabSurface"] = Tone(ModernDesign.Surface);
            resources["FylrTabSelected"] = Tone(ModernDesign.Selection);
            resources["FylrPaletteActiveText"] = Tone(ModernDesign.Text);
        }
        foreach (int id in new[] { 1, 2, 3, 5, 6, 7, 8, 9 })
        {
            var categoryColor = ControlPanelCategoryArtwork.Accent(id);
            resources[$"FylrCategory{id}Title"] = contrast ? SystemColors.WindowTextBrush : Tone(textBright);
            resources[$"FylrCategory{id}Link"] = contrast ? SystemColors.HotTrackBrush : Tone(BlendSafe(categoryColor, textBright, .53));
            resources[$"FylrCategory{id}Icon"] = ControlPanelCategoryArtwork.Create(id);
        }
        if (FollowsWindowsAppearance) WindowsAppearance.ApplyResources(resources);
    }

    void ApplySidebarButtonAppearance(Button button, bool active = false)
    {
        if (FollowsWindowsAppearance) return;
        var preset = InterfaceLightingPresets.Find(prefs.SidebarPreset);
        Color PreferenceColor(string value, Color fallback) =>
            ThemeColors.NormalizeHex(value) is { } hex ? ThemeColors.Parse(hex) : fallback;
        var accent = PreferenceColor(prefs.SidebarIconColor, ThemeColors.Parse(preset.Accent));
        var bright = PreferenceColor(prefs.SidebarTextColor, ThemeColors.Parse(preset.Bright));
        var hover = PreferenceColor(prefs.SidebarHoverColor, accent);
        var selected = PreferenceColor(prefs.SidebarSelectedColor, accent);
        var dark = ModernDesign.Active ? ModernDesign.Base : prefs.WholeAppPreset == WholeAppPresets.Aurora
            ? Color.FromRgb(21, 28, 37) : Color.FromRgb(22, 25, 31);
        SolidColorBrush Tone(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
        button.Resources["FylrButtonLightMode"] = preset.ChromeStyle;
        button.Resources["FylrButtonLightTone"] = active ? selected : accent;
        button.Resources["FylrButtonLightSecondary"] = ThemeColors.Parse(preset.Secondary);
        button.Resources["FylrButtonGlyph"] = Tone(accent);
        button.Resources["FylrButtonLight"] = Application.Current.Resources["FylrSidebarButtonLight"];
        button.Resources["FylrThemeButtonTextHighlight"] = Tone(bright);
        button.Resources["FylrThemeButtonHover"] = Tone(Blend(dark, hover, .24, 255));
        button.Resources["FylrThemeButtonHoverEdge"] = Tone(bright);
        button.Resources["FylrThemeButtonPressed"] = Tone(Blend(dark, selected, .40, 255));
    }

    static (Color Primary, Color Secondary) ChromeTones(string style)
    {
        if (TileStyles.IsAfterglowVariant(style))
        {
            var (primary, secondary, _) = AfterglowFamily.Colors(style);
            return (primary, secondary);
        }
        return style switch
        {
            TileStyles.Frostline => (Color.FromRgb(133, 209, 248), Color.FromRgb(244, 253, 255)),
            TileStyles.Signal => (Color.FromRgb(190, 251, 65), Color.FromRgb(240, 255, 188)),
            TileStyles.Afterglow => (Color.FromRgb(255, 108, 166), Color.FromRgb(255, 197, 151)),
            TileStyles.InkAndEnamel => (Color.FromRgb(255, 187, 75), Color.FromRgb(255, 91, 56)),
            TileStyles.SmokedViolet => (Color.FromRgb(187, 116, 255), Color.FromRgb(63, 232, 255)),
            _ => (Color.FromRgb(38, 245, 207), Color.FromRgb(101, 242, 250))
        };
    }

    Color SidebarTone(string category, bool active)
    {
        var preset = InterfaceLightingPresets.Find(prefs.SidebarPreset);
        var accent = ThemeColors.NormalizeHex(prefs.SidebarIconColor) is { } custom
            ? ThemeColors.Parse(custom) : ThemeColors.Parse(preset.Accent);
        var categoryColor = ThemeColors.Parse(category);
        if (preset.Id == InterfaceLightingPresets.GraphiteSpectrum && string.IsNullOrWhiteSpace(prefs.SidebarIconColor))
            return Blend(categoryColor, Colors.White, active ? .28 : .12, 255);
        if (preset.Id == InterfaceLightingPresets.GraphiteMint && string.IsNullOrWhiteSpace(prefs.SidebarIconColor))
            return Blend(categoryColor, accent, active ? .20 : .08, 255);
        return Blend(accent, categoryColor, active ? .22 : .46, 255);
    }

    FrameworkElement SidebarSymbol(string glyph, string destination, string tone, bool active)
    {
        if (FollowsWindowsAppearance)
        {
            if (System.IO.Path.IsPathFullyQualified(destination) && System.IO.Directory.Exists(destination))
                return WindowsItemGraphic(destination, 20, folder: true, defer: false);
            return Glyph(glyph, 16, Ink);
        }
        if (SystemParameters.HighContrast) return Glyph(glyph, 20, SystemColors.WindowTextBrush);
        if (ModernDesign.Active) return ModernDesign.Symbol(glyph, 22);
        var secondary = ThemeColors.Parse(InterfaceLightingPresets.Find(prefs.SidebarPreset).Secondary);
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


static class InterfaceLightingPresets
{
    internal const string Aurora = "aurora";
    internal const string MintLine = "mint_line";
    internal const string VioletGlass = "violet_glass";
    internal const string GraphiteSpectrum = "graphite_spectrum";
    internal const string ArcticEdge = "arctic_edge";
    internal const string GraphiteMint = "graphite_mint";

    internal sealed record Preset(string Id, string Label, string Accent, string Secondary, string Bright, string ChromeStyle);

    internal static readonly Preset[] Choices =
    [
        new(WholeAppPresets.Obsidian, "Obsidian Studio", "#F58232", "#EAE4DA", "#FAF6EE", WholeAppPresets.Obsidian),
        new(WholeAppPresets.Porcelain, "Porcelain Orbit", "#2674E8", "#75B6FF", "#233650", WholeAppPresets.Porcelain),
        new(WholeAppPresets.Chromatic, "Chromatic Glass", "#66DFFF", "#AC86FF", "#EFF0FF", WholeAppPresets.Chromatic),
        new(Aurora, "Aurora", "#70D1C1", "#A3D2D0", "#DDF7F3", TileStyles.TidalArc),
        new(MintLine, "Mint Line", "#38E4C6", "#8FFFF0", "#D4FFF8", TileStyles.MintGlass),
        new(VioletGlass, "Violet Glass", "#B78BFF", "#68DFF8", "#F0DFFF", TileStyles.SmokedViolet),
        new(GraphiteSpectrum, "Graphite Spectrum", "#70D9F2", "#FF91C8", "#E8F9FF", TileStyles.InkAndEnamel),
        new(ArcticEdge, "Arctic Edge", "#55C9FF", "#A2F0FF", "#E0F8FF", TileStyles.Frostline),
        new(GraphiteMint, "Graphite Mint", "#45DCC4", "#8FCFE6", "#E5FFF9", TileStyles.TidalArc)
    ];

    internal static Preset Find(string? id)
    {
        foreach (var preset in Choices)
            if (preset.Id == id) return preset;
        return Choices[3];
    }
}
