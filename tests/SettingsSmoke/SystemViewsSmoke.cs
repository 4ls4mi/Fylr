using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Fylr;

internal static class SystemViewsSmoke
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    const string Recycle = "shell:RecycleBinFolder";

    internal static void Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml") });
        var type = typeof(FylrWindow);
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
            }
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
