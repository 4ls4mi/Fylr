using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

static class WholeAppPresets
{
    internal const string Custom = "custom";
    internal const string MintLine = "mint_line";
    internal const string GraphiteSpectrum = "graphite_spectrum";
    internal const string GraphiteMint = "graphite_mint";

    internal sealed record Preset(
        string Id, string Label, string Description, string Accent,
        string SidebarPreset, string ButtonPreset, string TextPreset,
        string SidebarIconColor, string SidebarTextColor, string SidebarHoverColor, string SidebarSelectedColor,
        string ButtonHoverColor, string ButtonPressedColor, string TextHighlightColor,
        string TileStyle, string PartitionStyle, string Material);

    internal static readonly Preset[] Choices =
    [
        new(MintLine, "Mint Line",
            "Satin graphite, mint line icons, a fine selection rail and precise mint hover lighting.",
            "#38E4C6", InterfaceLightingPresets.MintLine, InterfaceLightingPresets.MintLine, InterfaceLightingPresets.MintLine,
            "", "", "#38E4C6", "#38E4C6", "#38E4C6", "#168B79", "#75F1D9",
            TileStyles.Frostline, PartitionStyles.Tideglass, "Graphite"),
        new(GraphiteSpectrum, "Graphite Spectrum",
            "Smoky graphite, ice-cyan controls, semantic multicolor navigation icons and crisp selection edges.",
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
        return Choices[0];
    }

    internal static string Normalize(string? id) =>
        id == Custom || Choices.Any(preset => preset.Id == id) ? id! : Custom;
}

sealed partial class FylrWindow
{
    FrameworkElement WholeAppPresetOptions()
    {
        var content = new StackPanel();
        var gallery = new Grid { Margin = new Thickness(0, 2, 0, 10) };
        for (var index = 0; index < WholeAppPresets.Choices.Length; index++)
            gallery.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (var index = 0; index < WholeAppPresets.Choices.Length; index++)
        {
            var preset = WholeAppPresets.Choices[index];
            var selected = prefs.WholeAppPreset == preset.Id;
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
                selected ? accent : Muted, FontWeights.SemiBold);
            status.Margin = new Thickness(0, 8, 0, 0);
            card.Children.Add(status);

            var choose = ButtonFor(card, () => ApplyWholeAppPreset(preset.Id));
            choose.Margin = new Thickness(index == 0 ? 0 : 5, 0, index == WholeAppPresets.Choices.Length - 1 ? 0 : 5, 0);
            choose.Padding = new Thickness(10);
            choose.MinHeight = 174;
            choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            choose.VerticalContentAlignment = VerticalAlignment.Top;
            choose.Background = selected ? BrushOf("#25343A") : CardSurface;
            choose.BorderBrush = selected ? accent : Edge;
            choose.BorderThickness = new Thickness(selected ? 1.6 : 1);
            choose.ToolTip = preset.Description;
            AutomationProperties.SetName(choose, "Apply " + preset.Label + " whole-app design");
            NeonChrome.SetSelected(choose, selected);
            Grid.SetColumn(choose, index);
            gallery.Children.Add(choose);
        }
        content.Children.Add(gallery);

        var active = prefs.WholeAppPreset == WholeAppPresets.Custom
            ? "Custom appearance · your independent settings are preserved."
            : WholeAppPresets.Find(prefs.WholeAppPreset).Label + " is applied across Fylr.";
        var summary = Text(active, 12, prefs.WholeAppPreset == WholeAppPresets.Custom ? Muted :
            BrushOf(WholeAppPresets.Find(prefs.WholeAppPreset).Accent), FontWeights.SemiBold);
        summary.Margin = new Thickness(0, 2, 0, 5);
        content.Children.Add(summary);
        var note = Text("A preset updates the file view, Control Panel, Recycle Bin, Settings, Fylr-hosted pickers, menus, side panels, buttons, icons, text, drive lighting and window materials together. Your files, tabs, wallpaper, custom icons and chosen font remain unchanged.", 11, Muted);
        note.TextWrapping = TextWrapping.Wrap;
        content.Children.Add(note);
        return SettingCard("Whole-app design", "Choose one coordinated appearance for every Fylr-owned window. You can fine-tune individual parts afterward.", content);
    }

    FrameworkElement WholeAppPresetPreview(WholeAppPresets.Preset preset)
    {
        var accent = BrushOf(preset.Accent);
        var secondary = BrushOf(InterfaceLightingPresets.Find(preset.SidebarPreset).Secondary);
        var frame = new Grid { Height = 68, ClipToBounds = true };
        frame.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        frame.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        frame.Background = BrushOf("#131A21");

        var nav = new StackPanel { Margin = new Thickness(5, 7, 4, 5) };
        foreach (var item in new[] { true, false, false, false })
        {
            var marker = new Border
            {
                Height = 5, Margin = new Thickness(0, 2, 0, 3),
                CornerRadius = new CornerRadius(2),
                Background = item ? accent : BrushOf("#48535D"),
                Opacity = item ? 1 : .72
            };
            nav.Children.Add(marker);
        }
        Grid.SetColumn(nav, 0);
        frame.Children.Add(nav);

        var page = new StackPanel { Margin = new Thickness(7, 7, 7, 5) };
        var title = Text("Control Panel", 8.5, BrushOf("#F0F5F8"), FontWeights.SemiBold);
        page.Children.Add(title);
        var divider = new Border { Height = 2, Background = accent, Margin = new Thickness(0, 4, 0, 5), HorizontalAlignment = HorizontalAlignment.Stretch };
        page.Children.Add(divider);
        var rows = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var color in new[] { accent, secondary, BrushOf("#A5B6C3") })
        {
            rows.Children.Add(new Border
            {
                Width = 31, Height = 19, Margin = new Thickness(0, 0, 5, 0),
                Background = BrushOf("#222D36"), BorderBrush = color, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Child = new Border { Height = 2, Background = color, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(3) }
            });
        }
        page.Children.Add(rows);
        Grid.SetColumn(page, 1);
        frame.Children.Add(page);

        return new Border
        {
            Background = frame.Background, BorderBrush = BrushOf("#46525C"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(2), Child = frame
        };
    }

    void ApplyWholeAppPreset(string id)
    {
        var preset = WholeAppPresets.Find(id);
        prefs.WholeAppPreset = preset.Id;
        prefs.SidebarPreset = preset.SidebarPreset;
        prefs.ButtonPreset = preset.ButtonPreset;
        prefs.TextPreset = preset.TextPreset;
        prefs.SidebarIconColor = preset.SidebarIconColor;
        prefs.SidebarTextColor = preset.SidebarTextColor;
        prefs.SidebarHoverColor = preset.SidebarHoverColor;
        prefs.SidebarSelectedColor = preset.SidebarSelectedColor;
        prefs.SidebarGlow = true;
        prefs.ButtonHoverColor = preset.ButtonHoverColor;
        prefs.ButtonPressedColor = preset.ButtonPressedColor;
        prefs.ButtonGlow = true;
        prefs.ButtonShape = "Rounded";
        prefs.TextHighlightColor = preset.TextHighlightColor;
        prefs.TextShadow = true;
        prefs.TileStyle = preset.TileStyle;
        prefs.PartitionStyle = preset.PartitionStyle;
        prefs.Material = preset.Material;
        prefs.AccentColor = preset.Accent;
        prefs.FontColor = "";
        prefs.VividHighlights = true;
        prefs.AnimatedHighlights = true;
        Save();
        ApplyToBrowsers(window => window.ApplyAccentAppearance());
    }

    void MarkWholeAppCustom()
    {
        if (prefs.WholeAppPreset == WholeAppPresets.Custom) return;
        prefs.WholeAppPreset = WholeAppPresets.Custom;
        Save();
    }
}
