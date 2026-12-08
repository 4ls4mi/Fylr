using System;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fylr;

internal static class PreferenceViewDefaults
{
    const int Version = 1;

    // Only keys whose defaults changed participate in migration. Known old values
    // come from the 0.3.77 installer and its Preferences fallbacks.
    static readonly JsonObject previous = JsonNode.Parse("""
        {
          "Layouts": { "folders": "Large icons", "@home": "Tiles", "@this-pc": "Tiles" },
          "PickerViews": { "save": null, "folder": null },
          "TileStyle": "violet_echo",
          "WindowsSidebarExpanded": false,
          "Font": "system|Gill Sans MT",
          "FontScale": 125,
          "LastTab": "Close window",
          "InterfaceSounds": true,
          "FeedbackVolume": 65,
          "SidebarWidth": 218,
          "PickerSidebarWidth": null,
          "TaskManagerSpeed": "Normal",
          "TaskManagerTopmost": false,
          "TaskManagerFullAccount": false,
          "Group": true,
          "HomeStorageExpanded": true,
          "HomeRecentActivityExpanded": true,
          "ShowPreviewPane": true,
          "LargePreviewLimitMb": 25,
          "AutoplayVideoPreviews": false
        }
        """)!.AsObject();

    // Rows and preferences added after the first installer profile existed have
    // safe defaults already. For a sparse old JSON, fill the shipped appearance
    // values that profile never set, including the version marker.
    static readonly string[] PortableMissingDefaults =
    [
        "Material", "PartitionStyle", "WholeAppPreset", "AccentColor", "SidebarPreset",
        "SidebarIconColor", "SidebarTextColor", "SidebarHoverColor", "SidebarSelectedColor",
        "ButtonPreset", "ButtonHoverColor", "ButtonPressedColor", "ButtonGlow", "ButtonShape",
        "TextPreset", "TextHighlightColor", "TextShadow", "VividHighlights", "AnimatedHighlights",
        "BackgroundFit", "BackgroundOpacity", "BackgroundDim", "BackgroundBlur", "PauseInactiveMedia",
        "ShowHomeBanner", "HomeBannerHeight", "HomeBannerFit", "FontColor", "BoldActiveTab",
        "AppearanceDesignVersion", "ControlPanelView", "ExplorerLanding", "Hidden", "Directories",
        "WiderItems", "AutoPreviewImages", "AutoPreviewVideos", "AutoPreviewPdfs", "AutoPreviewText",
        "AutoPreviewLists", "FullResolutionPreviews", "MuteVideoPreviews"
    ];

    static JsonObject LoadProfile()
    {
        using var resource = typeof(FylrWindow).Assembly.GetManifestResourceStream("Fylr.DefaultPreferences");
        return resource == null ? new JsonObject() : JsonNode.Parse(resource) as JsonObject ?? new JsonObject();
    }

    internal static Preferences Create() => LoadProfile().Deserialize<Preferences>() ?? new();

    internal static Preferences Read(string json, out bool migrated)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("Expected an object for Fylr settings.");
        var stored = root.Deserialize<Preferences>() ?? new();
        migrated = stored.DefaultViewVersion < Version;
        if (!migrated) return stored;

        var defaults = LoadProfile();
        foreach (var (key, oldValue) in previous)
        {
            if (!defaults.TryGetPropertyValue(key, out var current)) continue;
            if (oldValue is JsonObject oldObject && current is JsonObject currentObject)
            {
                if (root[key] == null) root[key] = new JsonObject();
                if (root[key] is JsonObject destination)
                    foreach (var (entry, baseline) in oldObject)
                        TryReplace(destination, entry, baseline, currentObject[entry]);
            }
            else
            {
                // Keep the size a user set on a specific folder or media choice.
                // The limit, font and layout defaults only replace shipped values.
                TryReplace(root, key, oldValue, current);
            }
        }
        foreach (var key in PortableMissingDefaults)
            if (!root.ContainsKey(key) && defaults.TryGetPropertyValue(key, out var current))
                root[key] = current?.DeepClone();
        root[nameof(Preferences.DefaultViewVersion)] = Version;
        return root.Deserialize<Preferences>() ?? new();

        static void TryReplace(JsonObject target, string key, JsonNode? oldValue, JsonNode? current)
        {
            if (!target.TryGetPropertyValue(key, out var value) || JsonNode.DeepEquals(value, oldValue))
                target[key] = current?.DeepClone();
        }
    }
}
