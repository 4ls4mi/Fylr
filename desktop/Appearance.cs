using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fylr;

sealed partial class FylrWindow
{
    StackPanel SettingsPage()
    {
        var page = PageBody();
        page.Children.Add(SettingCard("Updates", $"Version {UpdateChannel.CurrentVersion.ToString(3)}", UpdateSettingsOptions()));
        page.Children.Add(SettingCard("Startup and system tray", "", StartupAndTrayOptions()));

        page.Children.Add(FolderDefaultOptions());

        var switches = new StackPanel();
        switches.Children.Add(Toggle("Group files by type", prefs.Group, value => prefs.Group = value));
        switches.Children.Add(Toggle("Show hidden items", prefs.Hidden, value => prefs.Hidden = value));
        switches.Children.Add(Toggle("Show the selected item’s preview", IsPreviewPaneEnabled, SetPreviewPane));
        switches.Children.Add(Toggle("Expand user directories on Home", prefs.Directories, value => prefs.Directories = value));
        switches.Children.Add(Toggle("Give file cards more space", prefs.WiderItems, value => prefs.WiderItems = value));
        page.Children.Add(SettingCard("File display", "", switches));

        var tabSettings = new StackPanel();
        tabSettings.Children.Add(Toggle("Reopen my tabs at startup", prefs.RestoreTabs, value => prefs.RestoreTabs = value));
        tabSettings.Children.Add(Toggle("Bold the active tab title", prefs.BoldActiveTab, value => { prefs.BoldActiveTab = value; RenderTabs(); }));
        var lastTab = Capsule("\uE8CB", "When closing the last tab · " + prefs.LastTab, () => { });
        lastTab.HorizontalAlignment = HorizontalAlignment.Left;
        SetDropdown(lastTab, new[] { "Go to Home", "Create a new Home tab", "Close window" }.Select(choice => CheckedMenu(choice, prefs.LastTab == choice, () =>
        {
            prefs.LastTab = choice;
            Save();
            RenderContent();
        })));
        tabSettings.Children.Add(lastTab);
        page.Children.Add(SettingCard("Tabs and workspaces", "", tabSettings));

        var searchSettings = new StackPanel();
        searchSettings.Children.Add(Toggle("Include files", prefs.SearchFiles, value => prefs.SearchFiles = value));
        searchSettings.Children.Add(Toggle("Include folders", prefs.SearchFolders, value => prefs.SearchFolders = value));
        searchSettings.Children.Add(Toggle("Exact names only", prefs.SearchExact, value => prefs.SearchExact = value));
        searchSettings.Children.Add(Toggle("Allow small typos", prefs.SearchTypos, value => prefs.SearchTypos = value));
        searchSettings.Children.Add(Toggle("Refresh the index every hour", prefs.SearchAutoRefresh, value => prefs.SearchAutoRefresh = value));
        var searchButtons = new WrapPanel();
        var exclusions = Capsule("\uE721", "Edit excluded paths", () =>
        {
            var value = Prompt("Exclude paths from search", "Enter patterns separated by a semicolon. Example: *\\Temp\\*", string.Join("; ", prefs.SearchExclusions));
            if (value == null) return;
            prefs.SearchExclusions = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            Save();
            RenderContent();
        });
        searchButtons.Children.Add(exclusions);
        searchButtons.Children.Add(Capsule("\uE72C", "Rescan drives", () => { ScheduleIndexRefresh(); Notify("The drive index will refresh shortly."); }));
        searchButtons.Children.Add(Capsule("\uE8CB", $"Result limit · {prefs.SearchLimit:N0}", () =>
        {
            var result = Prompt("Search result limit", "Choose a whole number from 25 to 5,000.", prefs.SearchLimit.ToString());
            if (result == null) return;
            if (!int.TryParse(result, out var limit) || limit < 25 || limit > 5000) { Notify("Enter a number from 25 to 5,000."); return; }
            prefs.SearchLimit = limit;
            Save();
            RenderContent();
        }));
        searchSettings.Children.Add(searchButtons);
        page.Children.Add(SettingCard("Global search", prefs.SearchExclusions.Count == 0 ? "Search indexed files and folders." : $"{prefs.SearchExclusions.Count} excluded path pattern(s).", searchSettings));
        page.Children.Add(PreferenceBackupOptions());

        var extensions = new WrapPanel();
        foreach (var label in new[] { "Archive tools", "Quick view", "Print", "LAN sharing", "Favourites", "Tags", "Windows shell actions" })
        {
            var feature = Pill(Inline("\uE73E", label, Violet, 12), CardSurface, 7, Box(8, 5));
            feature.Margin = new Thickness(0, 0, 7, 6);
            extensions.Children.Add(feature);
        }
        page.Children.Add(SettingCard("Included extensions", "Available in your file context menu.", extensions));

        var appearance = new StackPanel();
        var appearanceHeading = Text("Customization", 21, Ink, FontWeights.SemiBold);
        appearanceHeading.Margin = new Thickness(0, 13, 0, 11);
        appearance.Children.Add(appearanceHeading);
        appearance.Children.Add(TileStyleOptions());
        appearance.Children.Add(PartitionStyleOptions());
        FillThemeColors(appearance);

        var materials = new WrapPanel();
        foreach (var material in Materials)
        {
            var active = material == prefs.Material;
            var button = ButtonFor(Inline(active ? "\uE73E" : "\uE7F8", material, active ? Violet : Ink), () =>
            {
                prefs.Material = material;
                Save();
                ApplyToBrowsers(window => window.ApplyMaterial());
                RenderContent();
            });
            button.Margin = new Thickness(0, 0, 7, 7);
            button.Background = active ? ThemeBrush("#41305F") : CardSurface;
            button.BorderBrush = active ? ThemeBrush("#8F70BA") : Edge;
            button.Padding = Box(12, 7);
            materials.Children.Add(button);
        }
        var materialHelp = !DesktopEffectsEnabled ? "Windows transparency effects are currently unavailable."
            : "Graphite adds fine grain over smoky charcoal. Frosted adds a cool, translucent glass finish. Acrylic, Translucent, Blur, and Glass blend with the desktop. Mica uses your wallpaper.";
        appearance.Children.Add(SettingCard("Window material", materialHelp, materials));
        var backgroundRow = new WrapPanel();
        backgroundRow.Children.Add(Capsule("\uEB9F", "Choose image or video", ChooseBackground));
        if (prefs.Background.Length > 0)
        {
            backgroundRow.Children.Add(Capsule("\uE711", "Clear background", () =>
            {
                prefs.Background = "";
                Save();
                ApplyToBrowsers(window => window.ApplyBackground());
                RenderContent();
            }));
        }
        appearance.Children.Add(SettingCard("Background", prefs.Background.Length > 0 ? Path.GetFileName(prefs.Background) : "Choose one image or looping video for every page.", backgroundRow));
        appearance.Children.Add(AppFontSetting());
        FillAppearanceOptions(appearance);
        page.Children.Add(appearance);
        return page;
    }

    partial void FillThemeColors(StackPanel appearance);
    partial void FillAppearanceOptions(StackPanel appearance);

    void OpenSettings()
    {
        Navigate(Settings);
    }

    Border SettingCard(string title, string subtitle, FrameworkElement control)
    {
        var group = new StackPanel();
        var heading = Text(title, 17, Ink, FontWeights.SemiBold);
        heading.SetResourceReference(TextBlock.ForegroundProperty, "FylrPaletteTitle");
        group.Children.Add(heading);
        if (subtitle.Length > 0)
        {
            var note = Text(subtitle, 12, Muted);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 5, 0, 0);
            group.Children.Add(note);
        }
        control.Margin = new Thickness(0, 12, 0, 0);
        group.Children.Add(control);
        var card = Pill(group, Surface, 12, new Thickness(16), Edge);
        card.SetResourceReference(Border.BorderBrushProperty, "FylrPanelEdge");
        card.Margin = new Thickness(0, 0, 0, 11);
        return card;
    }

    CheckBox Toggle(string label, bool on, Action<bool> change)
    {
        var control = new CheckBox { Content = label, IsChecked = on, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(5, 0, 0, 0) };
        control.Click += (_, _) => { change(control.IsChecked == true); Save(); };
        return control;
    }

    void ChooseBackground()
    {
        var path = ChooseAppearanceMedia("Choose a Fylr background");
        if (path == null) return;
        prefs.Background = path;
        Save();
        ApplyToBrowsers(window => window.ApplyBackground());
        RenderAll();
    }

    static string ImportAsset(string source, string category)
    {
        var dir = Path.Combine(DataDirectory, category);
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, Guid.NewGuid().ToString("N") + Path.GetExtension(source));
        File.Copy(source, target);
        return target;
    }

    void ApplyBackground()
    {
        video?.Close();
        video = null;
        backgroundMedia = null;
        backgroundShade = null;
        background.Children.Clear();
        background.ClipToBounds = true;
        if (BuildAppearanceMedia(prefs.Background, "background", ParseMediaFit(prefs.BackgroundFit)) is { } media)
        {
            backgroundMedia = media;
            video = media as MediaElement;
            backgroundShade = new Border { IsHitTestVisible = false };
            background.Children.Add(media);
            background.Children.Add(backgroundShade);
        }
        ApplyMaterial();
    }

    void ApplyBackgroundSurface() => background.Background = AppearanceBackgroundFill(windowBackdropApplied);

    Brush AppearanceBackgroundFill(bool blend, bool media = false)
    {
        if (RGBFill() is Color fill)
        {
            fill.A = blend ? MaterialTint().Color.A : (byte)255;
            return new SolidColorBrush(fill);
        }
        if (GraphiteChrome && !media) return GraphiteBase(blend);
        if (blend) return MaterialTint();
        if (media) return ThemeBrush("#161428");
        var gradient = new LinearGradientBrush { StartPoint = new Point(.12, 0), EndPoint = new Point(1, .94) };
        gradient.GradientStops.Add(new GradientStop(ThemeColors.Tint(Color.FromRgb(31, 27, 48)), 0));
        gradient.GradientStops.Add(new GradientStop(ThemeColors.Tint(Color.FromRgb(24, 22, 41)), .6));
        gradient.GradientStops.Add(new GradientStop(ThemeColors.Tint(Color.FromRgb(24, 28, 48)), 1));
        return gradient;
    }

    void ChangeIcon(string path, bool forExtension = false)
    {
        var file = ChoosePath(forExtension ? "Choose an icon for this file type" : "Choose a custom icon", null,
            ("Icons and images", [".ico", ".png", ".jpg", ".jpeg", ".bmp", ".webp"]));
        if (file == null) return;
        if (Bitmap(file, 128) == null) { Notify("Fylr could not read that icon."); return; }
        try
        {
            var key = forExtension ? "ext:" + Path.GetExtension(path).ToLowerInvariant() : path;
            prefs.Icons[key] = ImportAsset(file, "icons");
            Save();
            ApplyToBrowsers(window => window.RenderAll());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Notify(error.Message); }
    }
}
