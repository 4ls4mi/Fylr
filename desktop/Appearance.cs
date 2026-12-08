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
    FrameworkElement FileDisplayOptions()
    {
        var switches = new StackPanel();
        switches.Children.Add(Toggle("Default to grouping by type", DefaultExplorerFolderView.Group == "Type", value =>
        {
            prefs.Group = value;
            if (prefs.ExplorerFolderDefaults is { } defaults)
                prefs.ExplorerFolderDefaults = defaults with { Group = value ? "Type" : NoExplorerGroup };
        }));
        switches.Children.Add(Toggle("Show hidden items", prefs.Hidden, value => SetExplorerDisplay(() => prefs.Hidden = value)));
        switches.Children.Add(Toggle("Show protected operating system files", prefs.ShowProtectedSystemFiles,
            value => SetExplorerDisplay(() => prefs.ShowProtectedSystemFiles = value)));
        switches.Children.Add(Toggle("Show file name extensions", prefs.ShowFileNameExtensions, value => SetExplorerDisplay(() => prefs.ShowFileNameExtensions = value)));
        switches.Children.Add(Toggle("Show item check boxes", prefs.ShowItemCheckBoxes, value => SetExplorerDisplay(() => prefs.ShowItemCheckBoxes = value)));
        switches.Children.Add(Toggle("Show the selected item’s preview", IsPreviewPaneEnabled, SetPreviewPane));
        switches.Children.Add(Toggle("Expand user directories on Home", prefs.Directories, value => prefs.Directories = value));
        switches.Children.Add(Toggle("Give file cards more space", prefs.WiderItems, value => prefs.WiderItems = value));
        return switches;
    }

    FrameworkElement TabSettingsOptions()
    {
        var options = new StackPanel();
        options.Children.Add(Toggle("Reopen my tabs at startup", prefs.RestoreTabs, value => prefs.RestoreTabs = value));
        options.Children.Add(ExplorerHomeOptions());
        options.Children.Add(Toggle("Bold the active tab title", prefs.BoldActiveTab, value => { prefs.BoldActiveTab = value; RenderTabs(); }));
        var lastTab = Capsule("\uE8CB", "When closing the last tab · " + prefs.LastTab, () => { });
        lastTab.HorizontalAlignment = HorizontalAlignment.Left;
        SetDropdown(lastTab, new[] { "Go to Home", "Create a new Home tab", "Close window" }.Select(choice => CheckedMenu(choice, prefs.LastTab == choice, () =>
        {
            prefs.LastTab = choice;
            Save();
            RenderContent();
        })));
        options.Children.Add(lastTab);
        return options;
    }

    FrameworkElement GlobalSearchSettings()
    {
        var options = new StackPanel();
        options.Children.Add(Toggle("Include files", prefs.SearchFiles, value => prefs.SearchFiles = value));
        options.Children.Add(Toggle("Include folders", prefs.SearchFolders, value => prefs.SearchFolders = value));
        options.Children.Add(Toggle("Exact names only", prefs.SearchExact, value => prefs.SearchExact = value));
        options.Children.Add(Toggle("Allow small typos", prefs.SearchTypos, value => prefs.SearchTypos = value));
        options.Children.Add(Toggle("Refresh the index every hour", prefs.SearchAutoRefresh, value => prefs.SearchAutoRefresh = value));
        var actions = new WrapPanel();
        actions.Children.Add(Capsule("\uE721", "Edit excluded paths", () =>
        {
            var value = Prompt("Exclude paths from search", "Enter patterns separated by a semicolon. Example: *\\Temp\\*", string.Join("; ", prefs.SearchExclusions));
            if (value == null) return;
            prefs.SearchExclusions = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            Save();
            RenderContent();
        }));
        actions.Children.Add(Capsule("\uE72C", "Rescan drives", () => { ScheduleIndexRefresh(immediate: true); Notify("The drive index will refresh shortly."); }));
        actions.Children.Add(Capsule("\uE8CB", $"Result limit · {prefs.SearchLimit:N0}", () =>
        {
            var result = Prompt("Search result limit", "Choose a whole number from 25 to 5,000.", prefs.SearchLimit.ToString());
            if (result == null) return;
            if (!int.TryParse(result, out var limit) || limit < 25 || limit > 5000) { Notify("Enter a number from 25 to 5,000."); return; }
            prefs.SearchLimit = limit;
            Save();
            RenderContent();
        }));
        options.Children.Add(actions);
        return options;
    }

    FrameworkElement IncludedExtensionsOptions()
    {
        var extensions = new WrapPanel();
        foreach (var label in new[] { "Archive tools", "Quick view", "Print", "LAN sharing", "Favourites", "Tags", "Windows shell actions" })
        {
            var feature = Pill(Inline("\uE73E", label, Violet, 12), CardSurface, 7, Box(8, 5));
            feature.Margin = new Thickness(0, 0, 7, 6);
            extensions.Children.Add(feature);
        }
        return extensions;
    }

    FrameworkElement WindowMaterialOptions()
    {
        var materials = new WrapPanel();
        foreach (var material in Materials)
        {
            var active = material == prefs.Material;
            var button = ButtonFor(Inline(active ? "\uE73E" : "\uE7F8", material, active ? Violet : Ink), () =>
            {
                prefs.Material = material;
                MarkWholeAppCustom();
                Save();
                ApplyToBrowsers(window =>
                {
                    window.ApplyMaterial();
                    window.RenderContent(keepCount: true, refreshCommands: false);
                });
                RenderContent();
            });
            button.Margin = new Thickness(0, 0, 7, 7);
            button.Background = active ? ThemeBrush("#41305F") : CardSurface;
            button.BorderBrush = active ? ThemeBrush("#8F70BA") : Edge;
            button.Padding = Box(12, 7);
            materials.Children.Add(button);
        }
        var options = new StackPanel();
        var materialHelp = Text(!DesktopEffectsEnabled ? "Windows transparency effects are currently unavailable."
            : "Carbon Satin adds a smooth neutral finish. Midnight Glass, Ocean Glass and Copper Glass add indigo, teal and warm copper translucent surfaces. Graphite adds fine grain over smoky charcoal. Frosted adds a cool, translucent glass finish. Acrylic, Translucent, Blur, and Glass blend with the desktop. Mica uses your wallpaper.", 12, Muted);
        materialHelp.TextWrapping = TextWrapping.Wrap;
        materialHelp.Margin = new Thickness(0, 0, 0, 10);
        options.Children.Add(materialHelp);
        options.Children.Add(materials);
        return options;
    }

    FrameworkElement BackgroundSettingsOptions()
    {
        var controls = new StackPanel();
        var selected = Text(prefs.Background.Length > 0 ? Path.GetFileName(prefs.Background) : "No background selected", 12, Muted);
        selected.TextWrapping = TextWrapping.Wrap;
        selected.Margin = new Thickness(0, 0, 0, 8);
        controls.Children.Add(selected);
        var actions = new WrapPanel();
        actions.Children.Add(Capsule("\uEB9F", "Choose image or video", ChooseBackground));
        if (prefs.Background.Length > 0)
        {
            actions.Children.Add(Capsule("\uE711", "Clear background", () =>
            {
                prefs.Background = "";
                Save();
                ApplyToBrowsers(window => window.ApplyBackground());
                RenderContent();
            }));
        }
        controls.Children.Add(actions);
        return controls;
    }

    partial void FillThemeColors(StackPanel appearance);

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
        card.Tag = new SettingsCardContent(title, subtitle, control);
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
        if (!FollowsWindowsAppearance && BuildAppearanceMedia(prefs.Background, "background", ParseMediaFit(prefs.BackgroundFit)) is { } media)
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
        if (FollowsWindowsAppearance)
        {
            // As in File Explorer, Mica shows behind the tab strip only; the folder area below stays a solid surface.
            var solid = WindowsAppearance.Background;
            if (!blend) return new SolidColorBrush(solid);
            var clear = Color.FromArgb(0, solid.R, solid.G, solid.B);
            var strip = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(0, 54) };
            strip.GradientStops.Add(new GradientStop(clear, 0));
            strip.GradientStops.Add(new GradientStop(clear, 53 / 54d));
            strip.GradientStops.Add(new GradientStop(solid, 53 / 54d));
            strip.GradientStops.Add(new GradientStop(solid, 1));
            return strip;
        }
        if (WindowMaterials.IsNew(prefs.Material) && !SystemParameters.HighContrast) return WindowMaterials.Surface(prefs.Material, blend);
        if (ModernDesign.Active) return new SolidColorBrush(ModernDesign.Base);
        if (RGBFill() is Color fill)
        {
            fill.A = blend ? MaterialTint().Color.A : (byte)255;
            return new SolidColorBrush(fill);
        }
        if (GraphiteChrome && !media) return GraphiteBase(blend, prefs.WholeAppPreset == WholeAppPresets.Aurora);
        if (blend) return MaterialTint();
        if (media) return ThemeBrush("#161428");
        var aurora = prefs.WholeAppPreset == WholeAppPresets.Aurora;
        var gradient = new LinearGradientBrush { StartPoint = new Point(.12, 0), EndPoint = new Point(1, .94) };
        gradient.GradientStops.Add(new GradientStop(ThemeColors.Tint(aurora ? Color.FromRgb(31, 40, 50) : Color.FromRgb(31, 27, 48)), 0));
        gradient.GradientStops.Add(new GradientStop(ThemeColors.Tint(aurora ? Color.FromRgb(24, 32, 42) : Color.FromRgb(24, 22, 41)), .6));
        gradient.GradientStops.Add(new GradientStop(ThemeColors.Tint(aurora ? Color.FromRgb(23, 29, 38) : Color.FromRgb(24, 28, 48)), 1));
        return gradient;
    }

    void ChangeIcon(string path, bool forExtension = false, Window? owner = null)
    {
        var file = ChoosePickerPath(forExtension ? "Choose an icon for this file type" : "Choose a custom icon", null,
            [("Icons and images", [".ico", ".png", ".jpg", ".jpeg", ".bmp", ".webp"])], owner: owner);
        if (file == null) return;
        if (Bitmap(file, 128) == null) { Notify("Fylr could not read that icon."); return; }
        try
        {
            var key = forExtension ? "ext:" + Path.GetExtension(path).ToLowerInvariant() : path;
            prefs.Icons[key] = ImportAsset(file, "icons");
            Save();
            ApplyToBrowsers(window =>
            {
                if (key.StartsWith(WindowsLocationPrefix, StringComparison.OrdinalIgnoreCase))
                    window.ForEachExplorerPane(pane => pane.shownWindowsScroll = null);
                window.RenderAll();
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Notify(error.Message); }
    }
}
