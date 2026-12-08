using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    const string WindowsQuickAccessLocation = "shell:::{679F85CB-0220-4080-B29B-5540CC05AAB6}";
    (string Path, string Glyph)[]? quickAccessKnownFolders;
    WindowsNamespaceItem[] windowsQuickAccessFolders = [];
    bool windowsQuickAccessRequested;
    readonly bool captureLiveExplorerHome;

    IEnumerable<string> QuickAccessFolders
    {
        get
        {
            var host = splitOwner ?? this;
            var defaults = host.quickAccessKnownFolders ??= SpecialDirectoryIcons().Where(folder => Directory.Exists(folder.Path)).ToArray();
            var hidden = (prefs.HiddenQuickAccessFolders ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return defaults.Select(folder => folder.Path).Concat(host.windowsQuickAccessFolders.Select(folder => folder.FileSystemPath!))
                .Where(path => !hidden.Contains(path)).Concat(prefs.QuickAccessFolders ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)).Distinct(StringComparer.OrdinalIgnoreCase);
        }
    }
    string PreferredExplorerLanding => prefs.ExplorerLanding == Home ? Home : ThisPc;

    bool IsQuickAccessFolder(string path) => QuickAccessFolders.Contains(path, StringComparer.OrdinalIgnoreCase);

    void ToggleQuickAccessFolder(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        var pins = prefs.QuickAccessFolders ??= [];
        var hidden = prefs.HiddenQuickAccessFolders ??= [];
        if (IsQuickAccessFolder(path))
        {
            pins.RemoveAll(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase));
            if (!hidden.Contains(path, StringComparer.OrdinalIgnoreCase)) hidden.Add(path);
        }
        else
        {
            if (!Directory.Exists(path)) return;
            hidden.RemoveAll(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase));
            pins.Add(path);
        }
        Save();
        ApplyToBrowsers(window =>
        {
            window.RenderSidebar();
            window.ForEachExplorerPane(pane =>
            {
                if (pane.Location == Home) pane.RenderContent(keepCount: true);
            });
        });
    }

    void ForEachExplorerPane(Action<FylrWindow> apply)
    {
        if (splitTree == null) apply(this);
        else foreach (var node in SplitLeaves(splitTree)) if (node.Browser is { } pane) apply(pane);
    }

    void RefreshExplorerHomeViews() => ApplyToBrowsers(window => window.ForEachExplorerPane(pane =>
    {
        if (pane.Location == Home) pane.RenderContent(keepCount: true);
    }));

    void AppendQuickAccessSidebar()
    {
        if (prefs.NavigationPanelMode == "Hidden") return;
        RequestWindowsQuickAccess();
        var folders = QuickAccessFolders.ToArray();
        if (folders.Length == 0) return;
        SideLabel("QUICK ACCESS", 22);
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in folders)
        {
            var label = QuickAccessLabel(path);
            var known = (splitOwner ?? this).quickAccessKnownFolders?
                .FirstOrDefault(folder => string.Equals(folder.Path, path, StringComparison.OrdinalIgnoreCase));
            SideLink(path, label, known?.Glyph ?? "\uE8B7", quickAccess: true, compactTag: SidebarIdentity(label, tags));
        }
    }

    void AppendQuickAccessHome(Panel body)
    {
        (splitOwner ?? this).RequestWindowsQuickAccess();
        body.Children.Add(HomeDisclosure("HomeQuickAccess", "Quick access", prefs.HomeQuickAccessExpanded,
            () => { prefs.HomeQuickAccessExpanded = !prefs.HomeQuickAccessExpanded; Save(); }));
        if (!prefs.HomeQuickAccessExpanded) return;
        var visibility = CurrentFileVisibility;
        var folders = new List<FileEntry>();
        foreach (var path in QuickAccessFolders)
        {
            var attributes = ReadItemAttributes(path);
            if (attributes is { } known && !visibility.Includes(known)) continue;
            folders.Add(new FileEntry(path, QuickAccessLabel(path), true, 0, DateTime.MinValue, "Folder")
            {
                Hidden = attributes?.HasFlag(FileAttributes.Hidden) == true
            });
        }
        var panel = folders.Count > 0 ? FileLayout(folders, CurrentView) :
            HomeEmpty("\uE718", "No pinned folders", "Right-click a folder to pin it to Quick access.");
        panel.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(panel);
    }

    string QuickAccessLabel(string path) => (splitOwner ?? this).windowsQuickAccessFolders
        .FirstOrDefault(folder => string.Equals(folder.FileSystemPath, path, StringComparison.OrdinalIgnoreCase))?.Name ?? LabelFor(path);

    void RequestWindowsQuickAccess()
    {
        if (windowsQuickAccessRequested || ToolWindowActive || visualTest && !captureLiveExplorerHome) return;
        windowsQuickAccessRequested = true;
        var reader = new Thread(() =>
        {
            var requested = WindowsNamespaceItems.Read(WindowsQuickAccessLocation);
            var folders = requested.Items.Where(item => item.IsFolder && item.FileSystemPath is { } path && Path.IsPathFullyQualified(path))
                .DistinctBy(item => item.FileSystemPath, StringComparer.OrdinalIgnoreCase).Take(64).ToArray();
            if (Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (shuttingDown) return;
                windowsQuickAccessFolders = folders;
                if (prefs.NavigationPanelMode != "Hidden") RenderSidebar();
                ForEachExplorerPane(pane =>
                {
                    if (pane.Location == Home) pane.RenderContent(keepCount: true);
                });
            });
        }) { IsBackground = true, Name = "Fylr Windows Quick access" };
        reader.SetApartmentState(ApartmentState.STA);
        reader.Start();
    }

    FrameworkElement ExplorerHomeOptions()
    {
        var options = new StackPanel();
        var landing = Capsule("\uE80F", "Open Fylr to · " + LabelFor(PreferredExplorerLanding), () => { });
        landing.HorizontalAlignment = HorizontalAlignment.Left;
        SetDropdown(landing, new[] { Home, ThisPc }.Select(destination => CheckedMenu(LabelFor(destination), PreferredExplorerLanding == destination, () =>
        {
            prefs.ExplorerLanding = destination;
            Save();
            RenderContent(keepCount: true);
        })));
        options.Children.Add(landing);
        options.Children.Add(Toggle("Show recent activity on Home", prefs.ShowHomeRecentFiles, value => prefs.ShowHomeRecentFiles = value));
        return options;
    }
}
