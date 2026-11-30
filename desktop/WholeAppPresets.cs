namespace Fylr;

static class WholeAppPresets
{
    internal const string Foundry = "foundry";
    // Kept as a source-compatibility alias while old preferences migrate to the fixed theme.
    internal const string Aurora = Foundry;
    internal const string Custom = Foundry;

    internal static string Normalize(string? _) => Foundry;

    internal static void ApplyFoundryDefaults(Preferences prefs)
    {
        prefs.WholeAppPreset = Foundry;
        prefs.SidebarPreset = InterfaceLightingPresets.Aurora;
        prefs.ButtonPreset = InterfaceLightingPresets.Aurora;
        prefs.TextPreset = InterfaceLightingPresets.Aurora;
        prefs.SidebarIconColor = "";
        prefs.SidebarTextColor = "";
        prefs.SidebarHoverColor = "";
        prefs.SidebarSelectedColor = "";
        prefs.SidebarGlow = false;
        prefs.ButtonHoverColor = "";
        prefs.ButtonPressedColor = "";
        prefs.ButtonGlow = false;
        prefs.ButtonShape = "Rounded";
        prefs.TextHighlightColor = "";
        prefs.TextShadow = false;
        prefs.Material = "Graphite";
        prefs.AccentColor = FoundryTheme.Copper;
        prefs.FontColor = "";
        prefs.BackgroundFill = "";
        prefs.OpenDesktopRecycleBinInFylr = false;
        prefs.AppearanceDesignVersion = 2;
    }
}

sealed partial class FylrWindow
{
    // Appearance presets are no longer user-editable; file and drive lighting have their own settings.
    void MarkWholeAppCustom() { }
}
