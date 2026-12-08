using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Fylr;

internal static class SystemViewsSmoke
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    const string Recycle = "shell:RecycleBinFolder";

    internal static void Run()
    {
        var data = Directory.CreateTempSubdirectory("fylr-system-views-smoke-");
        var previousDirectory = Environment.GetEnvironmentVariable("FYLR_DATA_DIR");
        Environment.SetEnvironmentVariable("FYLR_DATA_DIR", data.FullName);
        try { Run(data.FullName); }
        finally
        {
            Environment.SetEnvironmentVariable("FYLR_DATA_DIR", previousDirectory);
            data.Delete(recursive: true);
        }
    }

    static void Run(string dataDirectory)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml") });
        var type = typeof(FylrWindow);
        Check(Equals(type.GetField("DataDirectory", Static)!.GetValue(null), dataDirectory),
            "The system view fixture uses isolated Fylr preferences.");
        var window = (FylrWindow)type.GetConstructors(Instance).Single(constructor => constructor.GetParameters().Length == 4)
            .Invoke(["system-views-smoke", true, null, false]);
        try
        {
            var preferences = (Preferences)type.GetField("prefs", Instance)!.GetValue(window)!;
            var rows = new[]
            {
                new WindowsNamespaceItem("Old notes.txt", "", false, null, []) { Details = new(@"C:\Sample", new DateTime(2026, 6, 8), "Text file", 1024) },
                new WindowsNamespaceItem("Sample folder", "", true, null, []) { Details = new(@"C:\Other", new DateTime(2026, 5, 2), "Folder", 0) }
            };
            var listing = new WindowsNamespaceResult(rows, null, 0);
            var surface = (FrameworkElement)Invoke("WindowsItemList", Recycle, listing, null)!;
            Check(List(surface).Items.Count == 2 && ByName<Button>(surface, "Sort by Original location") != null &&
                ByName<Button>(surface, "Sort by Date deleted") != null, "Recycle Bin Details includes its own native metadata columns.");
            var list = List(surface);
            list.SelectedIndex = 1;
            var selected = list.SelectedItem;
            Check(ByName<Button>(surface, "Empty Recycle Bin").IsEnabled, "The Recycle Bin toolbar offers Empty Recycle Bin when it contains items.");
            var emptyMenu = (ContextMenu)Invoke("BuildWindowsItemMenu", Recycle, null, null)!;
            Check(emptyMenu.Items.OfType<MenuItem>().Any(menu => Equals(menu.Header, "Select all") && menu.IsEnabled) &&
                emptyMenu.Items.OfType<MenuItem>().Any(menu => Equals(menu.Header, "Empty Recycle Bin…") && menu.IsEnabled),
                "The Recycle Bin background menu offers Select all and Empty Recycle Bin.");
            var selectedMenu = (ContextMenu)Invoke("BuildWindowsItemMenu", Recycle, rows[0], rows)!;
            Check(selectedMenu.Items.OfType<MenuItem>().Any(menu => Equals(menu.Header, "Delete permanently…")) &&
                !selectedMenu.Items.OfType<MenuItem>().Any(menu => Equals(menu.Header, "Delete")),
                "The Recycle Bin selection menu uses Fylr's permanent deletion action.");
            foreach (var mode in new[] { "Extra large icons", "Large icons", "Medium icons", "Small icons", "Tiles", "Content", "List", "Details" })
            {
                Invoke("SetWindowsItemView", Recycle, mode);
                list = List(surface);
                Check(ReferenceEquals(list.SelectedItem, selected) && (string)Invoke("WindowsItemView", Recycle)! == mode,
                    $"{mode} applies to Recycle Bin and keeps the selected item.");
                var panel = list.ItemsPanel;
                var templateType = panel.VisualTree.Type;
                Check(templateType == (mode is "Details" or "List" or "Content" ? typeof(VirtualizingStackPanel) : typeof(WrapPanel)),
                    $"{mode} uses an appropriate layout panel.");
                CheckMarquee(surface, list, mode);
                list.UnselectAll();
                list.SelectedItem = selected;
            }
            SelectEveryRow(list);
            Invoke("SetWindowsItemView", Recycle, "Large icons");
            Check(List(surface).SelectedItems.Count == 2, "Switching layouts preserves a multi-item selection.");
            Invoke("SetWindowsItemView", Recycle, "Details");
            ByName<Button>(surface, "Sort by Name").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(List(surface).SelectedItems.Count == 2, "Sorting preserves a multi-item selection.");
            Invoke("SetWindowsItemView", Recycle, "Large icons");
            var many = Enumerable.Range(0, 152).Select(index => new WindowsNamespaceItem(index.ToString("D3"), "", false, null, [])).ToArray();
            var paged = (FrameworkElement)Invoke("WindowsItemList", Recycle, new WindowsNamespaceResult(many, null, 0), null)!;
            list = List(paged);
            using (var host = new HwndSource(new HwndSourceParameters("Fylr system-views fixture", 860, 500)
            {
                ParentWindow = new IntPtr(-3), // HWND_MESSAGE has no desktop surface.
                WindowStyle = 0x40000000
            }))
            {
                host.RootVisual = paged;
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Check((bool)Invoke("HandleExplorerFileKey", Key.A, ModifierKeys.Control)! && list.IsLoaded &&
                    list.SelectedItems.Count == 150, "Ctrl+A reaches the active Recycle Bin list from the Explorer shortcut handler.");
                host.RootVisual = null;
            }
            Check(list.Items.Count == 150 && list.SelectedItems.Count == 150 &&
                Walk(paged).OfType<TextBlock>().Any(text => text.Text.Contains("152 selected", StringComparison.Ordinal)),
                "Select all counts items beyond the current icon page without creating every tile.");
            ByName<Button>(paged, "Show more").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(list.Items.Count == 152 && list.SelectedItems.Count == 152, "Showing more tiles retains the full selection.");
            var emptySurface = (FrameworkElement)Invoke("WindowsItemList", Recycle, new WindowsNamespaceResult([], null, 0), null)!;
            Check(!ByName<Button>(emptySurface, "Empty Recycle Bin").IsEnabled, "Empty Recycle Bin is disabled for an empty listing.");
            var network = (FrameworkElement)Invoke("WindowsItemList", "shell:NetworkPlacesFolder", listing, null)!;
            Check(List(network).SelectionMode == SelectionMode.Single &&
                !Walk(network).OfType<Button>().Any(button => AutomationProperties.GetName(button) == "Empty Recycle Bin"),
                "Network retains its selection and toolbar behavior.");
            Check(!preferences.Layouts.ContainsKey("folders") || preferences.Layouts["folders"] != "Extra large icons",
                "Recycle Bin views are independent of the regular folder layout.");
            var alias = "shell:::{645FF040-5081-101B-9F08-00AA002F954E}";
            Invoke("SetWindowsItemView", alias, "List");
            Check((string)Invoke("WindowsItemView", Recycle)! == "List", "Explorer's Recycle Bin alias shares the same view setting.");
            var options = ((IEnumerable<MenuItem>)Invoke("WindowsItemViewMenu", Recycle)!).ToArray();
            var icons = options.Single(menu => Equals(menu.Header, "Item icons"));
            Check(icons.Items.Count == 2, "The View menu offers both Fylr and Windows icons.");
            var compose = type.GetMethod("WindowsLocationPath", Static)!;
            var applet = type.GetMethod("ControlPanelAppletAt", Static)!;
            Check(compose.Invoke(null, [@"@windows:\\sample-host"]) is @"\\sample-host" &&
                compose.Invoke(null, [@"@windows:\\sample-host\public"]) == null,
                "Network computers route to the virtual share view and shared folders stay filesystem locations.");
            Check(applet.Invoke(null, ["@windows:control:Fylr.NetworkConnections"]) != null &&
                applet.Invoke(null, ["@windows:shell:ConnectionsFolder"]) == null,
                "The Control Panel adapter link reaches Fylr's applet and the direct Windows alias keeps Shell actions.");
            var menuButton = (Button)Invoke("BuildMainMenuButton")!;
            Invoke("BuildFrame");
            Invoke("RenderTabs");
            var chrome = (DockPanel)type.GetField("chrome", Instance)!.GetValue(window)!;
            var controls = ((StackPanel)chrome.Children[0]).Children.OfType<Button>().ToArray();
            Check(controls.Length >= 4 && AutomationProperties.GetAutomationId(controls[0]) == "FylrDonateCaption" &&
                AutomationProperties.GetName(controls[1]) == "Minimize" &&
                !menuButton.ContextMenu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Donate")) &&
                AutomationProperties.GetAutomationId((Button)Invoke("SupportSettingsOptions")!) == "FylrDonate",
                "Donate appears beside Minimize and as a labeled Settings action.");
            var result = type.GetMethod("ReadShortcutIcons", Static)!.Invoke(null,
                [Path.Combine(Environment.SystemDirectory, "shell32.dll"), 0, 6])!;
            Check((int)result.GetType().GetField("Item1")!.GetValue(result)! > 1 &&
                ((Array)result.GetType().GetField("Item2")!.GetValue(result)!).Length > 0,
                "The Shortcut chooser reads real selectable icon images from a Windows library.");
        }
        finally { window.Close(); app.Shutdown(); }

        object? Invoke(string name, params object?[] arguments) => type.GetMethod(name, Instance)!.Invoke(window, arguments);
    }

    static void SelectEveryRow(ListBox list)
    {
        var select = (Action)list.GetType().GetProperty("SelectEveryRow", Instance)!.GetValue(list)!;
        select();
    }

    static void CheckMarquee(FrameworkElement surface, ListBox list, string mode)
    {
        surface.Measure(new Size(860, 500));
        surface.Arrange(new Rect(0, 0, 860, 500));
        surface.UpdateLayout();
        var marquee = list.GetType().BaseType!;
        var viewport = Visuals(list).OfType<ScrollContentPresenter>().First();
        var host = (Panel?)marquee.GetMethod("FindItemsPanel", Static)!.Invoke(null, [viewport]);
        var boxes = list.Items.Cast<object>().ToDictionary(item => item, item =>
        {
            var container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(item)!;
            return container.TransformToAncestor(viewport).TransformBounds(new Rect(container.RenderSize));
        });
        var choose = marquee.GetMethod("ChooseMarqueeItems", Static)!;
        var apply = marquee.GetMethod("ApplyMarqueeSelection", Instance)!;
        var previous = list.SelectedItems.Cast<object>().ToHashSet();
        var rectangle = boxes.Values.Aggregate((first, second) => Rect.Union(first, second));
        var both = (HashSet<object>)choose.Invoke(null, [rectangle, boxes, previous, ModifierKeys.None])!;
        apply.Invoke(list, [both]);
        Check(list.SelectionMode == SelectionMode.Extended && host?.IsItemsHost == true && list.SelectedItems.Count == 2 &&
            (bool)list.GetType().GetProperty("CanStartMarqueeOnItem", Instance)!.GetValue(list)!,
            $"{mode} supports drag selection from empty space and item rows.");
        var hit = boxes.Single(box => !previous.Contains(box.Key));
        var inside = new Rect(hit.Value.TopLeft + new Vector(2, 2), new Size(2, 2));
        var shift = (HashSet<object>)choose.Invoke(null, [inside, boxes, previous, ModifierKeys.Shift])!;
        var control = (HashSet<object>)choose.Invoke(null, [rectangle, boxes, previous, ModifierKeys.Control])!;
        Check(shift.Count == 2 && control.SetEquals([hit.Key]), $"{mode} preserves additive and toggle drag modifiers.");
    }

    static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        yield return root;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in Visuals(VisualTreeHelper.GetChild(root, index))) yield return child;
    }

    static ListBox List(DependencyObject root) => Walk(root).OfType<ListBox>()
        .Single(control => AutomationProperties.GetAutomationId(control) == "FylrWindowsItemsList");

    static T ByName<T>(DependencyObject root, string name) where T : FrameworkElement =>
        Walk(root).OfType<T>().Single(control => AutomationProperties.GetName(control) == name);

    static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var nested in Walk(child)) yield return nested;
    }

    static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
}
