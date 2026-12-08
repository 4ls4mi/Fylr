using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
    const string SettingsGlyph = "\uE713", ControlPanelGlyph = "\uE9E9";
    static string AppletLocation(string canonical) => WindowsLocationPrefix + ControlPanelAppletPrefix + canonical;
    static readonly (string Path, string Label, string Glyph)[] WindowsLocations =
    [
        (ControlPanelRoot, "Control Panel", ControlPanelGlyph),
        (RecycleBinFolder, "Recycle Bin", "\uE74D"),
        ("shell:PrintersFolder", "Printers", "\uE749"),
        (NetworkPlacesFolder, "Windows Network", "\uE774"),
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

    // Network Connections is the real Windows folder (what ncpa.cpl shows): the same connections, status text,
    // and native right-click menu with Disable, Status, Diagnose, Bridge and Properties.
    const string NetworkConnectionsFolder = "shell:::{7007ACC7-3202-11D1-AAD2-00805FC1270E}";

    static bool IsNetworkConnectionsLocation(string location)
    {
        if (!location.StartsWith(WindowsLocationPrefix, StringComparison.Ordinal)) return false;
        var path = location[WindowsLocationPrefix.Length..];
        return path.Equals("shell:ConnectionsFolder", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("::{7007ACC7-3202-11D1-AAD2-00805FC1270E}", StringComparison.OrdinalIgnoreCase) && path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
    }

    static string? WindowsLocationPath(string? location)
    {
        if (location == null || !location.StartsWith(WindowsLocationPrefix, StringComparison.Ordinal)) return null;
        var path = location[WindowsLocationPrefix.Length..];
        if (IsNetworkConnectionsLocation(location)) return NetworkConnectionsFolder;
        if (path.StartsWith(ControlPanelAppletPrefix, StringComparison.Ordinal))
            return ControlPanelAppletAt(location) == null ? null : path;
        if (IsUncComputer(path)) return path.TrimEnd('\\');
        if (Path.IsPathFullyQualified(path) && ((IsWindowsLibrary(path) && File.Exists(path)) ||
            (IsZip(path) && File.Exists(path)))) return path;
        if (!path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return null;
        var target = path[6..];
        return IsShellNamespaceTarget(target) ? path : null;
    }

    static bool IsWindowsLibrary(string path) => path.EndsWith(".library-ms", StringComparison.OrdinalIgnoreCase);

    static bool IsUncComputer(string path)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        var host = path.AsSpan(2).TrimEnd('\\');
        if (host.IsEmpty || host.Length > 255) return false;
        foreach (var character in host)
            if (!char.IsLetterOrDigit(character) && character is not ('.' or '-' or '_')) return false;
        return true;
    }

    static string? WindowsLocationLabel(string location)
    {
        var path = WindowsLocationPath(location);
        if (path == null) return null;
        if (path == NetworkConnectionsFolder) return "Network Connections";
        if (IsRecycleBinFolder(path)) return "Recycle Bin";
        if (IsWindowsNetworkFolder(path)) return "Windows Network";
        if (IsUncComputer(path)) return path[2..];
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
        if (path == NetworkConnectionsFolder) return "\uE968";
        if (IsRecycleBinFolder(path)) return "\uE74D";
        if (IsWindowsNetworkFolder(path) || IsUncComputer(path)) return "\uE774";
        if (ControlPanelView.Handles(path)) return ControlPanelGlyph;
        return WindowsLocations.FirstOrDefault(item => item.Path.Equals(path, StringComparison.OrdinalIgnoreCase)).Glyph ?? "\uE838";
    }

    void RenderWindowsLocation(string path)
    {
        visible = [];
        scroll.Visibility = Visibility.Collapsed;
        windowsLocationContent.Visibility = Visibility.Visible;
        var applet = ControlPanelAppletAt(Location);
        if (applet == null && !ControlPanelView.Handles(path)) RenderHeading(LabelFor(Location), "");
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
                (category, newWindow) => OpenControlPanelLocation(WindowsLocationPrefix + category, newWindow),
                (key, isCategory, size) => FindPresetIcon(ControlPanelArtKey(key, isCategory), false, size) ?? (isCategory ? null : WindowsAppletIcon(key)),
                (key, isCategory) => ChangeIcon(ControlPanelArtKey(key, isCategory)));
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

    static string ControlPanelArtKey(string key, bool isCategory) =>
        isCategory ? WindowsLocationPrefix + NamespaceLocationKey(key) :
        key == "ControlPanel" ? WindowsLocationPrefix + NamespaceLocationKey(ControlPanelRoot) : AppletLocation(key);

    // Control Panel items drawn in Fylr's own interface. Items not listed here open the real Windows item until their
    // Fylr page is built.
    static readonly HashSet<string> NativeApplets = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.Mouse", "Microsoft.Keyboard", "Microsoft.Sound", "Microsoft.PowerOptions", "Microsoft.InternetOptions",
        "Microsoft.WindowsFirewall", "Microsoft.WindowsDefenderFirewall", "Microsoft.NetworkAndSharingCenter",
        "Microsoft.FolderOptions", "Microsoft.DevicesAndPrinters", "Microsoft.DefaultPrograms", "Microsoft.ProgramsAndFeatures",
        "Microsoft.DeviceManager", "Microsoft.BitLockerDriveEncryption", "Microsoft.EaseOfAccessCenter", "Microsoft.Personalization",
        "Microsoft.Taskbar", "Microsoft.TaskbarAndNavigation", "Microsoft.TextToSpeech", "Microsoft.IndexingOptions",
        "Microsoft.PenAndTouch", "Microsoft.TabletPCSettings", "Microsoft.DateAndTime", "Microsoft.RegionAndLanguage", "Microsoft.Region",
        "Microsoft.System", "Microsoft.Fonts",
        "Microsoft.AdministrativeTools", "Microsoft.CredentialManager", "Microsoft.Troubleshooting", "Microsoft.Recovery", "Microsoft.UserAccounts",
        "Microsoft.AutoPlay", "Microsoft.ColorManagement", "Microsoft.FileHistory", "Microsoft.BackupAndRestore", "Microsoft.PhoneAndModem",
        "Microsoft.RemoteAppAndDesktopConnections", "Microsoft.ActionCenter", "Microsoft.SecurityAndMaintenance", "Microsoft.StorageSpaces",
        "Microsoft.SyncCenter", "Microsoft.WorkFolders", "{A0D4CD32-5D5D-4F72-BAAA-767A7AD6BAC5}"
    };

    static string WindowsEquivalent(string canonical) => canonical;

    static bool HasNativeApplet(string canonical) => NativeApplets.Contains(canonical) ||
        canonical.StartsWith("Fylr.", StringComparison.OrdinalIgnoreCase);

    void OpenControlPanelLocation(string location, bool newWindow)
    {
        if (location == AppletLocation(FylrTaskManager))
        {
            OpenTaskManager();
            return;
        }
        // A vendor's Control Panel item without a canonical name (a graphics or audio panel) has no Fylr page. Start it like Windows does.
        if (ControlPanelAppletAt(location) is { } vendor && !HasNativeApplet(vendor.Canonical) && vendor.Canonical.StartsWith('{'))
        {
            try
            {
                Process.Start(new ProcessStartInfo("shell:::{21EC2020-3AEA-1069-A2DD-08002B30309D}\\::" + vendor.Canonical) { UseShellExecute = true })?.Dispose();
                Notify("Opened " + vendor.Label + ".");
                return;
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        }
        if (ControlPanelAppletAt(location) is { } applet && !HasNativeApplet(applet.Canonical) &&
            ControlPanelView.OpenControlPanel(WindowsEquivalent(applet.Canonical)))
        {
            Notify("Opened " + applet.Label + " in Windows.");
            return;
        }
        if (newWindow) OpenBrowserWindow(location);
        else Navigate(location);
    }

    static ControlPanelView.Applet? ControlPanelAppletAt(string location)
    {
        if (IsNetworkConnectionsLocation(location)) return null;
        var prefix = WindowsLocationPrefix + ControlPanelAppletPrefix;
        return location.StartsWith(prefix, StringComparison.Ordinal) ? ControlPanelView.FindApplet(location[prefix.Length..])
            : location.StartsWith(WindowsLocationPrefix, StringComparison.Ordinal) ? ControlPanelAppletFromShell(location[WindowsLocationPrefix.Length..]) : null;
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
        List<(string Name, string Status, string Device)>? details = null;
        if (path == NetworkConnectionsFolder) details = await Task.Run(ReadConnectionDetails).ConfigureAwait(false);
        try { result = await work.ConfigureAwait(false); }
        catch (Exception) { result = null; }
        if (Dispatcher.HasShutdownStarted) return;
        await Dispatcher.InvokeAsync(() =>
        {
            if (windowsLocationLoads.TryGetValue(path, out var pending) && ReferenceEquals(pending, work))
                windowsLocationLoads.Remove(path);
            if (windowsLocationRequest != request) return;
            windowsLocationParent = result?.ParentParsingName;
            windowsLocationContent.Content = WindowsItemList(path, result, details);
            QueueBrowserScrollRestore();
        });
    }

    // Status and device name for each connection, read from the same columns Windows shows in Network Connections.
    static List<(string Name, string Status, string Device)> ReadConnectionDetails()
    {
        var result = new List<(string, string, string)>();
        var done = new ManualResetEventSlim();
        var worker = new Thread(() =>
        {
            object? shell = null, folder = null, items = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
                folder = ((dynamic)shell!).NameSpace(NetworkConnectionsFolder);
                if (folder == null) return;
                items = ((dynamic)folder).Items();
                foreach (var entry in (System.Collections.IEnumerable)items)
                {
                    try
                    {
                        string name = ((dynamic)entry).Name;
                        string status = ((dynamic)folder).GetDetailsOf(entry, 1) ?? "", device = ((dynamic)folder).GetDetailsOf(entry, 2) ?? "";
                        result.Add((name, status, device));
                    }
                    finally { Marshal.ReleaseComObject(entry); }
                }
            }
            catch (Exception error) when (error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException) { }
            finally
            {
                foreach (var value in new[] { items, folder, shell }) if (value != null) Marshal.ReleaseComObject(value);
                done.Set();
            }
        }) { IsBackground = true, Name = "Fylr connection details" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        done.Wait(5000);
        return result;
    }

    static string ConnectionGlyph(string name, string device)
    {
        var text = name + " " + device;
        if (text.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)) return "";
        if (text.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) || text.Contains("Wireless", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("WLAN", StringComparison.OrdinalIgnoreCase) || text.Contains("802.11")) return "";
        if (text.Contains("vEthernet", StringComparison.OrdinalIgnoreCase) || text.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("VPN", StringComparison.OrdinalIgnoreCase)) return "";
        return "";
    }

    void OpenWindowsItem(string path, WindowsNamespaceItem? item)
    {
        if (item is { IsFolder: true })
        {
            if (item.FileSystemPath is { } computer && IsUncComputer(computer) && NavigateWindowsLocation(computer)) return;
            if (item.FileSystemPath is { } folder && Directory.Exists(folder)) { Navigate(folder); return; }
            if (NavigateWindowsLocation(item.ParsingName)) return;
        }
        var owner = new WindowInteropHelper(BrowserOwner).Handle;
        var opened = item == null ? WindowsNamespaceItems.Open(path, owner) : WindowsNamespaceItems.Open(item, owner);
        if (!opened) Notify("Windows could not open that item.");
    }

    bool NavigateWindowsLocation(string? path)
    {
        if (path == null) return false;
        if (IsUncComputer(path))
        {
            Navigate(WindowsLocationPrefix + path.TrimEnd('\\'));
            return true;
        }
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

    void ShowWindowsItemMenu(FrameworkElement element, string path, WindowsNamespaceItem? item,
        IReadOnlyList<WindowsNamespaceItem>? selectedItems = null)
    {
        var menu = BuildWindowsItemMenu(path, item, selectedItems);
        menu.PlacementTarget = element;
        menu.IsOpen = true;
    }

    ContextMenu BuildWindowsItemMenu(string path, WindowsNamespaceItem? item, IReadOnlyList<WindowsNamespaceItem>? selectedItems)
    {
        var menu = AcrylicMenu();
        var recycle = IsRecycleBinFolder(path);
        IReadOnlyList<WindowsNamespaceItem> selection = selectedItems is { Count: > 0 } ? selectedItems : item == null ? [] : [item];
        var owner = new WindowInteropHelper(BrowserOwner).Handle;
        var native = selection.Count > 1 ? ShellMenu.OpenSelection(owner, selection) : item != null ? ShellMenu.Open(owner, item.IdList) :
            recycle ? null : ShellMenu.Open(owner, path);
        if (selection.Count <= 1 && !(recycle && item == null))
            menu.Items.Add(MenuAction("Open", () => OpenWindowsItem(path, item), null, "\uE8E5"));
        if (selection.Count == 0 && SupportsWindowsItemViews(path))
        {
            var view = MenuEntry("View");
            foreach (var choice in WindowsItemViewMenu(path)) view.Items.Add(choice);
            menu.Items.Add(view);
        }
        if (native?.Actions.Count > 0)
        {
            foreach (var action in native.Actions)
            {
                var label = action.Label;
                if (label.Equals("Open", StringComparison.OrdinalIgnoreCase)) continue;
                if (recycle && (label.Equals("Delete", StringComparison.OrdinalIgnoreCase) ||
                    native.CanonicalVerb(action.Command).Equals("delete", StringComparison.OrdinalIgnoreCase))) continue;
                menu.Items.Add(ShellAction(native, action, "", () =>
                {
                    if (shownWindowsLocation == path) Refresh();
                }));
            }
        }
        if (recycle)
        {
            if (selection.Count > 0)
                menu.Items.Add(MenuAction("Delete permanently…", () => DeleteRecycleBinItems(selection), "Delete", "\uE74D"));
            else
            {
                var selectAll = MenuAction("Select all", () => SelectAllRecycleBinItems(), "Ctrl+A", "\uE8B3");
                selectAll.IsEnabled = activeWindowsItemList is { Items.Count: > 0 };
                menu.Items.Add(selectAll);
                var empty = MenuAction("Empty Recycle Bin…", EmptyRecycleBin, null, "\uE74D");
                empty.IsEnabled = selectAll.IsEnabled;
                menu.Items.Add(empty);
            }
        }
        if (item != null && selection.Count == 1 && SupportsWindowsItemViews(path))
        {
            menu.Items.Add(new Separator());
            foreach (var choice in NamespaceItemIconMenu(path, item)) menu.Items.Add(choice);
        }
        if (native != null)
            menu.Closed += (_, _) => Dispatcher.BeginInvoke(native.Dispose, System.Windows.Threading.DispatcherPriority.ContextIdle);
        return menu;
    }

    void EmptyRecycleBin()
    {
        if (!ConfirmAction("Empty Recycle Bin", "Empty the Recycle Bin?",
            "All items in the Recycle Bin will be permanently deleted.", "Empty Recycle Bin", "\uE74D", destructive: true)) return;
        var owner = new WindowInteropHelper(BrowserOwner).Handle;
        RunFileActionAsync("Recycle Bin emptied.", async () =>
        {
            if (!await ShellFileOperations.EmptyRecycleBinAsync(owner))
                throw new IOException("Windows could not empty the Recycle Bin.");
        }, FeedbackCue.Delete);
    }

    void DeleteRecycleBinItems(IReadOnlyList<WindowsNamespaceItem> items)
    {
        if (items.Count == 0) return;
        var summary = items.Count == 1 ? $"“{items[0].Name}”" : $"{items.Count:N0} items";
        if (!ConfirmAction("Delete permanently", $"Permanently delete {summary}?",
            "Items deleted from the Recycle Bin cannot be restored.", "Delete", "\uE74D", destructive: true)) return;
        var owner = new WindowInteropHelper(BrowserOwner).Handle;
        RunFileActionAsync("Deleted permanently.", async () =>
        {
            if (!await ShellFileOperations.DeleteRecycledItemsAsync(items, owner))
                throw new IOException("Windows could not delete every selected item.");
        }, FeedbackCue.Delete);
    }

    bool RefreshWindowsLocation() =>
        windowsLocationContent.Content is ControlPanelView panel && panel.RefreshContents();

    void ClearWindowsLocation()
    {
        shownWindowsLocation = null;
        shownWindowsScroll = null;
        windowsLocationParent = null;
        repaintWindowsItemList = null;
        activeWindowsItemList = null;
        windowsLocationRequest++;
        windowsLocationContent.Visibility = Visibility.Collapsed;
        windowsLocationContent.Content = null;
    }

}
