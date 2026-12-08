using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Fylr;

internal static class ControlPanelAppearanceSmoke
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    const string ControlPanel = "@windows:shell:::{21EC2020-3AEA-1069-A2DD-08002B30309D}";
    const string Sharing = "@windows:control:Fylr.AdvancedSharingSettings";
    const string Adapters = "@windows:control:Fylr.NetworkConnections";
    static readonly Type Browser = typeof(FylrWindow);

    internal static void Run()
    {
        var data = Directory.CreateTempSubdirectory("fylr-control-panel-smoke-");
        var previousData = Environment.GetEnvironmentVariable("FYLR_DATA_DIR");
        Environment.SetEnvironmentVariable("FYLR_DATA_DIR", data.FullName);
        try { Run(data.FullName); }
        finally
        {
            Environment.SetEnvironmentVariable("FYLR_DATA_DIR", previousData);
            data.Delete(recursive: true);
        }
    }

    static void Run(string dataPath)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml")
        });
        Check(Equals(Browser.GetField("DataDirectory", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null), dataPath),
            "The Control Panel fixture uses an isolated Fylr data directory.");
        var window = (FylrWindow)Browser.GetConstructors(Instance).Single(ctor => ctor.GetParameters().Length == 4)
            .Invoke(["control-panel-smoke", true, null, false]);
        var preferences = (Preferences)Browser.GetField("prefs", Instance)!.GetValue(window)!;
        var outlet = (ContentControl)Browser.GetField("windowsLocationContent", Instance)!.GetValue(window)!;
        WholeAppPresets.ApplyAuroraDefaults(preferences);
        Invoke("RefreshTypography");
        var iconPath = Path.Combine(dataPath, "applet-icon.png");
        try
        {
            WriteIcon(iconPath);
            preferences.Icons[Sharing] = iconPath;
            var tabs = (IList)Browser.GetField("tabs", Instance)!.GetValue(window)!;
            var tab = tabs[0]!;
            tab.GetType().GetField("Location", Instance)!.SetValue(tab, ControlPanel);
            Invoke("BuildFrame");
            Invoke("RenderAll");
            var home = outlet.Content as ControlPanelView ?? throw new InvalidOperationException("Control Panel did not render in its tool window.");
            var security = Find<Button>(home, "Fylr.ControlPanel.Category.5");
            var network = Find<Button>(home, "Fylr.ControlPanel.Category.3");
            var networkIcon = Children<Image>(network).Single();
            Check(Find<UniformGrid>(home, "Fylr.ControlPanel.Categories").Children.Count >= 8 &&
                Children<Image>(security).Single().Source != networkIcon.Source,
                "Control Panel starts with themed cards and distinct category artwork.");
            if (!SystemParameters.HighContrast)
            {
                var edge = (SolidColorBrush)network.Resources["FylrActionAccent"];
                Check(edge.Color == IconAccent.ForImage(networkIcon.Source, Colors.SteelBlue),
                    "The category uses the extracted icon color as its interaction accent.");
            }

            var view = Find<ComboBox>(home, "Fylr.ControlPanel.ViewBy");
            foreach (var (choice, id) in new[] { ("Large icons", "LargeIcons"), ("Small icons", "SmallIcons"), ("Details", "Details") })
            {
                view.SelectedItem = choice;
                Check(preferences.ControlPanelView == choice && Find<Panel>(home, "Fylr.ControlPanel." + id).Children.Count > 0,
                    "The root renders and remembers " + choice + ".");
            }
            view.SelectedItem = "Category";
            network = Find<Button>(home, "Fylr.ControlPanel.Category.3");
            network.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var category = (ControlPanelView)outlet.Content;
            Check(category != home && Children<TextBlock>(Find<DockPanel>(category, "Fylr.ControlPanel.Heading"))
                .Any(label => label.Text == "Network and Internet"), "Opening a category keeps navigation inside Fylr.");
            Find<ComboBox>(category, "Fylr.ControlPanel.ViewBy").SelectedItem = "Details";
            Check(ReferenceEquals(category, outlet.Content) &&
                Find<Button>(category, "Fylr.AdvancedSharingSettings").ContextMenu.Items.OfType<MenuItem>()
                    .Any(item => Equals(item.Header, "Change icon…")),
                "Changing a category view stays on the same category, and its applets expose Change icon.");

            var search = Find<TextBox>(category, "Fylr.ControlPanel.Search");
            search.Text = "sharing settings";
            var filtered = Find<StackPanel>(category, "Fylr.ControlPanel.Details");
            Check(filtered.Children.OfType<Button>().Any(button => AutomationProperties.GetAutomationId(button) == "Fylr.AdvancedSharingSettings") &&
                filtered.Children.OfType<Button>().All(button => AutomationProperties.GetAutomationId(button) != "Fylr.NetworkConnections"),
                "Search filters actual applets in the current category.");
            var sharingButton = Find<Button>(category, "Fylr.AdvancedSharingSettings");
            Check(Children<Image>(sharingButton).Single().Source is BitmapSource,
                "A saved applet icon is loaded through the Control Panel route.");
            sharingButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var sharing = (FrameworkElement)outlet.Content;
            Check(AutomationProperties.GetAutomationId(sharing) == "Fylr.ControlPanel.AppletPage" &&
                Children<Image>(Find<DockPanel>(sharing, "Fylr.ControlPanel.Heading")).Single().Source is BitmapSource &&
                Children<ScrollViewer>(sharing).Any(viewer => viewer.VerticalScrollBarVisibility == ScrollBarVisibility.Auto),
                "Sharing opens on a compact themed page with the chosen icon and a scrollable body.");
            var profile = Children<ComboBox>(sharing).Single(box => AutomationProperties.GetName(box) == "Network profile");
            profile.ApplyTemplate();
            Check(profile.Template.FindName("OpenList", profile) is ToggleButton, "Sharing profile choices use the Fylr dropdown.");
            Check(profile.Items.Count == 3 &&
                !Children<Button>(sharing).Single(button => AutomationProperties.GetName(button) == "Apply sharing settings").IsEnabled,
                "Sharing waits for a deliberate choice before applying.");

            Invoke("Navigate", Adapters, false);
            var adapters = (FrameworkElement)outlet.Content;
            var dashboard = Find<Grid>(adapters, "Fylr.ControlPanel.NetworkAdapters");
            Check(double.IsNaN(dashboard.Height) &&
                Children<ScrollViewer>(dashboard).Any(viewer => AutomationProperties.GetName(viewer) == "Selected adapter details"),
                "The normal Control Panel adapter link reaches the responsive Fylr workspace.");
            dashboard.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            var until = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < until && AdapterInventoryPending()) Pump();
            Check(!AdapterInventoryPending(), "The adapter inventory updates on the dispatcher after loading without showing a window.");

            bool AdapterInventoryPending() => Children<TextBlock>(dashboard).Any(text => text.Text == "Loading adapters…");
        }
        finally
        {
            window.Close();
            app.Shutdown();
        }

        void Invoke(string name, params object?[] arguments) => Browser.GetMethod(name, Instance)!.Invoke(window, arguments);
    }

    static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        Children<T>(root).Single(item => AutomationProperties.GetAutomationId(item) == id);

    static IEnumerable<T> Children<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Children<T>(child)) yield return item;
    }

    static void WriteIcon(string path)
    {
        var pixels = Enumerable.Repeat(new byte[] { 0x35, 0xC8, 0x35, 0xff }, 16 * 16).SelectMany(pixel => pixel).ToArray();
        var source = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 16 * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    static void Pump()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
}
