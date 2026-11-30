using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    static (string Text, string Fill) SidebarStyle(string destination, string glyph) =>
        (FoundryTheme.Muted, FoundryTheme.Surface);

    static (string Tile, string Partition, bool Contrast, bool Vivid)? interactionStyle;

    void RefreshInteractionBrushes(bool force = false)
    {
        var choice = (prefs.TileStyle, prefs.PartitionStyle, SystemParameters.HighContrast, ThemeColors.Vivid);
        if (!force && interactionStyle == choice) return;
        interactionStyle = choice;
        ThemeColors.FileStyle = prefs.TileStyle;

        var resources = Application.Current.Resources;
        var contrast = SystemParameters.HighContrast;
        SolidColorBrush Tone(string color) => contrast
            ? new SolidColorBrush(SystemColors.WindowTextColor)
            : new SolidColorBrush(ThemeColors.Parse(color));

        var tilePalette = TileStyles.Palette(prefs.TileStyle);
        var tileAccent = ThemeColors.Vivid ? ThemeColors.Parse(tilePalette.Accent) : Color.FromRgb(153, 169, 186);
        var tileHighlight = ThemeColors.Vivid ? ThemeColors.Parse(tilePalette.Highlight) : Colors.White;
        Color BlendSafe(Color first, Color second, double amount) => Blend(first, second, amount, 255);

        // Folder and partition artwork stays on its own preset. The shell chrome uses Foundry.
        resources["FylrLightMode"] = prefs.TileStyle;
        resources["FylrLightTone"] = contrast ? SystemColors.WindowTextColor : tileAccent;
        resources["FylrLightSecondary"] = contrast ? SystemColors.HighlightTextColor : tileHighlight;
        resources["FylrItemHover"] = contrast ? SystemColors.ControlBrush : new SolidColorBrush(BlendSafe(ThemeColors.Parse(FoundryTheme.Background), tileAccent, .30));
        resources["FylrItemSelected"] = contrast ? SystemColors.HighlightBrush : new SolidColorBrush(BlendSafe(ThemeColors.Parse(FoundryTheme.Background), tileAccent, .42));
        resources["FylrItemHoverEdge"] = contrast ? SystemColors.ControlTextBrush : new SolidColorBrush(BlendSafe(tileAccent, tileHighlight, .28));
        resources["FylrItemSelectedEdge"] = contrast ? SystemColors.HighlightTextBrush : new SolidColorBrush(tileHighlight);
        resources["FylrItemHoverTint"] = contrast ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(38, tileAccent.R, tileAccent.G, tileAccent.B));
        resources["FylrItemSelectedTint"] = contrast ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(54, tileAccent.R, tileAccent.G, tileAccent.B));

        Brush Resource(string hex) => contrast ? SystemColors.WindowBrush : Tone(hex);
        resources["FylrPaletteTitle"] = Resource(FoundryTheme.Text);
        resources["FylrPaletteLabel"] = Resource(FoundryTheme.Text);
        resources["FylrPaletteActiveText"] = contrast ? SystemColors.HighlightTextBrush : Tone(FoundryTheme.Text);
        resources["FylrButtonGlyph"] = contrast ? SystemColors.WindowTextBrush : Tone(FoundryTheme.Copper);
        resources["FylrNavigationGlyph"] = contrast ? SystemColors.WindowTextBrush : Tone(FoundryTheme.Copper);
        resources["FylrThemeText"] = contrast ? SystemColors.WindowTextBrush : Tone(FoundryTheme.Text);
        resources["FylrThemeWindowFocus"] = contrast ? SystemColors.HighlightTextBrush : Tone(FoundryTheme.CopperBright);
        resources["FylrThemeButtonHover"] = contrast ? SystemColors.ControlBrush : Tone(FoundryTheme.Hover);
        resources["FylrThemeButtonHoverEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(FoundryTheme.Copper);
        resources["FylrThemeButtonPressed"] = contrast ? SystemColors.HighlightBrush : Tone(FoundryTheme.CopperPressed);
        resources["FylrThemeButtonSelected"] = contrast ? SystemColors.HighlightBrush : Tone(FoundryTheme.CopperWash);
        resources["FylrThemeButtonTextHighlight"] = contrast ? SystemColors.HighlightTextBrush : Tone(FoundryTheme.CopperBright);
        resources["FylrThemeFieldCaret"] = contrast ? SystemColors.WindowTextBrush : Tone(FoundryTheme.CopperBright);
        resources["FylrThemeFieldSelection"] = contrast ? SystemColors.HighlightBrush : Tone("#51402D");
        resources["FylrThemeMenuFill"] = contrast ? SystemColors.WindowBrush : Tone(FoundryTheme.Surface);
        resources["FylrThemeMenuEdge"] = contrast ? SystemColors.WindowTextBrush : Tone(FoundryTheme.Edge);
        resources["FylrThemeMenuAccent"] = contrast ? SystemColors.HighlightTextBrush : Tone(FoundryTheme.Copper);
        resources["FylrThemeMenuShortcut"] = contrast ? SystemColors.WindowTextBrush : Tone(FoundryTheme.Muted);
        resources["FylrThemeMenuArrow"] = contrast ? SystemColors.HighlightTextBrush : Tone(FoundryTheme.Muted);
        resources["FylrThemeMenuSeparator"] = contrast ? SystemColors.ControlDarkBrush : Tone(FoundryTheme.Edge);
        resources["FylrThemeTooltipFill"] = contrast ? SystemColors.InfoBrush : Tone(FoundryTheme.Elevated);
        resources["FylrThemeTooltipEdge"] = contrast ? SystemColors.InfoTextBrush : Tone(FoundryTheme.Edge);
        resources["FylrThemeToggleFill"] = contrast ? SystemColors.WindowBrush : Tone(FoundryTheme.Elevated);
        resources["FylrThemeToggleEdge"] = contrast ? SystemColors.WindowTextBrush : Tone("#454C53");
        resources["FylrThemeToggleKnob"] = contrast ? SystemColors.WindowTextBrush : Tone(FoundryTheme.Muted);
        resources["FylrThemeToggleEnabled"] = contrast ? SystemColors.HighlightBrush : Tone(FoundryTheme.CopperWash);
        resources["FylrThemeToggleEnabledEdge"] = contrast ? SystemColors.HighlightTextBrush : Tone(FoundryTheme.Copper);
        resources["FylrThemeToggleEnabledKnob"] = contrast ? SystemColors.HighlightTextBrush : Tone(FoundryTheme.CopperBright);
        resources["FylrThemeToggleHoverEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(FoundryTheme.CopperBright);
        resources["FylrThemeScrollThumbEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(FoundryTheme.Edge);
        resources["FylrThemeScrollThumbHover"] = contrast ? SystemColors.HighlightBrush : Tone(FoundryTheme.Copper);
        resources["FylrThemeScrollThumbLight"] = contrast ? SystemColors.HighlightColor : ThemeColors.Parse("#5D5141");
        resources["FylrThemeScrollThumbDark"] = contrast ? SystemColors.ControlDarkColor : ThemeColors.Parse("#37332D");
        resources["FylrThemeSidebarDivider"] = contrast ? SystemColors.ControlDarkBrush : Tone(FoundryTheme.Edge);
        resources["FylrThemeSidebarDividerHover"] = contrast ? SystemColors.HighlightBrush : Tone(FoundryTheme.Copper);
        resources["FylrThemeSidebarDividerFocus"] = contrast ? SystemColors.HighlightTextBrush : Tone(FoundryTheme.CopperBright);
        resources["FylrThemeProgressTrackEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(FoundryTheme.Edge);
        resources["FylrThemeProgressTrackLight"] = contrast ? SystemColors.ControlColor : ThemeColors.Parse("#282D32");
        resources["FylrThemeProgressTrackDark"] = contrast ? SystemColors.WindowColor : ThemeColors.Parse(FoundryTheme.Background);
        resources["FylrThemeProgressLight"] = contrast ? SystemColors.HighlightTextColor : ThemeColors.Parse(FoundryTheme.CopperBright);
        resources["FylrThemeProgressHighlight"] = contrast ? SystemColors.HighlightColor : ThemeColors.Parse(FoundryTheme.Copper);
        resources["FylrThemeProgressDark"] = contrast ? SystemColors.HighlightColor : ThemeColors.Parse("#A97942");
        resources["FylrFieldFill"] = contrast ? SystemColors.WindowBrush : Tone(FoundryTheme.Field);
        resources["FylrFieldEdge"] = contrast ? SystemColors.WindowTextBrush : Tone(FoundryTheme.Edge);
        resources["FylrScrollTrack"] = contrast ? SystemColors.ControlBrush : Tone("#171B1F");
        resources["FylrChromeSurface"] = contrast ? SystemColors.WindowBrush : Tone(FoundryTheme.Chrome);
        resources["FylrToolbarSurface"] = contrast ? SystemColors.ControlBrush : Tone(FoundryTheme.Surface);
        resources["FylrTabSurface"] = contrast ? SystemColors.ControlBrush : Tone(FoundryTheme.Chrome);
        resources["FylrTabSelected"] = contrast ? SystemColors.HighlightBrush : Tone(FoundryTheme.CopperWash);
        resources["FylrTabEdge"] = contrast ? SystemColors.HighlightTextBrush : Tone(FoundryTheme.Copper);
        resources["FylrChromeEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(FoundryTheme.Edge);
        resources["FylrPanelEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(FoundryTheme.Edge);
        resources["FylrAnimateHighlights"] = prefs.AnimatedHighlights;
        resources["FylrButtonCornerRadius"] = new CornerRadius(5);

        foreach (int id in new[] { 1, 2, 3, 5, 6, 7, 8, 9 })
        {
            resources[$"FylrCategory{id}Title"] = contrast ? SystemColors.WindowTextBrush : Tone(FoundryTheme.Text);
            resources[$"FylrCategory{id}Link"] = contrast ? SystemColors.HotTrackBrush : Tone(FoundryTheme.CopperBright);
            resources[$"FylrCategory{id}Icon"] = ControlPanelCategoryArtwork.Create(id);
        }
    }

    void ApplySidebarButtonAppearance(Button button, bool active = false)
    {
        var muted = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : ThemeBrush(FoundryTheme.Muted);
        var accent = SystemParameters.HighContrast ? SystemColors.HighlightTextBrush : ThemeBrush(FoundryTheme.Copper);
        var bright = SystemParameters.HighContrast ? SystemColors.HighlightTextBrush : ThemeBrush(FoundryTheme.CopperBright);
        button.Resources["FylrThemeButtonHover"] = ThemeBrush(FoundryTheme.Hover);
        button.Resources["FylrThemeButtonHoverEdge"] = accent;
        button.Resources["FylrThemeButtonPressed"] = ThemeBrush(FoundryTheme.CopperPressed);
        button.Resources["FylrThemeButtonSelected"] = ThemeBrush(FoundryTheme.CopperWash);
        button.Resources["FylrThemeButtonTextHighlight"] = bright;
        button.Foreground = active ? bright : muted;
    }

    static Color SidebarTone(string category, bool active) =>
        ThemeColors.Parse(active ? FoundryTheme.Copper : FoundryTheme.Muted);

    FrameworkElement SidebarSymbol(string glyph, string destination, string tone, bool active)
    {
        if (SystemParameters.HighContrast) return Glyph(glyph, 20, SystemColors.WindowTextBrush);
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
        return new Image
        {
            Width = 22, Height = 22, IsHitTestVisible = false,
            Source = ControlPanelIcons.SidebarMark(symbol, SidebarTone(tone, active), ThemeColors.Parse(FoundryTheme.Text)),
            VerticalAlignment = VerticalAlignment.Center
        };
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
        return Choices[0];
    }
}
