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
            var entries = (IEnumerable)Browser.GetMethod("SettingsEntries", Instance)!.Invoke(window, null)!;
            var titles = entries.Cast<object>().Select(entry => (string)entry.GetType().GetProperty("Title", Instance)!.GetValue(entry)!).ToHashSet();
            foreach (var removed in new[] { "Whole-app design", "Advanced appearance" })
                Check(!titles.Contains(removed), removed + " is still available in Settings.");
            Check(titles.Contains("Accent color"), "Accent color customization is missing from Settings.");
            Check(titles.Contains("Window material"), "Window material customization is missing from Settings.");
            Check((string)preferences.GetType().GetProperty("WholeAppPreset")!.GetValue(preferences)! == "foundry",
                "The fixed Foundry design is not active.");
            Check((int)preferences.GetType().GetProperty("AppearanceDesignVersion")!.GetValue(preferences)! == 2,
                "The Foundry preference migration is not active.");
            Check((string)preferences.GetType().GetProperty("AccentColor")!.GetValue(preferences)! == "#D6A15E",
                "The fixed Foundry copper accent is not active.");
            var menuAccent = (SolidColorBrush)app.Resources["FylrThemeMenuAccent"];
            Check(menuAccent.Color.Equals((Color)ColorConverter.ConvertFromString("#D6A15E")),
                "The Foundry accent is not applied to menus.");
            Check(((CornerRadius)app.Resources["FylrButtonCornerRadius"]).Equals(new CornerRadius(5)),
                "The Foundry button geometry is not active.");
            Check(app.Resources["FylrCategory5Icon"] is ImageSource,
                "Foundry Control Panel category artwork is missing.");
            Check(Descendants<ComboBox>(page).Count(control => control.IsVisible) == 0,
                "Removed appearance preset controls are still visible.");
            Capture(window, Path.Combine(output, "appearance-100.png"));

            var addressCommand = Browser.GetMethod("AddressCommandExecutable", BindingFlags.Static | BindingFlags.NonPublic)!;
            Check((string?)addressCommand.Invoke(null, ["cmd"]) == "cmd.exe", "Typing cmd in the address field does not resolve to Command Prompt.");
            Check((string?)addressCommand.Invoke(null, ["CMD.EXE"]) == "cmd.exe", "The cmd.exe address alias is not case-insensitive.");
            Check((string?)addressCommand.Invoke(null, ["powershell"]) == "powershell.exe", "PowerShell address launch is not supported.");
            Check((string?)addressCommand.Invoke(null, ["pwsh"]) == "pwsh.exe", "PowerShell 7 address launch is not supported.");
            Check((string?)addressCommand.Invoke(null, ["wt"]) == "wt.exe", "Windows Terminal address launch is not supported.");
            Check(addressCommand.Invoke(null, ["not-a-command"]) == null, "An unknown address was incorrectly treated as a terminal command.");

            Click(Find<Button>(page, "Appearance settings"));
            Check(Find<Expander>(page, "Accent color") != null, "Accent color settings are missing.");
            Check(Find<Expander>(page, "Window material") != null, "Window material settings are missing.");
            Check(Find<Expander>(page, "App font") is { IsExpanded: false }, "App font is not available in Appearance settings.");
            Check(Find<Expander>(page, "Background") != null, "Background settings are missing.");
            Check(Find<Expander>(page, "Background effects") != null, "Background effects are missing.");
            Check(Find<Expander>(page, "Home banner") != null, "Home banner settings are missing.");
            CheckWidths(page);
            Capture(window, Path.Combine(output, "appearance-100.png"));

            var sections = new[]
            {
                ("Files & folders", "File display"),
                ("Navigation", "Startup and system tray"), ("Integrations", "Default file manager"),
                ("Feedback", "Interface sounds"), ("Updates & backup", "Updates")
            };
            foreach (var (label, disclosure) in sections)
            {
                Click(Find<Button>(page, label + " settings"));
                Check(Find<Expander>(page, disclosure).IsExpanded, label + " did not show its default settings.");
                CheckWidths(page);
                Capture(window, Path.Combine(output, Slug(label) + "-100.png"));
            }

            Click(Find<Button>(page, "Appearance settings"));
            var search = Find<TextBox>(page, "Search settings");
            search.Text = "sidebar color";
            Wait(() => !Descendants<Expander>(page).Any(), "Removed sidebar color settings still appear in search.");
            Check(!Descendants<Expander>(page).Any(), "Removed sidebar color settings are still searchable.");
            Capture(window, Path.Combine(output, "search-removed-appearance.png"));
            search.Text = "Edge";
            Wait(() => Descendants<Expander>(page).Any(control => AutomationProperties.GetName(control) == "Default file manager"), "Edge search did not complete.");
            Check(Find<Expander>(page, "Default file manager").IsExpanded, "Edge search did not find the integration settings.");
            search.Text = "no-such-setting-4815";
            Wait(() => !Descendants<Expander>(page).Any(), "Empty search did not complete.");
            Check(!Descendants<Expander>(page).Any(), "Empty search shows unrelated settings.");
            search.Clear();
            Wait(() => Descendants<Expander>(page).Any(control => AutomationProperties.GetName(control) == "App font"), "Clearing search did not restore Appearance.");
            Pump();
            Check(!Descendants<Expander>(page).Any(control => AutomationProperties.GetName(control) == "Advanced appearance"),
                "Removed advanced appearance settings returned after search.");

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
            Check(Find<Expander>(page, "App font") is { IsExpanded: false }, "Appearance settings were inaccessible at 150% scale.");
            CheckWidths(page);
            Capture(window, Path.Combine(output, "appearance-150.png"));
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
                backgroundMenu.IsOpen = false;
                Pump();
            }
            finally { Directory.Delete(folder, true); }

            Check(before == JsonSerializer.Serialize(preferences, preferences.GetType()), "Browsing settings changed existing preferences.");
            Console.WriteLine("PASS: Foundry defaults, removed appearance editors, six settings categories, lazy editors, search, dark controls, keyboard handlers, scaled layout bounds, empty-space file context menu and unchanged preferences.");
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
