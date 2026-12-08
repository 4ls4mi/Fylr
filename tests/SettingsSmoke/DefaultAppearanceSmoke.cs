using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Fylr;

internal static class DefaultAppearanceSmoke
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static void Run()
    {
        var factory = FylrWindow.LoadDefaultPreferences();
        var current = FylrWindow.LoadDefaultPreferences();
        Check(factory.AppearanceDesignVersion == 2 && factory.WholeAppPreset == "custom" &&
            factory.Material == "Acrylic dark" && factory.TileStyle == TileStyles.InkAndEnamel && factory.Font == "system|Janna LT" && factory.FontScale == 105,
            "the default design uses the actual installer and runtime appearance");
        Check(factory.Layouts["folders"] == "Medium icons" && factory.Layouts["@home"] == "Medium icons" &&
            factory.Layouts["@this-pc"] == "Medium icons" && factory.PickerViews["save"] == "List" &&
            factory.PickerViews["folder"] == "Medium icons" && factory.ControlPanelView == "Large icons" &&
            factory.WindowsSidebarExpanded && !factory.Preview && factory.ShowProtectedSystemFiles == false && factory.WindowsReplacementEnabled == false,
            "fresh installs use the current portable views and keep system file visibility and Windows integration opt-in");
        VerifyViewMigration();
        Check(!WholeAppPresets.RestoreDefaultAppearance(current) && current.AppearanceBeforeDefault == null,
            "selecting Fylr default on a fresh profile makes no changes");

        var source = Directory.CreateTempSubdirectory("Fylr-appearance-reset-");
        var destination = Directory.CreateTempSubdirectory("Fylr-appearance-restore-");
        try
        {
            string Asset(string kind, string extension)
            {
                var directory = source.CreateSubdirectory(kind);
                var path = Path.Combine(directory.FullName, Guid.NewGuid().ToString("N") + extension);
                File.WriteAllText(path, "Fylr appearance backup fixture");
                return path;
            }

            var icon = Asset("icons", ".png");
            var font = Asset("fonts", ".ttf");
            var wallpaper = Asset("background", ".jpg");
            var banner = Asset("banner", ".gif");
            current.WholeAppPreset = WholeAppPresets.Porcelain;
            current.Material = "Mica";
            current.UseWindowsAppearance = true;
            current.WindowsFileIcons = true;
            current.WindowsFolderIcons = true;
            current.SidebarIconColor = "#8AFFB0";
            current.ButtonGlow = false;
            current.ButtonPressedColor = "#99CCDD";
            current.TileStyle = TileStyles.Frostline;
            current.PartitionStyle = PartitionStyles.Pulse;
            current.WindowsPartitionStyle = PartitionStyles.Halo;
            current.AnimatedHighlights = false;
            current.VividHighlights = false;
            current.Font = font + "|Custom Font";
            current.FontScale = 105;
            current.FontColor = "#DDDFFF";
            current.Background = wallpaper;
            current.BackgroundFit = "Contain";
            current.BackgroundOpacity = 66;
            current.BackgroundBlur = 25;
            current.HomeBanner = banner;
            current.ShowHomeBanner = true;
            current.Icons["ext:.txt"] = icon;

            current.Layouts["folders"] = "Details";
            current.QuickAccessFolders = [@"C:Pinned"];
            current.Favorites = [@"C:Favorite"];
            current.PreviousTabs = [@"C:Previous"];
            current.PathHistory = [@"C:History"];
            current.ExplorerFolderViews = [new(@"C:Pinned", new("List", "Name", false, "None"))];
            current.PickerViews["Open"] = "Content";
            current.SidebarWidth = 287;
            current.WindowsReplacementEnabled = true;
            current.OpenDesktopRecycleBinInFylr = true;
            current.WiderItems = false;
            var layouts = current.Layouts;
            var history = current.PathHistory;
            var previous = AppearanceDesignState.Capture(current);

            Check(WholeAppPresets.RestoreDefaultAppearance(current) && WholeAppPresets.IsDefaultAppearance(AppearanceDesignState.Capture(current)),
                "a customized profile resets to the exact fresh-install visual preferences");
            Check(current.Icons.Count == 0 && current.Background.Length == 0 && !current.ShowHomeBanner &&
                current.AppearanceBeforeDefault is { } stored && stored.SameDesign(previous) &&
                File.Exists(icon) && File.Exists(font) && File.Exists(wallpaper) && File.Exists(banner),
                "default artwork appears while prior assignments, font, wallpaper, banner, and source files remain available");
            Check(ReferenceEquals(layouts, current.Layouts) && current.Layouts["folders"] == "Details" &&
                current.ExplorerFolderViews!.Single().Profile.Layout == "List" && current.PickerViews["Open"] == "Content" &&
                current.SidebarWidth == 287 && !current.WiderItems && current.QuickAccessFolders!.SequenceEqual([@"C:Pinned"]) &&
                current.Favorites.SequenceEqual([@"C:Favorite"]) && current.PreviousTabs.SequenceEqual([@"C:Previous"]) &&
                ReferenceEquals(history, current.PathHistory) && current.WindowsReplacementEnabled == true &&
                current.OpenDesktopRecycleBinInFylr == true && current.WindowsPartitionStyle == PartitionStyles.Halo,
                "layout, pins, history, Windows integrations, and the separate Windows finish stay intact");
            var snapshot = current.AppearanceBeforeDefault;
            Check(!WholeAppPresets.RestoreDefaultAppearance(current) && ReferenceEquals(snapshot, current.AppearanceBeforeDefault),
                "reapplying Fylr default preserves the previous appearance snapshot");
            var reopened = JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(current))!;
            Check(WholeAppPresets.RestorePreviousAppearance(reopened) && previous.SameDesign(AppearanceDesignState.Capture(reopened)) &&
                reopened.WindowsReplacementEnabled == true,
                "the prior design can be restored after preferences are reopened");

            var backup = Path.Combine(source.FullName, "appearance.fylrbackup");
            PreferencesBackup.Export(backup, source.FullName, PreferencesBackup.Snapshot(current));
            PreferencesBackup.Schedule(backup, destination.FullName);
            var restoredPath = Path.Combine(destination.FullName, "preferences.json");
            _ = PreferencesBackup.ApplyScheduled(destination.FullName, restoredPath);
            var restored = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(restoredPath))!;
            Check(restored.AppearanceBeforeDefault is { } archived &&
                archived.Icons["ext:.txt"].StartsWith(destination.FullName, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(archived.Icons["ext:.txt"]) && File.Exists(archived.Media.Background) &&
                File.Exists(archived.Media.HomeBanner) && File.Exists(archived.Text.Font.Split('|')[0]),
                "Settings Backup carries assets that are saved in the previous appearance");

            VerifyGallery(previous);
        }
        finally
        {
            source.Delete(recursive: true);
            destination.Delete(recursive: true);
        }
    }

    static void VerifyViewMigration()
    {
        var before = """
            {
              "AppearanceDesignVersion": 2,
              "AppearanceBeforeDefault": null,
              "TileStyle": "violet_echo",
              "Layouts": { "folders": "Large icons", "@home": "Tiles", "@this-pc": "Details", "namespace:shell:RecycleBinFolder": "List" },
              "PickerViews": { "open": "Details", "save": "Tiles" },
              "ExplorerFolderViews": [ { "Path": "C:\\Samples", "Profile": { "Layout": "List", "Sort": "Name", "Group": "None" } } ],
              "Font": "system|Gill Sans MT",
              "FontScale": 130,
              "SidebarWidth": 277,
              "Background": "C:\\Samples\\wallpaper.jpg",
              "Icons": { "ext:.png": "C:\\Samples\\custom.png" },
              "WindowsReplacementEnabled": true,
              "ShowProtectedSystemFiles": true,
              "Recent": [ "C:\\Samples\\picture.png" ],
              "AutomaticUpdates": false,
              "Group": true,
              "ShowPreviewPane": true
            }
            """;
        var updated = PreferenceViewDefaults.Read(before, out var changed);
        Check(changed && updated.Layouts["folders"] == "Medium icons" && updated.Layouts["@home"] == "Medium icons" &&
            updated.PickerViews["folder"] == "Medium icons" && updated.TileStyle == TileStyles.InkAndEnamel && updated.Font == "system|Janna LT" &&
            !updated.Preview && !updated.Group, "older default-valued settings receive the new portable views once");
        Check(updated.Layouts["@this-pc"] == "Details" && updated.Layouts["namespace:shell:RecycleBinFolder"] == "List" &&
            updated.PickerViews["open"] == "Details" && updated.PickerViews["save"] == "Tiles" &&
            updated.ExplorerFolderViews!.Single().Profile.Layout == "List" && updated.FontScale == 130 && updated.SidebarWidth == 277 &&
            updated.Background == @"C:\Samples\wallpaper.jpg" && updated.Icons["ext:.png"] == @"C:\Samples\custom.png" &&
            updated.WindowsReplacementEnabled == true && updated.ShowProtectedSystemFiles && !updated.AutomaticUpdates &&
            updated.Recent.Single() == @"C:\Samples\picture.png",
            "migration preserves per-folder and picker choices, custom font scale and icons, history, and integration settings");

        updated.Layouts["folders"] = "Large icons";
        var reopened = PreferenceViewDefaults.Read(JsonSerializer.Serialize(updated), out changed);
        Check(!changed && reopened.Layouts["folders"] == "Large icons",
            "later preference reads preserve an explicit return to an older default");

        var sparse = PreferenceViewDefaults.Read("""{ "Material": "Mica", "OpenDesktopRecycleBinInFylr": true }""", out changed);
        Check(changed && sparse.Material == "Mica" && sparse.OpenDesktopRecycleBinInFylr == true &&
            sparse.WindowsReplacementEnabled == null && sparse.Layouts["folders"] == "Medium icons",
            "very old profiles retain custom appearance and legacy Windows integration markers");
    }

    static void VerifyGallery(AppearanceDesignState previous)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml")
        });
        var browser = typeof(FylrWindow);
        var window = (FylrWindow)browser.GetConstructors(Instance).Single(method => method.GetParameters().Length == 4)
            .Invoke(["appearance-reset-smoke", true, null, false]);
        var prefs = (Preferences)browser.GetField("prefs", Instance)!.GetValue(window)!;
        previous.Apply(prefs);
        WholeAppPresets.RestoreDefaultAppearance(prefs);
        var gallery = (FrameworkElement)browser.GetMethod("WholeAppPresetOptions", Instance)!.Invoke(window, null)!;
        var buttons = Descendants(gallery).OfType<Button>().ToArray();
        Check(buttons.First(button => AutomationProperties.GetAutomationId(button) == "FylrDefaultAppearance") is { } original &&
            AutomationProperties.GetName(original) == "Apply Fylr default whole-app design" && NeonChrome.GetSelected(original) &&
            buttons.Any(button => AutomationProperties.GetAutomationId(button) == "FylrRestorePreviousAppearance"),
            "the Whole-app design gallery exposes the selected default and a restore action without a window launch");
    }

    static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var descendant in Descendants(child)) yield return descendant;
    }

    static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("PASS: " + description);
    }
}
