using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace Fylr;

sealed partial class FylrWindow
{
    const string WindowsLocationPrefix = "@windows:";
    const string ControlPanelAppletPrefix = "control:";
    const string ControlPanelRoot = "shell:::{21EC2020-3AEA-1069-A2DD-08002B30309D}";
    static string AppletLocation(string canonical) => WindowsLocationPrefix + ControlPanelAppletPrefix + canonical;
    static readonly (string Path, string Label, string Glyph)[] WindowsLocations =
    [
        (ControlPanelRoot, "Control Panel", "\uE713"),
        ("shell:RecycleBinFolder", "Recycle Bin", "\uE74D"),
        ("shell:PrintersFolder", "Printers", "\uE749"),
        ("shell:NetworkPlacesFolder", "Windows Network", "\uE968"),
        ("shell:Libraries", "Windows Libraries", "\uE8F1")
    ];
    readonly ContentControl windowsLocationContent = new()
    {
        Visibility = Visibility.Collapsed,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch
    };
    readonly Dictionary<string, Task<WindowsNamespaceResult>> windowsLocationLoads = new(StringComparer.OrdinalIgnoreCase);
    string? shownWindowsLocation;
    BrowserScrollState? shownWindowsScroll;
    string? windowsLocationParent;
    int windowsLocationRequest;

    static string? WindowsLocationPath(string? location)
    {
        if (location == null || !location.StartsWith(WindowsLocationPrefix, StringComparison.Ordinal)) return null;
        var path = location[WindowsLocationPrefix.Length..];
        if (path.StartsWith(ControlPanelAppletPrefix, StringComparison.Ordinal))
            return ControlPanelAppletAt(location) == null ? null : path;
        if (Path.IsPathFullyQualified(path) && ((IsWindowsLibrary(path) && File.Exists(path)) ||
            (IsZip(path) && File.Exists(path)))) return path;
        if (!path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return null;
        var target = path[6..];
        return IsShellNamespaceTarget(target) ? path : null;
    }

    static bool IsWindowsLibrary(string path) => path.EndsWith(".library-ms", StringComparison.OrdinalIgnoreCase);

    static string? WindowsLocationLabel(string location)
    {
        var path = WindowsLocationPath(location);
        if (path == null) return null;
        if (ControlPanelAppletAt(location) is { } applet) return applet.Label;
        if (OpenedArchive(location) is { } archive) return Path.GetFileName(archive);
        if (ControlPanelView.Handles(path)) return ControlPanelView.CategoryLabel(path) ?? "Control Panel";
        var known = WindowsLocations.FirstOrDefault(item => item.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (known.Label != null) return known.Label;
        return path.EndsWith(".library-ms", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(path) : path;
    }

    static string? WindowsLocationGlyph(string location)
    {
        var path = WindowsLocationPath(location);
        if (path == null) return null;
        if (OpenedArchive(location) != null) return "\uF012";
        if (ControlPanelView.Handles(path)) return "\uE713";
        return WindowsLocations.FirstOrDefault(item => item.Path.Equals(path, StringComparison.OrdinalIgnoreCase)).Glyph ?? "\uE838";
    }

    void RenderWindowsLocation(string path)
    {
        visible = [];
        scroll.Visibility = Visibility.Collapsed;
        windowsLocationContent.Visibility = Visibility.Visible;
        var applet = ControlPanelAppletAt(Location);
        if (applet == null) RenderHeading(LabelFor(Location), "");
        SetStatus(LabelFor(Location));
        RefreshSelection();
        var visit = tabs[currentTab].Scroll;
        var alreadyShown = shownWindowsLocation == path && shownWindowsScroll == visit;
        if (!alreadyShown)
        {
            ClearWindowsLocation();
            windowsLocationContent.Visibility = Visibility.Visible;
            shownWindowsLocation = path;
            shownWindowsScroll = visit;
        }
        if (applet != null)
        {
            windowsLocationParent = tabs[currentTab].Back.TryPeek(out var previous) &&
                WindowsLocationPath(previous.Location) is { } parent && ControlPanelView.Handles(parent) ? parent : ControlPanelRoot;
            if (!alreadyShown) windowsLocationContent.Content = BuildControlPanelApplet(applet);
            return;
        }
        if (alreadyShown) return;
        if (ControlPanelView.Handles(path))
        {
            windowsLocationParent = ControlPanelView.ParentPath(path);
            windowsLocationContent.Content = new ControlPanelView((canonical, newWindow) => OpenControlPanelLocation(AppletLocation(canonical), newWindow),
                path, prefs.ControlPanelView, mode => { prefs.ControlPanelView = mode; Save(); },
                (category, newWindow) => OpenControlPanelLocation(WindowsLocationPrefix + category, newWindow));
            return;
        }
        if (OpenedArchive(Location) is { } archive)
        {
            windowsLocationContent.Content = BuildArchivePage(archive);
            return;
        }
        var message = PageBody();
        message.Children.Add(Text("Loading Windows items…", 13, Muted));
        windowsLocationContent.Content = message;
        _ = LoadWindowsLocation(path, windowsLocationRequest);
    }

    void OpenControlPanelLocation(string location, bool newWindow)
    {
        if (newWindow) OpenBrowserWindow(location);
        else Navigate(location);
    }

    static ControlPanelView.Applet? ControlPanelAppletAt(string location)
    {
        var prefix = WindowsLocationPrefix + ControlPanelAppletPrefix;
        return location.StartsWith(prefix, StringComparison.Ordinal) ? ControlPanelView.FindApplet(location[prefix.Length..]) : null;
    }

    static ControlPanelView.Applet? ControlPanelAppletFromShell(string parsingName)
    {
        var marker = parsingName.LastIndexOf("::{", StringComparison.Ordinal);
        if (marker < 0) return null;
        var classId = parsingName[(marker + 2)..];
        return Guid.TryParseExact(classId, "B", out _) ? ControlPanelView.FindApplet(classId) : null;
    }

    static string? OpenedArchive(string location)
    {
        if (!location.StartsWith(WindowsLocationPrefix, StringComparison.Ordinal)) return null;
        var path = location[WindowsLocationPrefix.Length..];
        return IsZip(path) && Path.IsPathFullyQualified(path) ? path : null;
    }

    FrameworkElement BuildArchivePage(string archive)
    {
        var page = PageBody();
        var view = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var item = ReadItem(archive);
        if (item == null)
        {
            page.Children.Add(Text("This archive is unavailable.", 13, Muted));
            return view;
        }
        var extract = Capsule("\uE8B7", "Extract…", () => Extract(archive));
        extract.HorizontalAlignment = HorizontalAlignment.Left;
        page.Children.Add(extract);
        var entries = new ListBox { Background = Clear, Foreground = Ink, BorderThickness = new Thickness(0), Margin = new Thickness(0, 10, 0, 0), MaxHeight = 520 };
        System.Windows.Automation.AutomationProperties.SetName(entries, "Archive contents");
        page.Children.Add(entries);
        _ = PopulateArchivePage(item, page, entries);
        return view;
    }

    async Task PopulateArchivePage(FileEntry item, StackPanel page, ListBox entries)
    {
        var (contents, truncated) = await Task.Run(() => ReadQuickView(item));
        entries.ItemsSource = contents.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (contents.Length == 0)
            page.Children.Add(Text("There are no readable entries in this archive.", 13, Muted));
        else if (truncated)
            page.Children.Add(Text("Showing the first 500 entries.", 13, Muted));
    }

    async Task LoadWindowsLocation(string path, int request)
    {
        if (!windowsLocationLoads.TryGetValue(path, out var work))
        {
            var ready = new TaskCompletionSource<WindowsNamespaceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = new Thread(() =>
            {
                try { ready.SetResult(WindowsNamespaceItems.Read(path)); }
                catch (Exception error) { ready.SetException(error); }
            }) { IsBackground = true, Name = "Fylr Windows location" };
            worker.SetApartmentState(ApartmentState.STA);
            windowsLocationLoads[path] = work = ready.Task;
            worker.Start();
        }
        WindowsNamespaceResult? result;
        try { result = await work.ConfigureAwait(false); }
        catch (Exception) { result = null; }
        if (Dispatcher.HasShutdownStarted) return;
        await Dispatcher.InvokeAsync(() =>
        {
            if (windowsLocationLoads.TryGetValue(path, out var pending) && ReferenceEquals(pending, work))
                windowsLocationLoads.Remove(path);
            if (windowsLocationRequest != request) return;
            windowsLocationParent = result?.ParentParsingName;
            windowsLocationContent.Content = WindowsItemList(path, result);
            QueueBrowserScrollRestore();
        });
    }

    FrameworkElement WindowsItemList(string path, WindowsNamespaceResult? result)
    {
        var view = new DockPanel { Margin = new Thickness(29, 0, 30, 18) };
        view.Focusable = true;
        view.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject target && view.Children.OfType<ListBox>().FirstOrDefault() is { } list &&
                ItemsControl.ContainerFromElement(list, target) is ListBoxItem) return;
            ShowWindowsItemMenu(view, path, null);
            e.Handled = true;
        };
        view.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Apps) return;
            ShowWindowsItemMenu(view, path, null);
            e.Handled = true;
        };
        var tools = Horizontal();
        var open = Capsule("\uE8E5", "Open", () => { });
        Put(tools, open);
        var actions = Capsule("\uE712", "Actions", () => { });
        actions.Margin = new Thickness(7, 0, 0, 0);
        Put(tools, actions);
        tools.Margin = new Thickness(0, 0, 0, 8);
        Put(view, tools, Dock.Top);
        if (result?.Success != true || result.Items.Count == 0)
        {
            open.IsEnabled = false;
            if (result?.Success != true && IsWindowsLibrary(path)) actions.IsEnabled = false;
            else actions.Click += (_, _) => ShowWindowsItemMenu(actions, path, null);
            var message = result?.Success == true ? "This Windows location is empty." : "Windows could not load the items here.";
            Put(view, Text(message, 13, Muted));
            if (result?.Success != true && !IsWindowsLibrary(path))
            {
                open.IsEnabled = true;
                open.Content = Inline("\uE8A7", "Open in Windows");
                System.Windows.Automation.AutomationProperties.SetName(open, "Open in Windows");
                open.Click += (_, _) => OpenWindowsItem(path, null);
            }
            return view;
        }
        var rows = result.Items.Select(item => new WindowsLocationRow(item, item.IsFolder ? "\uE8B7" : "\uE7C3")).ToArray();
        var list = new ListBox
        {
            ItemsSource = rows,
            ItemTemplate = (DataTemplate)FindResource("FylrWindowsLocationItem"),
            ItemContainerStyle = (Style)FindResource("FylrWindowsLocationRow"),
            Background = Clear, BorderThickness = new Thickness(0), Foreground = Ink
        };
        System.Windows.Automation.AutomationProperties.SetName(list, LabelFor(Location) + " items");
        ScrollViewer.SetCanContentScroll(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        open.IsEnabled = false;
        list.SelectionChanged += (_, _) => open.IsEnabled = list.SelectedItem != null;
        void SelectAndOpen()
        {
            if (list.SelectedItem is WindowsLocationRow selected) OpenWindowsItem(path, selected.Item);
        }
        open.Click += (_, _) => SelectAndOpen();
        actions.Click += (_, _) => ShowWindowsItemMenu(actions, path, (list.SelectedItem as WindowsLocationRow)?.Item);
        list.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject target && ItemsControl.ContainerFromElement(list, target) is ListBoxItem)
                SelectAndOpen();
        };
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { SelectAndOpen(); e.Handled = true; }
            else if (e.Key == Key.Apps) ShowWindowsItemMenu(list, path, (list.SelectedItem as WindowsLocationRow)?.Item);
        };
        list.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (e.OriginalSource is not DependencyObject target || ItemsControl.ContainerFromElement(list, target) is not ListBoxItem row)
                return;
            list.SelectedItem = row.Content;
            ShowWindowsItemMenu(row, path, (row.Content as WindowsLocationRow)?.Item);
            e.Handled = true;
        };
        Put(view, list);
        return view;
    }

    void OpenWindowsItem(string path, WindowsNamespaceItem? item)
    {
        if (item is { IsFolder: true })
        {
            if (item.FileSystemPath is { } folder && Directory.Exists(folder)) { Navigate(folder); return; }
            if (NavigateWindowsLocation(item.ParsingName)) return;
        }
        var owner = new WindowInteropHelper(this).Handle;
        var opened = item == null ? WindowsNamespaceItems.Open(path, owner) : WindowsNamespaceItems.Open(item, owner);
        if (!opened) Notify("Windows could not open that item.");
    }

    bool NavigateWindowsLocation(string? path)
    {
        if (path == null) return false;
        if (Path.IsPathFullyQualified(path) && Directory.Exists(path))
        {
            Navigate(Path.GetFullPath(path));
            return true;
        }
        var target = path.StartsWith("::", StringComparison.Ordinal) ? "shell:" + path : path;
        var location = WindowsLocationPrefix + target;
        if (WindowsLocationPath(location) == null) return false;
        Navigate(location);
        return true;
    }

    void ShowWindowsItemMenu(FrameworkElement element, string path, WindowsNamespaceItem? item)
    {
        var menu = AcrylicMenu();
        var owner = new WindowInteropHelper(this).Handle;
        var native = item == null ? ShellMenu.Open(owner, path) : ShellMenu.Open(owner, item.IdList);
        menu.Items.Add(MenuAction("Open", () => OpenWindowsItem(path, item), null, "\uE8E5"));
        if (native?.Actions.Count > 0)
        {
            foreach (var action in native.Actions.Where(action => !action.Label.Equals("Open", StringComparison.OrdinalIgnoreCase)))
                menu.Items.Add(ShellAction(native, action, "", () =>
                {
                    if (shownWindowsLocation == path) Refresh();
                }));
        }
        if (native != null)
            menu.Closed += (_, _) => Dispatcher.BeginInvoke(native.Dispose, System.Windows.Threading.DispatcherPriority.ContextIdle);
        menu.PlacementTarget = element;
        menu.IsOpen = true;
    }

    bool RefreshWindowsLocation() =>
        windowsLocationContent.Content is ControlPanelView panel && panel.RefreshContents();

    void ClearWindowsLocation()
    {
        shownWindowsLocation = null;
        shownWindowsScroll = null;
        windowsLocationParent = null;
        windowsLocationRequest++;
        windowsLocationContent.Visibility = Visibility.Collapsed;
        windowsLocationContent.Content = null;
    }

    sealed record WindowsLocationRow(WindowsNamespaceItem Item, string Glyph)
    {
        public string Name => Item.Name;
    }
}
