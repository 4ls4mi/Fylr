using System;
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
        tree.KeyDown += (_, args) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None || tree.SelectedItem is not ExplorerFolderNode selected) return;
            if (args.Key == Key.Multiply) ExpandExplorerBranch(selected, 3);
            else if (args.Key == Key.Add) selected.IsExpanded = true;
            else if (args.Key == Key.Subtract) selected.IsExpanded = false;
            else return;
            args.Handled = true;
        };
        ScrollViewer.SetVerticalScrollBarVisibility(tree, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(tree, ScrollBarVisibility.Disabled);
        foreach (var drive in drives)
            tree.Items.Add(MakeExplorerFolderNode(drive.Name, DriveTitle(drive) + " (" + drive.Name[..2] + ")", lifetime.Token));
        sidebar.Children.Add(tree);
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

    bool RevealExplorerLocation(string destination)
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
            Keyboard.Focus(branch);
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
