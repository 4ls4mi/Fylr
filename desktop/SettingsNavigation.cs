using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    string activeSettingsSection = "appearance";
    string settingsSearchQuery = "";
    readonly Dictionary<string, bool> settingsExpansion = new(StringComparer.Ordinal);

    sealed record SettingsCardContent(string Title, string Subtitle, FrameworkElement Control);
    sealed record SettingsSection(string Id, string Title, string Icon, string Summary);
    sealed record SettingsEntry(string Section, string Key, string Title, string Summary, string Keywords,
        Func<FrameworkElement> Build, bool Open = false);

    static readonly SettingsSection[] SettingsSections =
    [
        new("appearance", "Appearance", "\uE790", "Interface styles, typography, colors and backgrounds."),
        new("files", "Files & folders", "\uE8B7", "File display, artwork, drive lighting and previews."),
        new("navigation", "Navigation", "\uE8A7", "Startup, tabs, workspaces and search."),
        new("integrations", "Integrations", "\uE774", "Windows integration and file-picker replacement."),
        new("feedback", "Feedback", "\uE767", "Interface sounds, motion and tooltips."),
        new("updates", "Updates & backup", "\uE895", "App updates and your saved preferences.")
    ];

    SettingsEntry[] SettingsEntries() =>
    [
        new("appearance", "whole-app", "Whole-app design", "Choose one coordinated design for every Fylr-owned window.",
            "whole app preset aurora mint line graphite spectrum graphite mint global theme follow windows light dark shell icons control panel recycle bin picker menu buttons icons text material", WholeAppPresetOptions, true),
        new("appearance", "interface", "Advanced appearance", "Fine-tune the sidebar, buttons and text after choosing a whole-app design.",
            "design preset sidebar left panel navigation icons color colors colour colours hover selected pressed button shape glow highlight shadow text", InterfaceAppearanceOptions),
        new("appearance", "font", "App font", "Font family, size and text color.", "typography font size import scale color", AppFontSetting),
        new("appearance", "accent", "Accent color", "Choose the accent used by app surfaces and menus.", "theme colors palette tint",
            () => SettingsGroup(FillThemeColors)),
        new("appearance", "material", "Window material", "Graphite, frosted glass and other window finishes.", "acrylic mica translucent blur transparency graphite frosted glass",
            WindowMaterialOptions),
        new("appearance", "background", "Background", "Choose a still image or looping video.", "wallpaper media image video", BackgroundSettingsOptions),
        new("appearance", "effects", "Background effects", "Opacity, dimming, blur and background fit.", "media opacity darken blur fit fill pause video", BackgroundEffectsOptions),
        new("appearance", "banner", "Home banner", "A separate image or video for Home.", "media banner height fit home", HomeBannerOptions),
        new("files", "display", "File display", "Choose what appears in folders and on Home.", "hidden grouping group type directories preview cards space file name extensions checkbox check boxes selection", FileDisplayOptions, true),
        new("files", "tiles", "File & folder lighting", "Choose artwork for file and folder tiles.", "design icon tile folder style neon artwork", TileStyleOptions),
        new("files", "partitions", "Partition lighting", "Choose drive meters and their hover highlight.", "drive storage capacity percentage bar partition neon", PartitionStyleOptions),
        new("files", "media-player", "Media player", "Choose an installed player and thumbnail sound.", "video player windows media vlc potplayer thumbnail sound quick view", MediaPlayerOptions),
        new("files", "preview", "Icons & previews", "Fallback icons, preview formats and loading limits.", "image video audio pdf text folder archive resolution autoplay mute info panel windows icons",
            () => SettingsGroup(FillIconAndPreviewOptions)),
        new("navigation", "startup", "Startup and system tray", "Choose how Fylr starts and stays available.", "launch sign in login startup tray background hidden", StartupAndTrayOptions, true),
        new("navigation", "tabs", "Tabs and workspaces", "Restore tabs, save split workspaces and choose what closing a tab does.", "reopen bold active tabs close window home workspace split panes ten divider", TabSettingsOptions),
        new("navigation", "search", "Global search", prefs.SearchExclusions.Count == 0 ? "Choose search behavior, indexing and excluded paths." : $"{prefs.SearchExclusions.Count} excluded path pattern(s). Choose search behavior and indexing.", "find exact names typos index rescan drives excluded paths result limit files folders", GlobalSearchSettings),
        new("integrations", "windows", "Windows replacement", "One switch for supported Windows replacements, including Task Manager.", "edge browser picker open save file dialogs default windows associations task manager recycle bin explorer start shortcut", FolderDefaultOptions, true),
        new("integrations", "task-manager-provider", "Task Manager app", "Choose which Task Manager Fylr opens.", "Argus processes network limiter download app limits companion", TaskManagerProviderOptions, true),
        new("integrations", "extensions", "Included extensions", "Available from the file context menu.", "archive zip quick view print lan sharing favourites tags shell actions", IncludedExtensionsOptions),
        new("feedback", "sounds", "Interface sounds", "Per-event mute, volume and six sound sets for interface and file actions.", "audio volume hover click copy paste delete confirmation test sound mute selection navigation tabs resize notification split glass digital warm wood arcade", InterfaceSoundOptions, true),
        new("feedback", "motion", "File and folder effects", "Artwork emphasis and highlight animation.", "vivid animated highlights motion lighting", FileArtworkEffectsOptions),
        new("feedback", "tooltips", "Tooltips", "Choose the delay before tooltips appear.", "hover delay timing tips", () => SettingsGroup(FillTooltipOptions)),
        new("feedback", "window-controls", "Window controls", "Amber minimizes, mint maximizes, and coral closes.", "minimize maximize restore close function colors hover", WindowControlsPreview),
        new("updates", "updates", "Updates", $"Version {UpdateChannel.CurrentVersion.ToString(3)} · Check for the latest Fylr release.", "version release automatic updates install download", UpdateSettingsOptions, true),
        new("updates", "backup", "Settings backup", "Export, import or restore your preferences.", "backup restore export import favourites workspaces tags custom icons fonts", PreferenceBackupOptions)
    ];

    StackPanel SettingsPage()
    {
        var page = PageBody();
        page.MaxWidth = 1160;
        page.Resources[typeof(ComboBox)] = FindResource("FylrSettingsComboBox");
        page.Resources[typeof(Slider)] = FindResource("FylrSettingsSlider");
        page.Resources[typeof(RadioButton)] = FindResource("FylrSettingsRadioButton");
        // Keep configuration labels crisp even when a file-name glow is selected.
        var labels = new Style(typeof(TextBlock), (Style)FindResource(typeof(TextBlock)));
        labels.Setters.Add(new Setter(EffectProperty, null));
        page.Resources[typeof(TextBlock)] = labels;
        var access = new Style(typeof(AccessText), (Style)FindResource(typeof(AccessText)));
        access.Setters.Add(new Setter(EffectProperty, null));
        page.Resources[typeof(AccessText)] = access;

        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        var search = new TextBox { Text = settingsSearchQuery, MinHeight = 38, MinWidth = 180, MaxWidth = 500, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(search, "Search settings");
        search.ToolTip = "Search settings, such as font, hover, Edge or startup";
        var searchLabel = new Label { Content = "_Search settings", Target = search, Padding = new Thickness(0, 0, 12, 0), Foreground = Muted, VerticalAlignment = VerticalAlignment.Center };
        searchRow.Children.Add(searchLabel);
        searchRow.Children.Add(search);
        page.Children.Add(searchRow);

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var navigation = new WrapPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 0, 18, 0) };
        var content = new StackPanel();
        Grid.SetColumn(content, 1);
        layout.Children.Add(navigation);
        layout.Children.Add(content);
        page.Children.Add(layout);

        var entries = SettingsEntries();
        var navigationButtons = new List<(SettingsSection Section, Button Button, TextBlock Label)>();
        var searchDelay = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(180) };
        searchDelay.Tick += (_, _) => { searchDelay.Stop(); ShowEntries(); };
        page.Unloaded += (_, _) => searchDelay.Stop();
        foreach (var section in SettingsSections)
        {
            var label = (StackPanel)Inline(section.Icon, section.Title, Ink, 12);
            var caption = label.Children.OfType<TextBlock>().Last();
            caption.TextWrapping = TextWrapping.Wrap;
            caption.MaxWidth = 108;
            var button = ButtonFor(label, () =>
            {
                activeSettingsSection = section.Id;
                settingsSearchQuery = "";
                search.Text = "";
                searchDelay.Stop();
                ShowEntries();
                scroll.ScrollToTop();
            });
            button.Style = (Style)FindResource("FylrSettingsSectionButton");
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Margin = new Thickness(0, 0, 0, 5);
            button.Width = 162;
            AutomationProperties.SetName(button, section.Title + " settings");
            navigation.Children.Add(button);
            navigationButtons.Add((section, button, caption));
        }
        search.TextChanged += (_, _) =>
        {
            settingsSearchQuery = search.Text;
            searchDelay.Stop();
            searchDelay.Start();
        };
        search.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape || search.Text.Length == 0) return;
            search.Clear();
            args.Handled = true;
        };
        layout.SizeChanged += (_, args) =>
        {
            var compact = args.NewSize.Width < 700;
            layout.ColumnDefinitions[0].Width = compact ? new GridLength(0) : new GridLength(180);
            navigation.Orientation = compact ? Orientation.Horizontal : Orientation.Vertical;
            navigation.Margin = compact ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, 18, 0);
            Grid.SetColumnSpan(navigation, compact ? 2 : 1);
            Grid.SetRow(content, compact ? 1 : 0);
            foreach (var (_, button, caption) in navigationButtons)
            {
                button.Width = compact ? double.NaN : 162;
                button.Margin = compact ? new Thickness(0, 0, 6, 6) : new Thickness(0, 0, 0, 5);
                caption.MaxWidth = compact ? double.PositiveInfinity : 108;
            }
        };
        ShowEntries();
        return page;

        void ShowEntries()
        {
            content.Children.Clear();
            var query = settingsSearchQuery.Trim();
            var searching = query.Length > 0;
            var section = SettingsSections.FirstOrDefault(item => item.Id == activeSettingsSection) ?? SettingsSections[0];
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var shown = entries.Where(entry => searching
                ? words.All(word => (entry.Title + " " + entry.Summary + " " + entry.Keywords).Contains(word, StringComparison.CurrentCultureIgnoreCase))
                : entry.Section == section.Id).ToArray();
            foreach (var (item, button, _) in navigationButtons)
                NeonChrome.SetSelected(button, !searching && item.Id == section.Id);
            var heading = Text(searching ? "Search results" : section.Title, 21, Ink, FontWeights.SemiBold);
            heading.Margin = new Thickness(0, 0, 0, 5);
            content.Children.Add(heading);
            var summary = Text(searching ? $"{shown.Length} matching setting sections" : section.Summary + " Changes save automatically.", 12, Muted);
            summary.TextWrapping = TextWrapping.Wrap;
            summary.Margin = new Thickness(0, 0, 0, 16);
            AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
            content.Children.Add(summary);
            if (shown.Length == 0)
            {
                var empty = Text("No settings found. Try a word such as font, preview or startup.", 13, Muted);
                empty.TextWrapping = TextWrapping.Wrap;
                content.Children.Add(empty);
            }
            foreach (var entry in shown) content.Children.Add(SettingsDisclosure(entry, searching));
        }
    }

    FrameworkElement SettingsDisclosure(SettingsEntry entry, bool searching)
    {
        var header = new StackPanel();
        header.Children.Add(Text(entry.Title, 14, Ink, FontWeights.SemiBold));
        var note = Text(entry.Summary, 11.5, Muted);
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 4, 0, 0);
        header.Children.Add(note);
        var expander = new Expander
        {
            Header = header,
            Style = (Style)FindResource("FylrSettingsExpander"),
            IsExpanded = searching || settingsExpansion.GetValueOrDefault(entry.Key, entry.Open),
            Margin = new Thickness(0, 0, 0, 9)
        };
        AutomationProperties.SetName(expander, entry.Title);
        void EnsureContent()
        {
            if (expander.Content != null) return;
            var body = SettingsBody(entry.Build());
            body.Margin = new Thickness(14, 0, 14, 14);
            expander.Content = body;
        }
        expander.Expanded += (_, _) => { EnsureContent(); if (!searching) settingsExpansion[entry.Key] = true; };
        expander.Collapsed += (_, _) => { if (!searching) settingsExpansion[entry.Key] = false; };
        if (expander.IsExpanded) EnsureContent();
        return expander;
    }

    static FrameworkElement SettingsBody(FrameworkElement element)
    {
        if (element is Border { Tag: SettingsCardContent information, Child: Panel group })
        {
            group.Children.Remove(information.Control);
            information.Control.Margin = new Thickness(0);
            return information.Control;
        }
        return element;
    }

    static FrameworkElement SettingsGroup(Action<StackPanel> fill)
    {
        var group = new StackPanel();
        fill(group);
        if (group.Children.Count != 1) return group;
        var only = (FrameworkElement)group.Children[0];
        group.Children.Clear();
        return SettingsBody(only);
    }
}
