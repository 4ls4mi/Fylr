using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

static class WholeAppPresets
{
    internal const string Obsidian = "obsidian_studio";
    internal const string Porcelain = "porcelain_orbit";
    internal const string Chromatic = "chromatic_glass";
    internal const string Default = "fylr-default";
    internal static bool IsModern(string? id) => id is Obsidian or Porcelain or Chromatic;
    internal const string Custom = "custom";
    internal const string MintLine = "mint_line";
    internal const string GraphiteSpectrum = "graphite_spectrum";
    internal const string GraphiteMint = "graphite_mint";
    internal const string Aurora = "aurora";
    static readonly Lazy<AppearanceDesignState> defaultAppearance = new(() => AppearanceDesignState.Capture(FylrWindow.LoadDefaultPreferences()));

    internal sealed record Preset(
        string Id, string Label, string Description, string Accent,
        string SidebarPreset, string ButtonPreset, string TextPreset,
        string SidebarIconColor, string SidebarTextColor, string SidebarHoverColor, string SidebarSelectedColor,
        string ButtonHoverColor, string ButtonPressedColor, string TextHighlightColor,
        string TileStyle, string PartitionStyle, string Material,
        bool ButtonGlow = true, bool TextShadow = true,
        string ButtonShape = "Rounded", bool PreserveFileLighting = false);

    internal static readonly Preset[] Choices =
    [
        new(Obsidian, "Obsidian Studio", "Matte obsidian, sculpted ivory icons, orange filled controls and quiet shading.",
            "#F58232", Obsidian, Obsidian, Obsidian, "#EAE4DA", "#EAE4DA", "#F58232", "#F58232", "#F58232", "#BF5017", "#EAE4DA",
            Obsidian, PartitionStyles.Tideglass, "Graphite", false, false, "Square"),
        new(Porcelain, "Porcelain Orbit", "Warm porcelain surfaces, blue dimensional icons, soft shadows and pill controls.",
            "#2674E8", Porcelain, Porcelain, Porcelain, "#2674E8", "#233650", "#2674E8", "#2674E8", "#2674E8", "#1457BD", "#233650",
            Porcelain, PartitionStyles.Tideglass, "Graphite", false, false, "Pill"),
        new(Chromatic, "Chromatic Glass", "Smoked indigo glass, cyan-violet icons and softly illuminated filled controls.",
            "#66DFFF", Chromatic, Chromatic, Chromatic, "#82DFFF", "#EFF0FF", "#8880F5", "#8880F5", "#8880F5", "#6652CE", "#E5DEFF",
            Chromatic, PartitionStyles.Lightpipe, "Glass", true, false, "Rounded"),
        new(Aurora, "Aurora",
            "Cool slate surfaces, clear mint accents, compact file views and quiet controls.",
            "#70D1C1", InterfaceLightingPresets.Aurora, InterfaceLightingPresets.Aurora, InterfaceLightingPresets.Aurora,
            "#70D1C1", "#C5CDD7", "#64B6AC", "#64B6AC", "#64B6AC", "#2B8C82", "#DDF7F3",
            "", "", "Graphite", false, false, "Rounded", true),
        new(MintLine, "Mint Line",
            "Satin graphite, mint line icons, a fine selection rail and precise mint hover lighting.",
            "#38E4C6", InterfaceLightingPresets.MintLine, InterfaceLightingPresets.MintLine, InterfaceLightingPresets.MintLine,
            "", "", "#38E4C6", "#38E4C6", "#38E4C6", "#168B79", "#75F1D9",
            TileStyles.Frostline, PartitionStyles.Tideglass, "Graphite"),
        new(GraphiteSpectrum, "Graphite Spectrum",
            "Smoky graphite, ice-cyan controls and crisp selection edges.",
            "#63D8F0", InterfaceLightingPresets.GraphiteSpectrum, InterfaceLightingPresets.GraphiteSpectrum, InterfaceLightingPresets.GraphiteSpectrum,
            "", "", "#53D9F2", "#63D8F0", "#63D8F0", "#176F91", "#A1EEFF",
            TileStyles.PolarFlare, PartitionStyles.Lightpipe, "Graphite"),
        new(GraphiteMint, "Graphite Mint",
            "Neutral graphite, mint and ice-blue accents, softly rounded controls and restrained contour lighting.",
            "#45DCC4", InterfaceLightingPresets.GraphiteMint, InterfaceLightingPresets.GraphiteMint, InterfaceLightingPresets.GraphiteMint,
            "", "", "#45DCC4", "#45DCC4", "#45DCC4", "#1B8F7D", "#A0F5E5",
            TileStyles.TidalArc, PartitionStyles.Tideglass, "Graphite")
    ];

    internal static Preset Find(string? id)
    {
        foreach (var preset in Choices)
            if (string.Equals(preset.Id, id, StringComparison.Ordinal)) return preset;
        return Choices.First(preset => preset.Id == Aurora);
    }

    internal static string Normalize(string? id) =>
        id == Custom || Choices.Any(preset => preset.Id == id) ? id! : Custom;

    internal static Preset DefaultPreview()
    {
        var (colors, artwork) = (defaultAppearance.Value.Colors, defaultAppearance.Value.Artwork);
        return new(Default, "Fylr default", "Restore the appearance used by a fresh installation.", colors.Accent,
            colors.Sidebar, colors.Button, colors.TextPreset, colors.SidebarIcon, colors.SidebarText, colors.SidebarHover,
            colors.SidebarSelected, colors.ButtonHover, colors.ButtonPressed, colors.TextHighlight, artwork.Tile, artwork.Partition,
            colors.Material, colors.ButtonGlow, colors.TextShadow, colors.ButtonShape);
    }

    internal static bool IsDefaultAppearance(AppearanceDesignState design) => defaultAppearance.Value.SameDesign(design);

    internal static bool RestoreDefaultAppearance(Preferences prefs)
    {
        var current = AppearanceDesignState.Capture(prefs);
        if (IsDefaultAppearance(current)) return false;
        prefs.AppearanceBeforeDefault = current;
        defaultAppearance.Value.Apply(prefs);
        return true;
    }

    internal static bool RestorePreviousAppearance(Preferences prefs)
    {
        if (prefs.AppearanceBeforeDefault is not { IsRestorable: true } previous ||
            previous.SameDesign(AppearanceDesignState.Capture(prefs))) return false;
        previous.Apply(prefs);
        return true;
    }

    internal static void ApplyAuroraDefaults(Preferences prefs)
    {
        prefs.WholeAppPreset = Aurora;
        prefs.SidebarPreset = InterfaceLightingPresets.Aurora;
        prefs.ButtonPreset = InterfaceLightingPresets.Aurora;
        prefs.TextPreset = InterfaceLightingPresets.Aurora;
        prefs.SidebarIconColor = "#70D1C1";
        prefs.SidebarTextColor = "#C5CDD7";
        prefs.SidebarHoverColor = "#64B6AC";
        prefs.SidebarSelectedColor = "#64B6AC";
        prefs.ButtonHoverColor = "#64B6AC";
        prefs.ButtonPressedColor = "#2B8C82";
        prefs.ButtonGlow = false;
        prefs.ButtonShape = "Rounded";
        prefs.TextHighlightColor = "#70D1C1";
        prefs.TextShadow = false;
        prefs.Material = "Graphite";
        prefs.AccentColor = "#70D1C1";
        prefs.FontColor = "";
        prefs.AppearanceDesignVersion = 1;
    }
}

sealed partial class FylrWindow
{
    FrameworkElement WholeAppPresetOptions()
    {
        var content = new StackPanel();
        content.Children.Add(WindowsAppearanceOption());
        var gallery = new WrapPanel { Margin = new Thickness(0, 2, 0, 10) };
        var current = AppearanceDesignState.Capture(prefs);
        var defaultActive = WholeAppPresets.IsDefaultAppearance(current);

        foreach (var preset in WholeAppPresets.Choices.Prepend(WholeAppPresets.DefaultPreview()))
        {
            var selected = preset.Id == WholeAppPresets.Default ? defaultActive : !FollowsWindowsAppearance && prefs.WholeAppPreset == preset.Id;
            var accent = BrushOf(preset.Accent);
            var card = new StackPanel();

            card.Children.Add(WholeAppPresetPreview(preset));
            var heading = Text(preset.Label, 13, Ink, FontWeights.SemiBold);
            heading.Margin = new Thickness(0, 9, 0, 3);
            card.Children.Add(heading);
            var description = Text(preset.Description, 10.5, Muted);
            description.TextWrapping = TextWrapping.Wrap;
            description.MaxWidth = 220;
            card.Children.Add(description);
            var status = Text(selected ? "✓ Currently applied" : "Apply this design", 10.5,
                selected ? BrushOf(LightAppearance.Tone(preset.Accent)) : Muted, FontWeights.SemiBold);
            status.Margin = new Thickness(0, 8, 0, 0);
            card.Children.Add(status);

            var choose = ButtonFor(card, () => ApplyWholeAppPreset(preset.Id));
            choose.Padding = new Thickness(10);
            choose.MinHeight = 220;
            choose.Width = 235;
            choose.Margin = new Thickness(0, 0, 10, 10);
            choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            choose.VerticalContentAlignment = VerticalAlignment.Top;
            choose.Background = selected ? BrushOf(preset.Id == WholeAppPresets.Aurora ? "#243843" : "#25343A") : CardSurface;
            choose.BorderBrush = selected ? accent : Edge;
            choose.BorderThickness = new Thickness(selected ? 1.6 : 1);
            choose.ToolTip = preset.Description;
            AutomationProperties.SetName(choose, "Apply " + preset.Label + " whole-app design");
            if (preset.Id == WholeAppPresets.Default) AutomationProperties.SetAutomationId(choose, "FylrDefaultAppearance");
            NeonChrome.SetSelected(choose, selected);
            gallery.Children.Add(choose);
        }
        content.Children.Add(gallery);

        var active = defaultActive ? "Fylr default is applied."
            : FollowsWindowsAppearance ? "Uses Windows light or dark mode, accent color, text and shell icons."
            : prefs.WholeAppPreset == WholeAppPresets.Custom
            ? "Custom appearance · your independent settings are preserved."
            : WholeAppPresets.Find(prefs.WholeAppPreset).Label + " is applied across Fylr.";
        var summary = Text(active, 12, prefs.WholeAppPreset == WholeAppPresets.Custom ? Muted :
            BrushOf(LightAppearance.Tone(WholeAppPresets.Find(prefs.WholeAppPreset).Accent)), FontWeights.SemiBold);
        summary.Margin = new Thickness(0, 2, 0, 5);
        content.Children.Add(summary);
        if (prefs.AppearanceBeforeDefault is { IsRestorable: true } previous && !previous.SameDesign(current))
        {
            var restore = Capsule("\uE777", "Restore previous appearance", () =>
            {
                if (!WholeAppPresets.RestorePreviousAppearance(prefs)) return;
                Save();
                ApplyToBrowsers(window => window.RefreshAppearance(reloadBackground: true));
            });
            restore.HorizontalAlignment = HorizontalAlignment.Left;
            restore.Margin = new Thickness(0, 3, 0, 5);
            AutomationProperties.SetAutomationId(restore, "FylrRestorePreviousAppearance");
            content.Children.Add(restore);
        }
        return SettingCard("Whole-app design", "Choose one coordinated appearance for every Fylr-owned window. You can fine-tune individual parts afterward.", content);
    }

    FrameworkElement WholeAppPresetPreview(WholeAppPresets.Preset preset)
    {
        var accent = BrushOf(preset.Accent);
        var secondary = BrushOf(InterfaceLightingPresets.Find(preset.SidebarPreset).Secondary);
        var lightPreview = preset.Id == WholeAppPresets.Porcelain;
        var frame = new Grid { Height = 68, ClipToBounds = true };
        frame.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        frame.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        frame.Background = BrushOf(preset.Id == WholeAppPresets.Porcelain ? "#F7F5F1" : preset.Id == WholeAppPresets.Chromatic ? "#171B3C" : preset.Id == WholeAppPresets.Obsidian ? "#171717" : preset.Id == WholeAppPresets.Aurora ? "#1B2029" : "#131A21");

        var nav = new StackPanel { Margin = new Thickness(5, 7, 4, 5) };
        foreach (var item in new[] { true, false, false, false })
        {
            var marker = new Border
            {
                Height = 5, Margin = new Thickness(0, 2, 0, 3),
                CornerRadius = new CornerRadius(2),
                Background = item ? accent : BrushOf(lightPreview ? "#B9C4D2" : preset.Id == WholeAppPresets.Aurora ? "#53616F" : "#48535D"),
                Opacity = item ? 1 : .72
            };
            nav.Children.Add(marker);
        }
        Grid.SetColumn(nav, 0);
        frame.Children.Add(nav);

        var page = new StackPanel { Margin = new Thickness(7, 7, 7, 5) };
        var title = Text("Control Panel", 8.5, BrushOf(lightPreview ? "#233650" : preset.Id == WholeAppPresets.Aurora ? "#E8EDF4" : "#F0F5F8"), FontWeights.SemiBold);
        page.Children.Add(title);
        var divider = new Border { Height = 2, Background = accent, Margin = new Thickness(0, 4, 0, 5), HorizontalAlignment = HorizontalAlignment.Stretch };
        page.Children.Add(divider);
        var rows = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var color in new[] { accent, secondary, BrushOf(lightPreview ? "#8FA0B4" : "#A5B6C3") })
        {
            rows.Children.Add(new Border
            {
                Width = 31, Height = 19, Margin = new Thickness(0, 0, 5, 0),
                Background = BrushOf(lightPreview ? "#FFFFFF" : preset.Id == WholeAppPresets.Aurora ? "#222B36" : "#222D36"), BorderBrush = color, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Child = new Border { Height = 2, Background = color, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(3) }
            });
        }
        page.Children.Add(rows);
        Grid.SetColumn(page, 1);
        frame.Children.Add(page);

        return new Border
        {
            Background = frame.Background, BorderBrush = BrushOf(lightPreview ? "#D4DCE7" : "#46525C"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(2), Child = frame
        };
    }

    void ApplyWholeAppPreset(string id)
    {
        if (id == WholeAppPresets.Default)
        {
            if (!WholeAppPresets.RestoreDefaultAppearance(prefs)) return;
            Save();
            ApplyToBrowsers(window => window.RefreshAppearance(reloadBackground: true));
            return;
        }
        var preset = WholeAppPresets.Find(id);
        prefs.UseWindowsAppearance = false;
        prefs.WholeAppPreset = preset.Id;
        prefs.SidebarPreset = preset.SidebarPreset;
        prefs.ButtonPreset = preset.ButtonPreset;
        prefs.TextPreset = preset.TextPreset;
        prefs.SidebarIconColor = preset.SidebarIconColor;
        prefs.SidebarTextColor = preset.SidebarTextColor;
        prefs.SidebarHoverColor = preset.SidebarHoverColor;
        prefs.SidebarSelectedColor = preset.SidebarSelectedColor;
        prefs.ButtonHoverColor = preset.ButtonHoverColor;
        prefs.ButtonPressedColor = preset.ButtonPressedColor;
        prefs.ButtonGlow = preset.ButtonGlow;
        prefs.ButtonShape = preset.ButtonShape;
        prefs.TextHighlightColor = preset.TextHighlightColor;
        prefs.TextShadow = preset.TextShadow;
        if (!preset.PreserveFileLighting)
        {
            prefs.TileStyle = preset.TileStyle;
            prefs.PartitionStyle = preset.PartitionStyle;
            prefs.VividHighlights = true;
            prefs.AnimatedHighlights = true;
        }
        prefs.Material = preset.Material;
        prefs.AccentColor = preset.Accent;
        prefs.FontColor = preset.Id == WholeAppPresets.Porcelain ? "#233650" : "";
        if (WholeAppPresets.IsModern(preset.Id))
        {
            prefs.Background = "";
        }
        Save();
        ApplyToBrowsers(window => window.ApplyAccentAppearance());
    }

    void MarkWholeAppCustom()
    {
        if (prefs.WholeAppPreset == WholeAppPresets.Custom) return;
        // The light design stays applied while its parts are fine-tuned. Leaving it for "custom" put its dark text on
        // the dark surfaces of the older rendering path, which hid most of the window. Another whole-app design ends it.
        if (prefs.WholeAppPreset == WholeAppPresets.Porcelain) return;
        prefs.WholeAppPreset = WholeAppPresets.Custom;
        Save();
    }
}
