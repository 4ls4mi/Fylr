using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

internal static class AddressBarSmoke
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static void Run(Window window)
    {
        var browser = window.GetType();
        object Field(string name) => browser.GetField(name, Instance)!.GetValue(window)!;
        object? Call(string name, params object[] args) => browser.GetMethod(name, Instance)!.Invoke(window, args);
        string Location() => (string)browser.GetProperty("Location", Instance)!.GetValue(window)!;
        bool Shortcut(Key key, ModifierKeys modifiers) => Call("HandleExplorerFileKey", key, modifiers) is true;
        var tabs = (IList)Field("tabs");
        var active = tabs[(int)Field("currentTab")]!;
        var location = active.GetType().GetField("Location", Instance)!;
        var originalLocation = Location();
        var pathHistory = (List<string>)Field("prefs").GetType().GetProperty("PathHistory")!.GetValue(Field("prefs"))!;
        var originalHistory = pathHistory.ToArray();
        var folder = Directory.CreateTempSubdirectory("Fylr-address-smoke-");
        var zipPath = Path.Combine(folder.FullName, "Package.ZIP");
        try
        {
            Directory.CreateDirectory(Path.Combine(folder.FullName, "First folder", "Grandchild"));
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create)) archive.CreateEntry("Example.txt");
            File.WriteAllText(Path.Combine(folder.FullName, "Bundle.TAR.GZ"), "archive suffix fixture");
            File.WriteAllText(Path.Combine(folder.FullName, "Bundle.7Z"), "archive suffix fixture");
            File.WriteAllText(Path.Combine(folder.FullName, "Plain.txt"), "ordinary file");
            var history = Enumerable.Range(0, 24).Select(index =>
                Directory.CreateDirectory(Path.Combine(folder.FullName, $"Recent-{index:D2}")).FullName).ToArray();

            location.SetValue(active, folder.FullName);
            Call("RenderAll");
            Pump();
            var addressHost = (Grid)Field("addressHost");
            var addressRow = (Grid)VisualTreeHelper.GetParent(addressHost);
            Check(!addressRow.Children.OfType<Button>().Any(button => AutomationProperties.GetName(button) == "Show recent paths"),
                "the address row has no standalone history arrow");

            var origin = (Button)Field("addressLocationButton");
            var arrow = ((StackPanel)origin.Content).Children.OfType<TextBlock>().Last();
            Check(arrow.Text == "\uE76C", "the origin chevron points right at rest");
            Click(origin);
            Until(() => origin.ContextMenu!.IsOpen && arrow.Text == "\uE70D", "the opened origin chevron points down");
            origin.ContextMenu!.IsOpen = false;
            Until(() => arrow.Text == "\uE76C", "closing the origin menu restores its right chevron");

            var crumbs = (StackPanel)Field("addressCrumbs");
            var driveMenu = crumbs.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Browse This PC");
            Click(driveMenu);
            Until(() => driveMenu.ContextMenu!.Items.OfType<MenuItem>().Any(item => item.IsEnabled), "the This PC chevron lists drives");
            driveMenu.ContextMenu!.IsOpen = false;
            var branch = crumbs.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Browse " + folder.Name);
            var branchArrow = (TextBlock)branch.Content;
            Check(branch.AllowDrop && branchArrow.Text == "\uE76C", "the folder chevron can receive file drops and points right at rest");
            Click(branch);
            Until(() => branch.ContextMenu!.Items.OfType<MenuItem>().Any(item => AutomationProperties.GetName(item) == "Package.ZIP"),
                "the chevron loads its immediate folders and archives");
            var names = branch.ContextMenu!.Items.OfType<MenuItem>().Select(AutomationProperties.GetName).ToHashSet(StringComparer.Ordinal);
            Check(branchArrow.Text == "\uE70D" && names.Contains("First folder") && names.Contains("Bundle.TAR.GZ") && names.Contains("Bundle.7Z") &&
                !names.Contains("Plain.txt") && !names.Contains("Grandchild"), "breadcrumb results include archives case-insensitively and exclude ordinary files and grandchildren");
            var branchScroll = (ScrollViewer)branch.ContextMenu.Template.FindName("ContextMenuScroll", branch.ContextMenu)!;
            Until(() => branchScroll.ScrollableHeight > 0, "the breadcrumb menu scrolls when it contains many folders");
            var zip = branch.ContextMenu.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetName(item) == "Package.ZIP");
            zip.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Until(() => Location().EndsWith(zipPath, StringComparison.OrdinalIgnoreCase), "selecting a ZIP opens its folder view inside Fylr");
            branch.ContextMenu.IsOpen = false;
            var firstFolder = (StackPanel)Field("addressCrumbs");
            var folderText = firstFolder.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Go to " + folder.Name);
            Click(folderText);
            Until(() => Location() == folder.FullName, "clicking a breadcrumb label navigates directly");

            pathHistory.Clear();
            pathHistory.AddRange(history);
            window.Activate();
            var editor = (TextBox)Field("address");
            var controller = Field("addressHistory");
            var popup = (Popup)controller.GetType().GetField("popup", Instance)!.GetValue(controller)!;
            var recent = (ListBox)controller.GetType().GetField("recent", Instance)!.GetValue(controller)!;
            addressHost.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
                Source = addressHost,
            });
            Until(() => popup.IsOpen && editor.IsKeyboardFocusWithin && recent.Items.Count == history.Length,
                "clicking the address field edits the path and opens all recent paths");
            Check(ScrollViewer.GetVerticalScrollBarVisibility(recent) == ScrollBarVisibility.Auto && recent.MaxHeight < recent.Items.Count * 25,
                "the address history scrolls inside a bounded popup");
            Check(Shortcut(Key.Down, ModifierKeys.None) && recent.SelectedIndex == 0 && Shortcut(Key.Down, ModifierKeys.None) && recent.SelectedIndex == 1 &&
                Shortcut(Key.Up, ModifierKeys.None) && recent.SelectedIndex == 0, "Down and Up select recent paths without moving keyboard focus out of the editor");
            Check(Shortcut(Key.Escape, ModifierKeys.None) && !popup.IsOpen && editor.IsKeyboardFocusWithin,
                "Escape dismisses address history and leaves the path ready to edit");
            Check(Shortcut(Key.F4, ModifierKeys.None) && popup.IsOpen && Shortcut(Key.Down, ModifierKeys.None), "F4 reopens address history in the edit field");
            editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor)!, Environment.TickCount, Key.Enter)
            {
                RoutedEvent = UIElement.KeyDownEvent,
            });
            Until(() => Location() == history[0] && !popup.IsOpen, "Enter opens the highlighted recent path");

            Check(Shortcut(Key.D, ModifierKeys.Alt) && popup.IsOpen && editor.IsKeyboardFocusWithin, "Alt+D opens the editable address and history");
            Check(Shortcut(Key.Escape, ModifierKeys.None) && !popup.IsOpen && Shortcut(Key.L, ModifierKeys.Control) && popup.IsOpen,
                "Ctrl+L reopens the focused address editor and history");
            var secondPath = recent.Items.OfType<ListBoxItem>().Single(row => Equals(row.Tag, history[1]));
            secondPath.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
                Source = secondPath,
            });
            Until(() => Location() == history[1] && !popup.IsOpen, "clicking a recent path opens it directly");
        }
        finally
        {
            Keyboard.ClearFocus();
            location.SetValue(active, originalLocation);
            pathHistory.Clear();
            pathHistory.AddRange(originalHistory);
            Call("RenderAll");
            Pump();
            folder.Delete(recursive: true);
        }
    }

    static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }

    static void Until(Func<bool> condition, string message)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline) Pump();
        Check(condition(), message);
    }

    static void Pump()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
