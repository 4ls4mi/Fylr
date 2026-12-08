using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Fylr;

// An appearance overlay. The underlying Fylr preset, artwork and wallpaper preferences are kept intact.
static class WindowsAppearance
{
    internal const string Id = "windows";
    internal static bool Active { get; private set; }
    internal static bool Light { get; private set; }
    internal static Color Accent { get; private set; }
    internal static Color Background => SystemParameters.HighContrast ? SystemColors.WindowColor : Light ? Colors.White : Color.FromRgb(25, 25, 25);
    internal static Color Surface => SystemParameters.HighContrast ? SystemColors.ControlColor : Light ? Color.FromRgb(246, 246, 246) : Color.FromRgb(38, 38, 38);
    internal static Color Edge => SystemParameters.HighContrast ? SystemColors.WindowTextColor : Light ? Color.FromRgb(210, 210, 210) : Color.FromRgb(75, 75, 75);
    internal static Color Text => SystemParameters.HighContrast ? SystemColors.WindowTextColor : Light ? Color.FromRgb(27, 27, 27) : Color.FromRgb(245, 245, 245);
    internal static Color SecondaryText => SystemParameters.HighContrast ? SystemColors.WindowTextColor : Light ? Color.FromRgb(84, 84, 84) : Color.FromRgb(198, 198, 198);
    internal static Color Selection => SystemParameters.HighContrast ? SystemColors.HighlightColor : FylrWindow.Blend(Surface, Accent, .23, 255);
    internal static Color Hover => SystemParameters.HighContrast ? SystemColors.ControlColor : FylrWindow.Blend(Surface, Text, .07, 255);

    internal static bool Update(bool enabled)
    {
        var light = enabled && Native.UsesLightBackdrop("Mica");
        var accent = enabled ? SystemAccent(light) ?? SystemParameters.WindowGlassColor : Colors.Transparent;
        if (enabled) accent.A = 255;
        bool changed = enabled != Active || light != Light || accent != Accent;
        (Active, Light, Accent) = (enabled, light, accent);
        return changed;
    }

    // Windows 11 apps draw the accent from the system accent palette: a lighter shade (Light 2) on dark surfaces and a
    // deeper one (Dark 1) on light surfaces. WindowGlassColor is the title-bar colorization and can be blended or faded.
    static Color? SystemAccent(bool light)
    {
        try
        {
            if (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent",
                "AccentPalette", null) is not byte[] { Length: >= 32 } palette) return null;
            var index = (light ? 4 : 1) * 4;
            return Color.FromRgb(palette[index], palette[index + 1], palette[index + 2]);
        }
        catch (Exception error) when (error is System.Security.SecurityException or System.IO.IOException or UnauthorizedAccessException)
        { return null; }
    }

    internal static Color Map(Color original, bool isText)
    {
        if (original.A == 0) return original;
        var maximum = Math.Max(original.R, Math.Max(original.G, original.B));
        var color = isText ? (maximum >= 205 ? Text : SecondaryText)
            : maximum < 39 ? Background
            : maximum < 60 ? Surface
            : maximum < 103 ? Edge
            : original.R > original.G * 1.5 && original.R > original.B * 1.3
                ? (Light ? Color.FromRgb(173, 29, 49) : Color.FromRgb(255, 137, 148))
                : Text;
        color.A = original.A;
        return color;
    }

    internal static void ApplyResources(ResourceDictionary resources)
    {
        Color selectionText = SystemParameters.HighContrast ? SystemColors.HighlightTextColor : Text;
        Color accent = SystemParameters.HighContrast ? SystemColors.HotTrackColor : Accent;
        Put(Text, "FylrThemeText", "FylrPaletteTitle", "FylrPaletteLabel", "FylrSidebarLabel", "FylrButtonGlyph",
            "FylrNavigationGlyph", "FylrThemeButtonTextHighlight", "FylrThemeFieldCaret", "FylrThemeMenuArrow", "FylrThemeToggleKnob");
        Put(SecondaryText, "FylrThemeMenuShortcut", "FylrSideHeading");
        Put(selectionText, "FylrPaletteActiveText", "FylrSidebarTextHighlight");
        Put(Background, "FylrTabSelected", "FylrFieldFill", "FylrScrollTrack");
        Put(Colors.Transparent, "FylrTabSurface");
        Put(Surface, "FylrChromeSurface", "FylrToolbarSurface", "FylrSidebarSurface",
            "FylrThemeMenuFill", "FylrThemeTooltipFill", "FylrThemeToggleFill");
        Put(Edge, "FylrChromeEdge", "FylrPanelEdge", "FylrTabEdge", "FylrSidebarEdge", "FylrThemeMenuEdge", "FylrItemHoverEdge",
            "FylrThemeMenuSeparator", "FylrThemeTooltipEdge", "FylrFieldEdge", "FylrThemeSidebarDivider", "FylrThemeToggleEdge", "FylrThemeScrollThumbEdge");
        Put(Hover, "FylrItemHover", "FylrThemeButtonHover");
        Put(Selection, "FylrItemSelected", "FylrThemeButtonPressed", "FylrThemeFieldSelection");
        Put(accent, "FylrThemeMenuAccent", "FylrThemeWindowFocus", "FylrItemSelectedEdge", "FylrThemeButtonHoverEdge",
            "FylrThemeButtonPressedEdge", "FylrThemeToggleHoverEdge", "FylrThemeToggleEnabledEdge", "FylrThemeToggleEnabled", "FylrThemeSidebarDividerFocus");
        Put(SystemParameters.HighContrast ? SystemColors.HighlightTextColor : ContrastText(accent), "FylrThemeToggleEnabledKnob");
        Put(SystemParameters.HighContrast ? SystemColors.HighlightTextColor : accent, "FylrSidebarHover");
        Put(SystemParameters.HighContrast ? SystemColors.HighlightColor : accent, "FylrSidebarSelected");
        resources["FylrButtonLightMode"] = Id;
        var noShadow = new DropShadowEffect { Opacity = 0 };
        noShadow.Freeze();
        resources["FylrButtonLight"] = resources["FylrTextShadow"] = noShadow;
        resources["FylrButtonBase"] = Brushes.Transparent;
        resources["FylrButtonCornerRadius"] = new CornerRadius(4);
        resources["FylrButtonLightTone"] = accent;
        resources["FylrButtonLightSecondary"] = accent;
        resources["FylrThemeScrollThumbLight"] = SecondaryText;
        resources["FylrThemeScrollThumbDark"] = Edge;

        void Put(Color color, params string[] keys)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            foreach (var key in keys) resources[key] = brush;
        }
    }

    static Color ContrastText(Color color) => .213 * color.ScR + .715 * color.ScG + .072 * color.ScB > .18 ? Colors.Black : Colors.White;
}

sealed partial class FylrWindow
{
    internal bool FollowsWindowsAppearance => prefs.UseWindowsAppearance;

    FrameworkElement WindowsAppearanceOption()
    {
        const string label = "Follow Windows appearance";
        var toggle = Toggle(label, FollowsWindowsAppearance, enabled =>
        {
            prefs.UseWindowsAppearance = enabled;
            ApplyToBrowsers(window => window.ApplyAccentAppearance());
        });
        AutomationProperties.SetName(toggle, label);
        return toggle;
    }
}
