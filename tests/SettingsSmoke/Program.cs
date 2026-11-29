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
            Check(Find<Expander>(page, "Interface styles").IsExpanded, "The default editor is not expanded.");
            Check(Find<Expander>(page, "App font").Content == null, "Collapsed settings were built eagerly.");
            Check(Descendants<ComboBox>(page).Count(control => control.IsVisible) == 1, "Appearance renders more than one editor at a time.");
            Capture(window, Path.Combine(output, "appearance-100.png"));

            var sections = new[]
            {
                ("Appearance", "Interface styles"), ("Files & folders", "File display"),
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
            var details = Find<Expander>(page, "Colors and effects");
            Check(!details.IsExpanded, "Advanced color controls are expanded by default.");
            var search = Find<TextBox>(page, "Search settings");
            search.Text = "sidebar color";
            Wait(() => Descendants<Expander>(page).Any(control => AutomationProperties.GetName(control) == "Colors and effects" && control.IsExpanded), "Sidebar color search did not complete.");
            Check(Find<Expander>(page, "Interface styles").IsExpanded, "Sidebar color search did not find the interface editor.");
            Check(Find<Expander>(page, "Colors and effects").IsExpanded, "Search did not reveal matching advanced controls.");
            Capture(window, Path.Combine(output, "search-sidebar-color.png"));
            search.Text = "Edge";
            Wait(() => Descendants<Expander>(page).Any(control => AutomationProperties.GetName(control) == "Default file manager"), "Edge search did not complete.");
            Check(Find<Expander>(page, "Default file manager").IsExpanded, "Edge search did not find the integration settings.");
            search.Text = "no-such-setting-4815";
            Wait(() => !Descendants<Expander>(page).Any(), "Empty search did not complete.");
            Check(!Descendants<Expander>(page).Any(), "Empty search shows unrelated settings.");
            search.Clear();
            Wait(() => Descendants<Expander>(page).Any(control => AutomationProperties.GetName(control) == "Colors and effects"), "Clearing search did not restore Appearance.");
            Check(!Find<Expander>(page, "Colors and effects").IsExpanded, "Searching changed the remembered expansion state.");

            var selector = Descendants<ComboBox>(page).Single(control => control.IsVisible);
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
            Check(before == JsonSerializer.Serialize(preferences, preferences.GetType()), "Browsing settings changed existing preferences.");
            Console.WriteLine("PASS: six settings categories, lazy editors, search, expansion-state preservation, dark controls, F4/Escape handlers, scaled layout bounds and unchanged preferences.");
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
    static void Invoke(object target, string name) => Browser.GetMethod(name, Instance)!.Invoke(target, null);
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
