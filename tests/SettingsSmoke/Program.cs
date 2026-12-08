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
internal static class Program
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Type Browser = Assembly.Load("Fylr.Desktop").GetType("Fylr.FylrWindow", true)!;

    [STAThread]
    static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Settings smoke tests require Windows WPF.");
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
            Check(window.FontFamily.Source == SystemFonts.MessageFontFamily.Source, "Windows appearance did not use the system font.");
            Check((string)preferences.GetType().GetProperty("WholeAppPreset")!.GetValue(preferences)! == "aurora", "Windows appearance discarded the current Fylr preset.");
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
            Check(popupBorder.Background is SolidColorBrush fill && Math.Max(fill.Color.R, Math.Max(fill.Color.G, fill.Color.B)) < 180,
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
                Check(menuItems.Any(item => item.Header?.ToString() == "Paste"), "The empty-space menu is missing Paste.");
                Check(menuItems.Any(item => item.Header?.ToString() == "Select all"), "The empty-space menu is missing Select all.");
                Check(menuItems.Any(item => item.Header?.ToString() == "Sort by"), "The empty-space menu is missing Sort by.");
                Check(menuItems.Any(item => item.Header?.ToString() == "View"), "The empty-space menu is missing View.");
                Check(menuItems.Any(item => item.Header?.ToString() == "Refresh"), "The empty-space menu is missing Refresh.");
                var view = menuItems.Single(item => item.Header?.ToString() == "View");
                var show = view.Items.OfType<MenuItem>().Single(item => item.Header?.ToString() == "Show");
                var options = show.Items.OfType<MenuItem>().ToArray();
                Check(options.Select(item => item.Header?.ToString()).SequenceEqual(new[] { "File name extensions", "Hidden items", "Item check boxes" }),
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

            Check(before == JsonSerializer.Serialize(preferences, preferences.GetType()), "Browsing settings changed existing preferences.");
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

    static object Field(object target, string name) => Browser.GetField(name, Instance)!.GetValue(target)!;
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
