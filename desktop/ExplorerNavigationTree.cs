using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fylr;

sealed partial class FylrWindow
{
    TreeView? explorerFolderTree;
    CancellationTokenSource? explorerTreeLoad;
    bool revealingExplorerPath;

    sealed class ExplorerFolderNode(string path) : TreeViewItem
    {
        public string Folder { get; } = path;
        public bool Requested { get; set; }
        // Levels still to open after Num * (File Explorer's "expand all subfolders"); kept shallow so a drive root stays quick.
        public int ExpandDepth { get; set; }
    }

    void AppendExplorerFolderTree()
    {
        explorerTreeLoad?.Cancel();
        explorerTreeLoad?.Dispose();
        explorerTreeLoad = null;
        explorerFolderTree = null;
        if (splitOwner != null || prefs.NavigationPanelMode != "Full") return;

        SideLabel("FOLDERS", 22);
        var lifetime = explorerTreeLoad = new CancellationTokenSource();
        var tree = explorerFolderTree = new TreeView
        {
            Background = Clear, Foreground = Ink, BorderThickness = new Thickness(0), Padding = new Thickness(0)
        };
        AutomationProperties.SetName(tree, "Folders");
        // Num + opens, Num - closes and Num * opens every subfolder of the selected folder, as in File Explorer.
        // Preview: WPF's own TreeViewItem keys would otherwise take Num * first and only open the placeholder rows.
        tree.PreviewKeyDown += (_, args) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None || tree.SelectedItem is not ExplorerFolderNode selected) return;
            if (args.Key == Key.F2) Rename(selected.Folder, null, selected);
            else if (args.Key == Key.Multiply) ExpandExplorerBranch(selected, 3);
            else if (args.Key == Key.Add) selected.IsExpanded = true;
            else if (args.Key == Key.Subtract) selected.IsExpanded = false;
            else return;
            args.Handled = true;
        };
        ScrollViewer.SetVerticalScrollBarVisibility(tree, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(tree, ScrollBarVisibility.Disabled);
        // "Show all folders" adds Desktop, the user folder and the shell places around the drives, as Explorer's tree does;
        // "Show libraries" adds Libraries.
        if (prefs.NavigationShowAllFolders)
        {
            AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Desktop");
            AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName);
        }
        if (prefs.NavigationShowLibraries) tree.Items.Add(ExplorerLibrariesNode());
        foreach (var drive in drives)
            tree.Items.Add(MakeExplorerFolderNode(drive.Name, DriveTitle(drive) + " (" + drive.Name[..2] + ")", lifetime.Token));
        if (prefs.NavigationShowAllFolders)
        {
            tree.Items.Add(ExplorerLinkNode(Network, "Network", "\uE968"));
            tree.Items.Add(ExplorerLinkNode(WindowsLocationPrefix + ControlPanelRoot, "Control Panel", ControlPanelGlyph));
            tree.Items.Add(ExplorerLinkNode(WindowsLocationPrefix + RecycleBinFolder, "Recycle Bin", "\uE74D"));
        }
        tree.ContextMenu = AcrylicMenu();
        tree.ContextMenu.Opened += (_, _) =>
        {
            tree.ContextMenu.Items.Clear();
            foreach (var item in NavigationPaneOptionItems()) tree.ContextMenu.Items.Add(item);
        };
        sidebar.Children.Add(tree);
        if (prefs.NavigationExpandToOpenFolder)
            Dispatcher.BeginInvoke(() => SyncExplorerTree(ActiveSplitBrowser.Location), System.Windows.Threading.DispatcherPriority.Background);

        void AddRoot(string path, string label)
        {
            if (Directory.Exists(path)) tree.Items.Add(MakeExplorerFolderNode(path, label, lifetime.Token));
        }
    }

    IEnumerable<MenuItem> NavigationPaneOptionItems()
    {
        yield return CheckedMenu("Expand to open folder", prefs.NavigationExpandToOpenFolder,
            () => ChangeNavigationOption(() => prefs.NavigationExpandToOpenFolder = !prefs.NavigationExpandToOpenFolder));
        yield return CheckedMenu("Show all folders", prefs.NavigationShowAllFolders,
            () => ChangeNavigationOption(() => prefs.NavigationShowAllFolders = !prefs.NavigationShowAllFolders));
        yield return CheckedMenu("Show libraries", prefs.NavigationShowLibraries,
            () => ChangeNavigationOption(() => prefs.NavigationShowLibraries = !prefs.NavigationShowLibraries));
    }

    void ChangeNavigationOption(Action change)
    {
        change();
        Save();
        ApplyToBrowsers(window => window.RenderSidebar());
    }

    // "Expand to open folder": the tree follows the folder you are in without taking keyboard focus.
    void SyncExplorerTree(string location)
    {
        var owner = splitOwner ?? this;
        if (!prefs.NavigationExpandToOpenFolder || owner.explorerFolderTree is not { IsVisible: true }) return;
        owner.RevealExplorerLocation(location, focus: false);
    }

    TreeViewItem ExplorerLinkNode(string location, string label, string glyph)
    {
        var header = Horizontal();
        Put(header, SidebarSymbol(glyph, location, 18));
        var title = SidebarLabel(label, 11.5);
        title.Margin = new Thickness(7, 0, 0, 0);
        Put(header, title);
        var node = new TreeViewItem { Header = header, ToolTip = label, Style = (Style)FindResource("FylrSidebarTreeItem") };
        AutomationProperties.SetName(node, label);
        node.Selected += (_, args) =>
        {
            if (args.OriginalSource != node) return;
            args.Handled = true;
            if (!revealingExplorerPath) ActiveSplitBrowser.Navigate(location);
        };
        return node;
    }

    TreeViewItem ExplorerLibrariesNode()
    {
        var node = ExplorerLinkNode(WindowsLocationPrefix + "shell:Libraries", "Libraries", "\uE8F1");
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Libraries");
        try
        {
            if (Directory.Exists(folder))
                foreach (var library in Directory.EnumerateFiles(folder, "*.library-ms").Order(StringComparer.CurrentCultureIgnoreCase))
                    node.Items.Add(ExplorerLinkNode(WindowsLocationPrefix + library, Path.GetFileNameWithoutExtension(library), "\uE8F1"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return node;
    }

    ExplorerFolderNode MakeExplorerFolderNode(string path, string label, CancellationToken token, bool hidden = false)
    {
        var icon = path == Path.GetPathRoot(path) ? "\uEDA2" : "\uE8B7";
        var header = Horizontal();
        var symbol = SidebarSymbol(icon, path, 18);
        FadeHiddenArtwork(symbol, hidden);
        Put(header, symbol);
        var title = SidebarLabel(label, 11.5);
        if (hidden) title.Foreground = HiddenItemForeground;
        title.Margin = new Thickness(7, 0, 0, 0);
        Put(header, title);
        var node = new ExplorerFolderNode(path)
        {
            Header = header,
            ToolTip = path,
            Style = (Style)FindResource("FylrSidebarTreeItem")
        };
        ApplyArtworkAccent(node, symbol);
        AutomationProperties.SetName(node, label);
        if (hidden) AutomationProperties.SetItemStatus(node, "Hidden");
        AddMiddleClickFolderGesture(node, path);
        node.ContextMenu = ItemMenu(path);
        node.Items.Add(new TreeViewItem { Header = "Loading…", IsEnabled = false });
        node.Selected += (_, args) =>
        {
            if (args.OriginalSource != node) return;
            args.Handled = true;
            if (!revealingExplorerPath) ActiveSplitBrowser.Navigate(path);
        };
        node.Expanded += async (_, args) =>
        {
            if (args.OriginalSource != node || node.Requested || token.IsCancellationRequested) return;
            node.Requested = true;
            try
            {
                var visibility = CurrentFileVisibility;
                var folders = await Task.Run(() => ReadPickerSubfolders(path, visibility, token), token);
                if (token.IsCancellationRequested) return;
                RemoveLoading();
                var shown = 0;
                void ShowMore()
                {
                    var children = node.Items.OfType<ExplorerFolderNode>().Select(child => child.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var batch = folders.Skip(shown).Take(200).ToArray();
                    foreach (var child in batch)
                        if (children.Add(child.Path)) node.Items.Add(MakeExplorerFolderNode(child.Path, Path.GetFileName(child.Path), token, child.Hidden));
                    shown += batch.Length;
                    if (shown >= folders.Length) return;
                    var more = new TreeViewItem { Header = Text("Show more folders…", 11, Muted), Style = node.Style };
                    more.Selected += (_, eventArgs) =>
                    {
                        eventArgs.Handled = true;
                        node.Items.Remove(more);
                        ShowMore();
                    };
                    node.Items.Add(more);
                }
                ShowMore();
                if (node.ExpandDepth > 0)
                    foreach (var child in node.Items.OfType<ExplorerFolderNode>()) ExpandExplorerBranch(child, node.ExpandDepth - 1);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                if (token.IsCancellationRequested) return;
                RemoveLoading();
                node.Items.Add(new TreeViewItem { Header = "Cannot read this folder", IsEnabled = false, ToolTip = error.Message });
            }
        };
        return node;

        void RemoveLoading()
        {
            if (node.Items.Count > 0 && node.Items[0] is TreeViewItem { IsEnabled: false }) node.Items.RemoveAt(0);
        }
    }

    static void ExpandExplorerBranch(ExplorerFolderNode node, int depth)
    {
        node.ExpandDepth = depth;
        node.IsExpanded = true;
        if (depth <= 0 || !node.Requested) return;
        foreach (var child in node.Items.OfType<ExplorerFolderNode>()) ExpandExplorerBranch(child, depth - 1);
    }

    bool RevealExplorerLocation(string destination, bool focus = true)
    {
        if (explorerFolderTree is not { IsVisible: true } tree || explorerTreeLoad == null ||
            !Path.IsPathFullyQualified(destination) || !Directory.Exists(destination) ||
            Path.GetPathRoot(destination) is not { Length: > 0 } rootPath) return false;

        var token = explorerTreeLoad.Token;
        var branch = FindOrAdd(tree.Items, rootPath, rootPath);
        foreach (var segment in destination[rootPath.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            branch.IsExpanded = true;
            branch = FindOrAdd(branch.Items, Path.Combine(branch.Folder, segment), segment);
        }
        revealingExplorerPath = true;
        try
        {
            branch.IsSelected = true;
            branch.BringIntoView();
            if (focus) Keyboard.Focus(branch);
        }
        finally { revealingExplorerPath = false; }
        return true;

        ExplorerFolderNode FindOrAdd(ItemCollection nodes, string path, string label)
        {
            var existing = nodes.OfType<ExplorerFolderNode>().FirstOrDefault(item => item.Folder.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (existing != null) return existing;
            var added = MakeExplorerFolderNode(path, label, token, ReadFileEntry(path, label)?.Hidden == true);
            nodes.Add(added);
            return added;
        }
    }
}
