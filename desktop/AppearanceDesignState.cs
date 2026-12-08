using System;
using System.Collections.Generic;
using System.Linq;

namespace Fylr;

// Keep the appearance snapshot independent of layouts, history, integration, and other preferences.
internal sealed record AppearanceDesignState(AppearanceDesignState.Palette Colors, AppearanceDesignState.FileAppearance Artwork,
    AppearanceDesignState.TextAppearance Text, AppearanceDesignState.MediaAppearance Media, Dictionary<string, string> Icons)
{
    internal sealed record Palette(string Preset, int Version, bool FollowWindows, string Material, string Accent,
        string Sidebar, string SidebarIcon, string SidebarText, string SidebarHover, string SidebarSelected,
        string Button, string ButtonHover, string ButtonPressed, bool ButtonGlow, string ButtonShape,
        string TextPreset, string TextHighlight, bool TextShadow);

    internal sealed record FileAppearance(string Tile, string Partition, bool Vivid, bool Animated,
        bool WindowsFolders, bool WindowsFiles);

    internal sealed record TextAppearance(string Font, int Scale, string Color, bool BoldActiveTab);

    internal sealed record MediaAppearance(string Background, string Fit, int Opacity, int Dim, int Blur, string Fill,
        bool PauseInactive, string HomeBanner, bool ShowHomeBanner, int HomeBannerHeight, string HomeBannerFit);

    internal static AppearanceDesignState Capture(Preferences prefs) => new(
        new(prefs.WholeAppPreset, prefs.AppearanceDesignVersion, prefs.UseWindowsAppearance, prefs.Material, prefs.AccentColor,
            prefs.SidebarPreset, prefs.SidebarIconColor, prefs.SidebarTextColor, prefs.SidebarHoverColor, prefs.SidebarSelectedColor,
            prefs.ButtonPreset, prefs.ButtonHoverColor, prefs.ButtonPressedColor, prefs.ButtonGlow, prefs.ButtonShape,
            prefs.TextPreset, prefs.TextHighlightColor, prefs.TextShadow),
        new(prefs.TileStyle, prefs.PartitionStyle, prefs.VividHighlights, prefs.AnimatedHighlights,
            prefs.WindowsFolderIcons, prefs.WindowsFileIcons),
        new(prefs.Font, prefs.FontScale, prefs.FontColor, prefs.BoldActiveTab),
        new(prefs.Background, prefs.BackgroundFit, prefs.BackgroundOpacity, prefs.BackgroundDim, prefs.BackgroundBlur, prefs.BackgroundFill,
            prefs.PauseInactiveMedia, prefs.HomeBanner, prefs.ShowHomeBanner, prefs.HomeBannerHeight, prefs.HomeBannerFit),
        new(prefs.Icons, StringComparer.OrdinalIgnoreCase));

    internal bool SameDesign(AppearanceDesignState other) => Colors == other.Colors && Artwork == other.Artwork &&
        Text == other.Text && Media == other.Media && Icons.Count == other.Icons.Count &&
        Icons.All(pair => other.Icons.TryGetValue(pair.Key, out var value) && value == pair.Value);

    internal bool IsRestorable => Colors is { Preset: not null, Material: not null, Accent: not null } && Artwork is not null &&
        Text is { Font: not null, Color: not null } && Media is { Background: not null, HomeBanner: not null } &&
        Icons != null && Icons.Values.All(value => !string.IsNullOrWhiteSpace(value));

    internal void Apply(Preferences prefs)
    {
        prefs.UseWindowsAppearance = Colors.FollowWindows;
        prefs.WholeAppPreset = Colors.Preset;
        prefs.AppearanceDesignVersion = Colors.Version;
        prefs.Material = Colors.Material;
        prefs.AccentColor = Colors.Accent;
        prefs.SidebarPreset = Colors.Sidebar;
        prefs.SidebarIconColor = Colors.SidebarIcon;
        prefs.SidebarTextColor = Colors.SidebarText;
        prefs.SidebarHoverColor = Colors.SidebarHover;
        prefs.SidebarSelectedColor = Colors.SidebarSelected;
        prefs.ButtonPreset = Colors.Button;
        prefs.ButtonHoverColor = Colors.ButtonHover;
        prefs.ButtonPressedColor = Colors.ButtonPressed;
        prefs.ButtonGlow = Colors.ButtonGlow;
        prefs.ButtonShape = Colors.ButtonShape;
        prefs.TextPreset = Colors.TextPreset;
        prefs.TextHighlightColor = Colors.TextHighlight;
        prefs.TextShadow = Colors.TextShadow;

        prefs.TileStyle = Artwork.Tile;
        prefs.PartitionStyle = Artwork.Partition;
        prefs.VividHighlights = Artwork.Vivid;
        prefs.AnimatedHighlights = Artwork.Animated;
        prefs.WindowsFolderIcons = Artwork.WindowsFolders;
        prefs.WindowsFileIcons = Artwork.WindowsFiles;
        prefs.Icons = new(Icons, StringComparer.OrdinalIgnoreCase);

        prefs.Font = Text.Font;
        prefs.FontScale = Text.Scale;
        prefs.FontColor = Text.Color;
        prefs.BoldActiveTab = Text.BoldActiveTab;

        prefs.Background = Media.Background;
        prefs.BackgroundFit = Media.Fit;
        prefs.BackgroundOpacity = Media.Opacity;
        prefs.BackgroundDim = Media.Dim;
        prefs.BackgroundBlur = Media.Blur;
        prefs.BackgroundFill = Media.Fill;
        prefs.PauseInactiveMedia = Media.PauseInactive;
        prefs.HomeBanner = Media.HomeBanner;
        prefs.ShowHomeBanner = Media.ShowHomeBanner;
        prefs.HomeBannerHeight = Media.HomeBannerHeight;
        prefs.HomeBannerFit = Media.HomeBannerFit;
    }
}
