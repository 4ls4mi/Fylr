using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

// Run on an interactive Windows desktop:
// dotnet run --project tests/SettingsSmoke -- artifacts/settings
// Uses the real frame and Settings controls, with the app's visual-test guard to
// avoid reading or writing the user's preferences and without starting services.
// Pass --windows-replacement to run just the switch checks against temporary state.
internal static class Program
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Type Browser = Assembly.Load("Fylr.Desktop").GetType("Fylr.FylrWindow", true)!;

    [STAThread]
    static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Settings smoke tests require Windows WPF.");
        if (args is ["--control-panel"])
        {
            ControlPanelAppearanceSmoke.Run();
            return 0;
        }
        if (args is ["--partition-lighting"])
        {
            PartitionLightingSmoke.Run();
            return 0;
        }
        if (args is ["--interaction"])
        {
            InteractionHighlightSmoke.Run();
            return 0;
        }
        if (args is ["--default-appearance"])
        {
            DefaultAppearanceSmoke.Run();
            return 0;
        }
        if (args is ["--system-views"])
        {
            SystemViewsSmoke.Run();
            return 0;
        }
        CheckStartupTabs();
        WindowsReplacementSmoke.Run();
        if (args is ["--windows-replacement"]) return 0;
        var output = Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/settings");
        Directory.CreateDirectory(output);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml")
        });
        Window? window = null;
        try
        {
            var constructor = Browser.GetConstructors(Instance).Single(candidate => candidate.GetParameters().Length == 4);
            window = (Window)constructor.Invoke(["settings-smoke", true, null, false]);
            var preferences = Field(window, "prefs");
            if (args is ["--sidebar"])
            {
                CheckCompactSidebar(window, preferences);
                return 0;
            }
            if (args is ["--picker-chrome"])
            {
                CheckPickerChrome(window);
                return 0;
            }
            var before = JsonSerializer.Serialize(preferences, preferences.GetType());
            var tabs = (IList)Field(window, "tabs");
            tabs[0]!.GetType().GetField("Location", Instance)!.SetValue(tabs[0], "@settings");
            Invoke(window, "BuildFrame");
            Invoke(window, "RenderAll");
            Invoke(window, "ApplyBackgroundSurface");
            window.Width = 1280;
            window.Height = 900;
            window.ShowActivated = true;
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.Show();
            window.Activate();
            Pump();

            var chrome = (DockPanel)Field(window, "chrome");
            CheckTitleStrip(window, chrome);
            CheckFrameButtons(window, chrome);
            CheckNavigationPanel(window, output);
            CheckDriveRail(window, polished: !SystemParameters.HighContrast);
            if (!SystemParameters.HighContrast)
            {
                Check(app.Resources["FylrChromeSurface"] is LinearGradientBrush { GradientStops.Count: >= 5 } sheen &&
                    sheen.GradientStops[0].Color.R > sheen.GradientStops[2].Color.R &&
                    sheen.GradientStops[1].Offset < .03,
                    "The Fylr chrome does not contain a tight, fading reflected edge.");
                var translucent = Color.FromArgb(71, 31, 47, 62);
                var reflection = Fylr.WindowMaterials.Reflect(translucent, translucent, 1);
                Check(reflection.GradientStops.All(stop => stop.Color.A == translucent.A),
                    "Surface reflections change a custom material's opacity.");
            }

            var scroll = (ScrollViewer)Field(window, "scroll");
            var page = (FrameworkElement)scroll.Content;
            Check(Find<Expander>(page, "Whole-app design").IsExpanded, "The whole-app design gallery is not expanded by default.");
            Check(Find<Expander>(page, "Advanced appearance").Content == null, "Advanced customization was built eagerly.");
            Check(Find<Button>(page, "Apply Mint Line whole-app design") != null, "Mint Line is missing from the whole-app gallery.");
            Check(Find<Button>(page, "Apply Graphite Spectrum whole-app design") != null, "Graphite Spectrum is missing from the whole-app gallery.");
            Check(Find<Button>(page, "Apply Graphite Mint whole-app design") != null, "Graphite Mint is missing from the whole-app gallery.");
            Check(Descendants<ComboBox>(page).Count(control => control.IsVisible) == 0, "The preset gallery unexpectedly exposes advanced color dropdowns.");
            Capture(window, Path.Combine(output, "appearance-100.png"));

            var originalChrome = (string)app.Resources["FylrButtonLightMode"];
            var windowsAppearance = Find<CheckBox>(page, "Follow Windows appearance");
            windowsAppearance.IsChecked = true;
            windowsAppearance.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(100);
            Check((string)app.Resources["FylrButtonLightMode"] == "windows", "Windows appearance did not replace the gallery palette.");
            Check(app.Resources["FylrChromeSurface"] is SolidColorBrush && app.Resources["FylrFieldFill"] is SolidColorBrush,
                "Fylr reflections leaked into Follow Windows appearance.");
            Check(window.FontFamily.Source is "Segoe UI Variable Text" || window.FontFamily.Source == SystemFonts.MessageFontFamily.Source, "Windows appearance did not use the system font.");
            Check((string)preferences.GetType().GetProperty("WholeAppPreset")!.GetValue(preferences)! == "aurora", "Windows appearance discarded the current Fylr preset.");
            CheckTitleStrip(window, chrome);
            CheckFrameButtons(window, chrome);
            CheckDriveRail(window, polished: false);
            Capture(window, Path.Combine(output, "appearance-windows.png"));
            var restoredToggle = Find<CheckBox>((FrameworkElement)scroll.Content, "Follow Windows appearance");
            restoredToggle.IsChecked = false;
            restoredToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(100);
            Check((string)app.Resources["FylrButtonLightMode"] == originalChrome, "Disabling Windows appearance did not restore the Fylr palette.");

            foreach (var modernId in new[] { "obsidian_studio", "porcelain_orbit", "chromatic_glass" })
            {
                Browser.GetMethod("ApplyWholeAppPreset", Instance)!.Invoke(window, [modernId]);
                Pump(100);
                Check((string)preferences.GetType().GetProperty("WholeAppPreset")!.GetValue(preferences)! == modernId,
                    modernId + " did not remain selected.");
                Check((string)app.Resources["FylrButtonLightMode"] == modernId, modernId + " retained legacy chrome.");
                var foreground = ((SolidColorBrush)app.Resources["FylrThemeText"]).Color;
                if (modernId == "porcelain_orbit") Check(foreground.R < 80, "Porcelain needs dark text on light surfaces.");
                Capture(window, Path.Combine(output, "preset-" + modernId + ".png"));
            }
            var originalPreferences = JsonSerializer.Deserialize(before, preferences.GetType())!;
            var applyPreset = Browser.GetMethod("ApplyWholeAppPreset", Instance)!;
            var presetCases = new[]
            {
                ("mint_line", "frostline", "tideglass", "#38E4C6"),
                ("graphite_spectrum", "polar_flare", "lightpipe", "#63D8F0"),
                ("graphite_mint", "tidal_arc", "tideglass", "#45DCC4")
            };
            foreach (var (id, tile, partition, accent) in presetCases)
            {
                applyPreset.Invoke(window, [id]);
                Pump(100);
                Check((string)preferences.GetType().GetProperty("WholeAppPreset")!.GetValue(preferences)! == id,
                    id + " was not saved as the active whole-app preset.");
                Check((string)preferences.GetType().GetProperty("TileStyle")!.GetValue(preferences)! == tile,
                    id + " did not update file and folder artwork.");
                Check((string)preferences.GetType().GetProperty("PartitionStyle")!.GetValue(preferences)! == partition,
                    id + " did not update partition lighting.");
                Check((string)preferences.GetType().GetProperty("Material")!.GetValue(preferences)! == "Graphite",
                    id + " did not apply the graphite window material.");
                Check((string)preferences.GetType().GetProperty("AccentColor")!.GetValue(preferences)! == accent,
                    id + " did not apply its accent palette.");
                var menuAccent = (SolidColorBrush)app.Resources["FylrThemeMenuAccent"];
                var expectedAccent = (Color)ColorConverter.ConvertFromString(accent);
                Check(menuAccent.Color.Equals(expectedAccent),
                    id + " did not reach shared menus and controls.");
                Check(((CornerRadius)app.Resources["FylrButtonCornerRadius"]).Equals(new CornerRadius(6)),
                    id + " did not apply the shared button geometry.");
                Check(app.Resources["FylrCategory5Icon"] is ImageSource,
                    id + " did not refresh Control Panel category artwork.");
                page = (FrameworkElement)scroll.Content;
                Capture(window, Path.Combine(output, "preset-" + id + ".png"));
            }

            foreach (var property in preferences.GetType().GetProperties(Instance).Where(property => property.CanWrite))
                property.SetValue(preferences, property.GetValue(originalPreferences));
            Invoke(window, "ApplyAccentAppearance");
            Pump(100);
            page = (FrameworkElement)scroll.Content;

            var addressCommand = Browser.GetMethod("AddressCommandExecutable", BindingFlags.Static | BindingFlags.NonPublic)!;
            Check((string?)addressCommand.Invoke(null, ["cmd"]) == "cmd.exe", "Typing cmd in the address field does not resolve to Command Prompt.");
            Check((string?)addressCommand.Invoke(null, ["CMD.EXE"]) == "cmd.exe", "The cmd.exe address alias is not case-insensitive.");
            Check((string?)addressCommand.Invoke(null, ["powershell"]) == "powershell.exe", "PowerShell address launch is not supported.");
            Check((string?)addressCommand.Invoke(null, ["pwsh"]) == "pwsh.exe", "PowerShell 7 address launch is not supported.");
            Check((string?)addressCommand.Invoke(null, ["wt"]) == "wt.exe", "Windows Terminal address launch is not supported.");
            Check(addressCommand.Invoke(null, ["not-a-command"]) == null, "An unknown address was incorrectly treated as a terminal command.");

            var sections = new[]
            {
                ("Appearance", "Whole-app design"), ("Files & folders", "File display"),
                ("Navigation", "Startup and system tray"), ("Integrations", "Windows replacement"),
                ("Feedback", "Interface sounds"), ("Updates & backup", "Updates")
            };
            foreach (var (label, disclosure) in sections)
            {
                Click(Find<Button>(page, label + " settings"));
                Check(Find<Expander>(page, disclosure).IsExpanded, label + " did not show its default settings.");
                CheckWidths(page);
                Capture(window, Path.Combine(output, Slug(label) + "-100.png"));
            }
            Click(Find<Button>(page, "Integrations settings"));
            var replacements = Find<Expander>(page, "Windows replacement");
            Check(Descendants<CheckBox>(replacements).Count() == 1, "Windows replacements should have one switch.");
            Check(!Find<CheckBox>(replacements, "Use Fylr for Windows replacements").IsEnabled,
                "A visual test can change the Windows replacements of the running user.");

            Click(Find<Button>(page, "Appearance settings"));
            Find<Expander>(page, "Advanced appearance").IsExpanded = true;
            Pump();
            var details = Find<Expander>(page, "Colors and effects");
            Check(!details.IsExpanded, "Advanced color controls are expanded by default.");
            var search = Find<TextBox>(page, "Search settings");
            search.Text = "sidebar color";
            Wait(() => Descendants<Expander>(page).Any(control => AutomationProperties.GetName(control) == "Colors and effects" && control.IsExpanded), "Sidebar color search did not complete.");
            Check(Find<Expander>(page, "Advanced appearance").IsExpanded, "Sidebar color search did not find advanced customization.");
            Check(Find<Expander>(page, "Colors and effects").IsExpanded, "Search did not reveal matching advanced controls.");
            Capture(window, Path.Combine(output, "search-sidebar-color.png"));
            search.Text = "Edge";
            Wait(() => Descendants<Expander>(page).Any(control => AutomationProperties.GetName(control) == "Windows replacement"), "Edge search did not complete.");
            Check(Find<Expander>(page, "Windows replacement").IsExpanded, "Edge search did not find the integration settings.");
            search.Text = "no-such-setting-4815";
            Wait(() => !Descendants<Expander>(page).Any(), "Empty search did not complete.");
            Check(!Descendants<Expander>(page).Any(), "Empty search shows unrelated settings.");
            search.Clear();
            Wait(() => Descendants<Expander>(page).Any(control => AutomationProperties.GetName(control) == "Advanced appearance"), "Clearing search did not restore Appearance.");
            var advanced = Find<Expander>(page, "Advanced appearance");
            Check(advanced.IsExpanded, "Clearing search did not restore the remembered advanced-settings expansion state.");
            Pump();
            Check(!Find<Expander>(page, "Colors and effects").IsExpanded, "Searching changed the remembered color-controls expansion state.");

            var selector = Find<ComboBox>(page, "Left sidebar design");
            Check(ReferenceEquals(selector.Style, app.FindResource("FylrSettingsComboBox")), "The selector is using the native white template.");
            selector.BringIntoView();
            Pump();
            selector.Focus();
            SendKey(selector, Key.F4);
            Pump();
            Check(selector.IsDropDownOpen, "F4 did not open the preset selector.");
            var popup = (Popup)selector.Template.FindName("PART_Popup", selector);
            Check(popup.IsOpen && popup.Child is Border, "The selector popup did not open.");
            var popupBorder = (Border)popup.Child;
            static bool IsDark(Color color) => Math.Max(color.R, Math.Max(color.G, color.B)) < 180;
            Check(popupBorder.Background switch
                {
                    SolidColorBrush fill => IsDark(fill.Color),
                    GradientBrush fill => fill.GradientStops.All(stop => IsDark(stop.Color)),
                    _ => false
                },
                "The selector popup is not dark.");
            Check(popupBorder.ActualWidth + 1 >= selector.ActualWidth, "The selector popup is narrower than its selected text field.");
            Capture(popupBorder, Path.Combine(output, "preset-dropdown.png"));
            SendKey(selector, Key.Escape);
            Pump();
            Check(!selector.IsDropDownOpen, "Escape did not close the preset selector.");

            // The 150% fixture scales the real UI while retaining a 1280-pixel host.
            // It checks the reduced logical viewport; it is not an OS DPI-setting test.
            ((FrameworkElement)window.Content).LayoutTransform = new ScaleTransform(1.5, 1.5);
            Pump();
            foreach (var (label, disclosure) in sections)
            {
                Click(Find<Button>(page, label + " settings"));
                Check(Find<Expander>(page, disclosure).IsExpanded, label + " was inaccessible at 150% scale.");
                CheckWidths(page);
                Capture(window, Path.Combine(output, Slug(label) + "-150.png"));
            }
            Click(Find<Button>(page, "Appearance settings"));
            var font = Find<Expander>(page, "App font");
            font.IsExpanded = true;
            Pump();
            var slider = Find<Slider>(page, "App font size percentage");
            Check(ReferenceEquals(slider.Style, app.FindResource("FylrSettingsSlider")), "Font size uses the native slider template.");
            slider.BringIntoView();
            Pump();
            CheckWidths(page);
            Capture(window, Path.Combine(output, "font-150.png"));

            ((FrameworkElement)window.Content).LayoutTransform = Transform.Identity;
            var folder = Path.Combine(Path.GetTempPath(), "Fylr-empty-space-menu-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "fixture.txt"), "context menu fixture");
            try
            {
                var browserTabs = (IList)Field(window, "tabs");
                browserTabs[0]!.GetType().GetField("Location", Instance)!.SetValue(browserTabs[0], folder);
                Invoke(window, "RenderContent");
                Pump();
                var browserScroll = (ScrollViewer)Field(window, "scroll");
                Check(browserScroll.ContextMenu != null, "The file viewport has no empty-space context menu.");
                Check(ReferenceEquals(browserScroll.Background, Brushes.Transparent), "The file viewport background is not hit-testable.");
                var contextPanels = Descendants<Panel>((DependencyObject)browserScroll.Content!)
                    .Where(panel => panel.ContextMenu != null).ToList();
                Check(contextPanels.Count >= 2, "The file body and its item layout do not both expose empty-space context menus.");
                var contentPanel = contextPanels.First(panel => !ReferenceEquals(panel, browserScroll.Content));
                Check(ReferenceEquals(contentPanel.Background, Brushes.Transparent), "The file layout background is not hit-testable.");
                var backgroundMenu = contentPanel.ContextMenu!;
                backgroundMenu.IsOpen = true;
                Pump();
                var menuItems = backgroundMenu.Items.OfType<MenuItem>().ToList();
                var newMenu = menuItems.FirstOrDefault(item => item.Header?.ToString() == "New");
                Check(newMenu != null, "The empty-space menu is missing New.");
                Check(newMenu!.Items.OfType<MenuItem>().Any(item => item.Header?.ToString() == "Folder") &&
                    newMenu.Items.OfType<MenuItem>().Any(item => item.Header?.ToString() == "Text document"),
                    "The empty-space New submenu is missing Folder or Text document.");
                // Since 0.3.80 Paste, Undo, Redo, Refresh and Select all are the menu's top icon row (buttons named for screen
                // readers), so a command counts when it is a menu entry, an icon-row button or inside a submenu.
                var iconCommands = backgroundMenu.Items.OfType<UIElement>().Where(item => item is not MenuItem)
                    .SelectMany(item => Descendants<ButtonBase>(item)).Select(button => AutomationProperties.GetName(button)).ToHashSet();
                static IEnumerable<MenuItem> AllMenuItems(ItemsControl root) =>
                    root.Items.OfType<MenuItem>().SelectMany(item => new[] { item }.Concat(AllMenuItems(item)));
                bool HasCommand(string label) => iconCommands.Contains(label) || AllMenuItems(backgroundMenu).Any(item => item.Header?.ToString() == label);
                Check(HasCommand("Paste"), "The empty-space menu is missing Paste.");
                Check(HasCommand("Select all"), "The empty-space menu is missing Select all.");
                Check(menuItems.Any(item => item.Header?.ToString() == "Sort by"), "The empty-space menu is missing Sort by.");
                Check(menuItems.Any(item => item.Header?.ToString() == "View"), "The empty-space menu is missing View.");
                Check(HasCommand("Refresh"), "The empty-space menu is missing Refresh.");
                Check(HasCommand("Undo") && HasCommand("Properties") && HasCommand("Invert selection"),
                    "The empty-space menu lost Undo, Properties or Invert selection.");
                var view = menuItems.Single(item => item.Header?.ToString() == "View");
                var show = view.Items.OfType<MenuItem>().Single(item => item.Header?.ToString() == "Show");
                var options = show.Items.OfType<MenuItem>().ToArray();
                Check(options.Select(item => item.Header?.ToString()).Take(3).SequenceEqual(new[] { "File name extensions", "Hidden items", "Item check boxes" }),
                    "The Explorer display controls are missing or out of order.");
                backgroundMenu.IsOpen = false;
                options[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                options[2].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump();
                var checkbox = Find<CheckBox>((DependencyObject)browserScroll.Content!, "Select fixture.txt");
                checkbox.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(checkbox.IsChecked == true, "The item checkbox did not drive file selection.");
                Check(File.Exists(Path.Combine(folder, "fixture.txt")), "Changing Explorer display options modified a file.");
                options[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                options[2].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump();

                var windowsMode = preferences.GetType().GetProperty("UseWindowsAppearance")!;
                windowsMode.SetValue(preferences, true);
                Invoke(window, "ApplyAccentAppearance");
                var fixturePath = Path.Combine(folder, "fixture.txt");
                Wait(() => Descendants<Border>((DependencyObject)browserScroll.Content!)
                    .Where(item => Equals(item.Tag, fixturePath)).Any(item => Descendants<Image>(item).Any(image => image.Source is BitmapSource)),
                    "Windows appearance did not load the actual Shell icon for a displayed file.");
                windowsMode.SetValue(preferences, false);
                Invoke(window, "ApplyAccentAppearance");
            }
            finally { Directory.Delete(folder, true); }

            var after = JsonSerializer.Serialize(preferences, preferences.GetType());
            if (before != after)
            {
                using var initial = JsonDocument.Parse(before);
                using var final = JsonDocument.Parse(after);
                var changed = initial.RootElement.EnumerateObject().Where(property =>
                    !final.RootElement.TryGetProperty(property.Name, out var current) || !JsonElement.DeepEquals(property.Value, current))
                    .Select(property => property.Name)
                    .Concat(final.RootElement.EnumerateObject().Where(property => !initial.RootElement.TryGetProperty(property.Name, out _))
                        .Select(property => property.Name));
                throw new InvalidOperationException("Browsing settings changed existing preferences: " + string.Join(", ", changed));
            }
            AddressBarSmoke.Run(window);
            Console.WriteLine("PASS: terminal commands in the address bar, all three whole-app presets, shared theme resources, six settings categories, lazy editors, search, dark controls, keyboard handlers, scaled layout bounds, empty-space file context menu and unchanged preferences.");
            Console.WriteLine("Actual WPF captures: " + output);
            return 0;
        }
        catch (Exception error)
        {
            if (window?.IsVisible == true)
            {
                try { Capture(window, Path.Combine(output, "failure.png")); } catch { }
            }
            Console.Error.WriteLine(error);
            return 1;
        }
        finally { window?.Close(); app.Shutdown(); }
    }

    static void CheckStartupTabs()
    {
        const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        var startup = Browser.GetMethod("BrowserStartupTabs", Static)!;
        var validRestart = Browser.GetMethod("CanRestoreRestartLocation", Static)!;
        var folder = Path.GetTempPath();
        const string thisPc = "@this-pc", home = "@home", taskManager = "@windows:control:Fylr.TaskManager";
        (List<string> Locations, int Active) Open(string landing, params string[] saved) =>
            ((List<string>, int))startup.Invoke(null, [landing, saved])!;

        var first = Open(thisPc, folder, taskManager);
        Check(first.Active == 0 && first.Locations.SequenceEqual([thisPc, folder]),
            "Normal launch must foreground This PC while preserving saved folder tabs.");
        var reused = Open(thisPc, folder, thisPc);
        Check(reused.Active == 1 && reused.Locations.SequenceEqual([folder, thisPc]),
            "Normal launch must select the existing This PC tab without duplicating it.");
        var custom = Open(home, thisPc, folder);
        Check(custom.Active == 0 && custom.Locations.SequenceEqual([home, thisPc, folder]),
            "An explicitly selected Home landing must stay in effect.");
        Check(validRestart.Invoke(null, [thisPc]) is true, "An update restart must recognize the This PC location.");
        Console.WriteLine("Startup selects This PC alongside restored tabs, reuses its tab and honors an explicit Home landing.");
    }

    static object Field(object target, string name) => Browser.GetField(name, Instance)!.GetValue(target)!;

    static void CheckTitleStrip(Window window, DockPanel chrome)
    {
        var tabHost = (DockPanel)Field(window, "tabHost");
        var dragHandle = (DockPanel)chrome.Children[^1];
        var chromeOutsideTabs = chrome.Children.OfType<FrameworkElement>().Where(child => child != tabHost);
        Check(chrome.Children.Count == 3 && ReferenceEquals(chrome.Children[1], tabHost) &&
            DockPanel.GetDock(tabHost) == Dock.Left && !chromeOutsideTabs.SelectMany(Descendants<Image>).Any() &&
            window.Icon != null && window.Title.Contains("Fylr", StringComparison.Ordinal),
            "The tab strip should start at the left without a duplicated app icon, while retaining the native window identity.");
        Check(AutomationProperties.GetAutomationId(dragHandle) == "FylrWindowDragHandle" && dragHandle.ActualWidth > 20 &&
            System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(dragHandle),
            "The icon-free title strip lost the drag target for moving and joining windows.");
    }

    static void CheckDriveRail(Window window, bool polished)
    {
        var build = Browser.GetMethod("DriveCapacityBar", Instance)!;
        var capacityColor = Browser.GetMethod("DriveCapacityColor", BindingFlags.Static | BindingFlags.NonPublic)!;
        var track = (Grid)build.Invoke(window, [100L, 20L, 5d, true])!;
        var fill = track.Children.OfType<Border>().Last();
        Check(track.RowDefinitions[1].Height.IsStar && track.ColumnDefinitions[0].Width == new GridLength(.8, GridUnitType.Star) &&
            Grid.GetColumn(fill) == 0 && Grid.GetColumnSpan(fill) == 1 && Grid.GetRow(fill) == 1,
            "The drive rail no longer follows the measured used capacity.");
        if (!polished)
        {
            Check(track.RowDefinitions[0].Height.Value == 0 && fill.Background is SolidColorBrush,
                "Drive gloss should follow the appearance and contrast settings.");
            return;
        }
        var strip = track.Children.OfType<Grid>().Single();
        Check(strip.ClipToBounds && Grid.GetRow(strip) == 0 && Grid.GetColumnSpan(strip) == 1 && track.RowDefinitions[0].Height.Value == 7 &&
            strip.Background is LinearGradientBrush light && light.GradientStops.First().Color.A == 0 &&
            strip.Children[0] is Border { Background: RadialGradientBrush },
            "The reflected finish should fade within the bottom edge and stop at the used width.");
        Check(fill.Background is LinearGradientBrush gloss && gloss.GradientStops[2].Color == (Color)capacityColor.Invoke(null, [.8])! &&
            gloss.GradientStops[1].Color.R > gloss.GradientStops[2].Color.R &&
            ((Color)capacityColor.Invoke(null, [.88])!).G > ((Color)capacityColor.Invoke(null, [.98])!).G,
            "The polished rail should keep the regular, low-space, and critical capacity colors.");
    }

    static void CheckFrameButtons(Window window, DockPanel chrome)
    {
        var makeFrameButton = Browser.GetMethod("FrameButton", Instance)!;
        var frame = (Style)window.FindResource("FylrFrameButton");
        Check(frame.Triggers.OfType<Trigger>().Any(trigger => trigger.Property == UIElement.IsMouseOverProperty) &&
            frame.Triggers.OfType<Trigger>().Any(trigger => trigger.Property == ButtonBase.IsPressedProperty),
            "Custom caption buttons lost mouse hover or pressed feedback.");
        var actions = new[] { ("\uE921", "Minimize"), ("\uE922", "Maximize or restore"), ("\uE8BB", "Close Fylr") };
        foreach (var (glyph, label) in actions)
        {
            var actual = Find<Button>(chrome, label);
            var idle = (Button)makeFrameButton.Invoke(window, [glyph, label, (Action)(() => { }), "#FFC34F", "#FFE6A4"])!;
            Check(actual.Style == frame && System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(actual) &&
                idle.Background is SolidColorBrush { Color.A: 0 } && idle.BorderBrush is SolidColorBrush { Color.A: 0 } &&
                !Fylr.NeonChrome.GetSigned(idle),
                "The caption button has lost its clickable hit target or shows a background, border, or accent line at rest: " + label);
        }
    }

    static void CheckNavigationPanel(Window window, string output)
    {
        var sidebar = (StackPanel)Field(window, "sidebar");
        var surface = (FrameworkElement)Field(window, "toolSidebar");
        var viewport = Descendants<ScrollViewer>(surface).First();
        var commands = (FrameworkElement)Field(window, "toolCommands");
        var display = Find<Button>(surface, "Navigation panel display");
        var restore = (Button)Field(window, "showNavigationPanel");
        Check(!Descendants<Button>(commands).Any(button => AutomationProperties.GetName(button) == "Navigation panel display"),
            "The sidebar display menu is still in the right toolbar.");
        Check(restore.Visibility == Visibility.Collapsed, "The show-sidebar control is present while the navigation panel is visible.");
        var home = Find<Button>(sidebar, "Home");
        Check(home.Style == window.FindResource("FylrSidebarButton") &&
            Descendants<TextBlock>(home).All(text => text.Effect == null) && !Descendants<Fylr.NeonChrome>(home).Any(),
            "The navigation panel still draws decorative icon or text lighting.");
        var item = new MenuItem { Header = "Open", Style = (Style)window.FindResource(typeof(MenuItem)) };
        item.ApplyTemplate();
        home.ApplyTemplate();
        var menuWash = (Border)item.Template.FindName("MenuWash", item);
        var menuOutline = (Border)item.Template.FindName("MenuHighlight", item);
        var sidebarWash = (Border)home.Template.FindName("SidebarWash", home);
        var sidebarOutline = (Border)home.Template.FindName("Row", home);
        Check(sidebarWash.Style == menuWash.Style && sidebarOutline.Style == menuOutline.Style &&
            new[] { UIElement.IsMouseOverProperty, Fylr.NeonChrome.SelectedProperty, ButtonBase.IsPressedProperty }
                .All(property => home.Template.Triggers.OfType<Trigger>().Any(trigger => trigger.Property == property &&
                    trigger.Setters.OfType<Setter>().Any(setter => setter.TargetName == "SidebarWash"))),
            "The sidebar hover, selection, and press states do not share the file menu highlight treatment.");
        var windows = Find<Button>(sidebar, "Windows tools");
        Check(ReferenceEquals(sidebar.Children[^1], windows) && AutomationProperties.GetItemStatus(windows) == "Collapsed" &&
            !Descendants<Button>(sidebar).Any(button => AutomationProperties.GetName(button) == "Task Manager"),
            "The Windows tools section did not start collapsed at the bottom.");
        Click(windows);
        Check(AutomationProperties.GetItemStatus(Find<Button>(sidebar, "Windows tools")) == "Expanded" &&
            Find<Button>(sidebar, "Windows Network") != Find<Button>(sidebar, "Network sharing") &&
            Find<Button>(sidebar, "Task Manager").IsVisible,
            "Expanding Windows tools did not show its distinct Windows Network, file sharing, and Task Manager entries.");
        Find<Button>(sidebar, "Network sharing").BringIntoView();
        Pump();
        Capture(window, Path.Combine(output, "navigation-windows-expanded.png"));
        Click(Find<Button>(sidebar, "Windows tools"));
        viewport.ScrollToTop();
        var choices = display.ContextMenu!.Items.OfType<MenuItem>().ToArray();
        Check(choices.Select(item => item.Header?.ToString()).SequenceEqual(new[] { "Full", "Icons only", "Hidden" }),
            "The sidebar display menu is missing a supported mode.");
        choices[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump();
        Check(surface.IsVisible && !Descendants<TextBlock>(Find<Button>(sidebar, "Home")).Any(label => label.Text == "Home") &&
            Find<Button>(sidebar, "Windows tools").IsVisible, "Icons-only navigation lost accessibility or still shows full labels.");
        var desktop = Descendants<Button>(sidebar).SingleOrDefault(button => AutomationProperties.GetName(button) == "Desktop");
        Check(desktop == null || !Descendants<TextBlock>(desktop).Any(label => label.Text.EndsWith(':')),
            "A pinned Desktop folder is displaying a drive-root badge.");
        Capture(window, Path.Combine(output, "navigation-icons.png"));
        choices[2].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump();
        Check(!surface.IsVisible && restore.IsVisible, "Hiding the sidebar did not reveal its nearby restore control.");
        Capture(window, Path.Combine(output, "navigation-hidden.png"));
        Click(restore);
        Check(surface.IsVisible && !restore.IsVisible && Find<Button>(surface, "Navigation panel display").IsVisible &&
            Descendants<TextBlock>(Find<Button>(sidebar, "Home")).Any(label => label.Text == "Home"),
            "The nearby control did not restore full navigation.");
    }

    static void CheckPickerChrome(Window browser)
    {
        var controls = new StackPanel();
        var factory = Browser.GetMethod("PickerWindow", Instance)!;
        var picker = (Window)factory.Invoke(browser, ["Picker theme fixture", controls, 780d, 550d, browser, true, IntPtr.Zero, false, true])!;
        try
        {
            var layout = ((Grid)picker.Content).Children.OfType<DockPanel>().Single();
            var header = layout.Children.OfType<Border>().Single();
            var resources = Application.Current.Resources;
            Check(ReferenceEquals(header.Background, resources["FylrChromeSurface"]) &&
                  ReferenceEquals(resources["FylrPickerToolFill"], resources["FylrToolbarSurface"]) &&
                  ReferenceEquals(resources["FylrPickerFooterFill"], resources["FylrChromeSurface"]) &&
                  ReferenceEquals(resources["FylrPickerPrimaryFill"], resources["FylrItemSelected"]),
                "Picker title, toolbar, footer, and confirmation use the active browser theme resources.");
            Check(picker.Owner == null && picker.ShowInTaskbar,
                "A Fylr file picker can be switched independently of the browser.");
            var title = (DockPanel)header.Child;
            Check(title.Children.OfType<Image>().Count() == 0, "The file picker title has no app branding icon.");
        }
        finally { picker.Close(); }
    }

    static void CheckCompactSidebar(Window window, object preferences)
    {
        const BindingFlags methods = BindingFlags.Static | BindingFlags.NonPublic;
        preferences.GetType().GetProperty("NavigationPanelMode")!.SetValue(preferences, "Icons only");
        preferences.GetType().GetProperty("WindowsSidebarExpanded")!.SetValue(preferences, true);
        preferences.GetType().GetProperty("QuickAccessFolders")!.SetValue(preferences, new List<string>
        {
            @"C:\Fixtures\Project Alpha", @"C:\Fixtures\Project Beta"
        });
        Invoke(window, "BuildFrame");
        Invoke(window, "RenderSidebar");
        var sidebar = (StackPanel)Field(window, "sidebar");
        var surface = (FrameworkElement)Field(window, "toolSidebar");
        surface.Measure(new Size(82, 300));
        surface.Arrange(new Rect(0, 0, 82, 300));
        surface.UpdateLayout();
        var viewport = Descendants<ScrollViewer>(surface).First();
        Check(viewport.VerticalScrollBarVisibility == ScrollBarVisibility.Auto && viewport.PanningMode == PanningMode.VerticalOnly,
            "The navigation panel enables its own wheel and vertical scrollbar.");
        Check(viewport.ScrollableHeight > 0 && viewport.ComputedVerticalScrollBarVisibility == Visibility.Visible,
            "The compact navigation panel shows a scrollbar when folders and drives overflow.");
        var tags = new[] { "Project Alpha", "Project Beta" }.Select(name =>
            Descendants<TextBlock>(Find<Button>(sidebar, name)).Single(label => label.FontWeight == FontWeights.SemiBold).Text).ToArray();
        Check(tags.SequenceEqual(new[] { "PA", "PB" }), "Similar pinned folders have distinct short identities.");
        var driveLetters = DriveInfo.GetDrives().Select(drive => drive.Name[..2]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Check(driveLetters.IsSubsetOf(Descendants<TextBlock>(sidebar).Select(label => label.Text)),
            "Compact drive buttons expose all mounted drive letters.");
        if (!SystemParameters.HighContrast)
        {
            var settings = Find<Button>(sidebar, "Settings");
            var controlPanel = Find<Button>(sidebar, "Control Panel");
            var icons = new[] { settings, controlPanel }.Select(button => Descendants<Image>(button).Single()).ToArray();
            Check(icons.All(icon => icon.Source is DrawingImage { Drawing: DrawingGroup { Children.Count: > 3 } }) &&
                !ReferenceEquals(icons[0].Source, icons[1].Source) && Tone(settings) != Tone(controlPanel),
                "Settings and Control Panel have independently drawn, multitone icons and colors.");
            foreach (var button in new[] { settings, controlPanel, Find<Button>(sidebar, "Project Alpha"), Find<Button>(sidebar, "Project Beta") })
            {
                Check(Fylr.ActionHighlight.GetHasAccent(button), "A sidebar item is missing its artwork accent.");
                button.ApplyTemplate();
                var wash = (Border)button.Template.FindName("SidebarWash", button);
                var outline = (Border)button.Template.FindName("Row", button);
                var accent = Tone(button);
                InteractionHighlightSmoke.SetReadOnlyState(button, typeof(UIElement), "IsMouseOver", true);
                Check(wash.Visibility == Visibility.Visible && ((SolidColorBrush)wash.Background).Color == accent &&
                    ((SolidColorBrush)outline.BorderBrush).Color == accent && wash.Opacity == .27,
                    "A sidebar item did not highlight using its icon color on hover.");
                Fylr.NeonChrome.SetSelected(button, true);
                Check(((SolidColorBrush)wash.Background).Color == accent && wash.Opacity == .40,
                    "A selected sidebar item lost its icon color or stronger fill.");
                Fylr.NeonChrome.SetSelected(button, false);
                InteractionHighlightSmoke.SetReadOnlyState(button, typeof(UIElement), "IsMouseOver", false);
            }
            static Color Tone(Button button) => ((SolidColorBrush)button.Resources["FylrActionAccent"]).Color;
            Console.WriteLine("PASS: detailed sidebar artwork carries its exact color through hover and selection.");
        }
        var target = Browser.GetMethod("SidebarWheelTarget", methods)!;
        double Move(double offset, int lines, int delta) => (double)target.Invoke(null, [offset, 600d, 150d, lines, delta])!;
        Check(Move(Move(0, 3, -30), 3, -30) == 24 && Move(550, -1, -120) == 600 && Move(0, 3, 120) == 0,
            "Sidebar scrolling accumulates fine wheel steps, supports page scrolling, and clamps at the ends.");
    }

    static void Invoke(object target, string name)
    {
        var candidates = Browser.GetMethods(Instance).Where(method => method.Name == name).ToArray();
        var method = candidates.FirstOrDefault(candidate => candidate.GetParameters().Length == 0)
            ?? candidates.Single(candidate => candidate.GetParameters().All(parameter => parameter.IsOptional));
        method.Invoke(target, method.GetParameters().Select(parameter => parameter.DefaultValue).ToArray());
    }
    static T Find<T>(DependencyObject root, string name) where T : DependencyObject => Descendants<T>(root)
        .Single(element => AutomationProperties.GetName(element) == name);
    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, index))) yield return child;
    }
    static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }
    static void SendKey(UIElement element, Key key)
    {
        var source = PresentationSource.FromVisual(element) ?? throw new InvalidOperationException("Control has no native presentation source.");
        element.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent });
    }
    static void Pump(int milliseconds = 60)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
    static void Wait(Func<bool> ready, string message)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            Check(timer.ElapsedMilliseconds < 4000, message);
            Pump();
        }
    }
    static void CheckWidths(FrameworkElement page)
    {
        page.UpdateLayout();
        var viewport = (ScrollViewer)Field(Window.GetWindow(page), "scroll");
        var pageBounds = page.TransformToAncestor(viewport).TransformBounds(new Rect(page.RenderSize));
        Check(pageBounds.Left >= -1 && pageBounds.Right <= viewport.ActualWidth + 1, "The settings page extends beyond its scroll viewport.");
        foreach (var control in Descendants<Control>(page).Where(control => control is Button or TextBox or ComboBox or Slider or Expander))
        {
            if (!control.IsVisible || control.ActualWidth == 0) continue;
            var bounds = control.TransformToAncestor(page).TransformBounds(new Rect(control.RenderSize));
            Check(bounds.Left >= -1 && bounds.Right <= page.ActualWidth + 1,
                $"{control.GetType().Name} '{AutomationProperties.GetName(control)}' is clipped horizontally ({bounds}, page width {page.ActualWidth}).");
            if (control is Button button)
                foreach (var label in Descendants<TextBlock>(button).Where(label => label.IsVisible))
                {
                    var labelBounds = label.TransformToAncestor(button).TransformBounds(new Rect(label.RenderSize));
                    Check(labelBounds.Left >= -1 && labelBounds.Right <= button.ActualWidth + 1,
                        $"Button label '{label.Text}' exceeds its control bounds.");
                }
        }
    }
    static void Capture(FrameworkElement visual, string file)
    {
        visual.UpdateLayout();
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(visual.ActualWidth)), Math.Max(1, (int)Math.Ceiling(visual.ActualHeight)), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }
    static string Slug(string label) => label.Replace(" & ", "-").Replace(' ', '-').ToLowerInvariant();
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
