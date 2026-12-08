using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    TreeView BuildPickerFolderTree(bool thisPc, Action<string?> browse, CancellationToken cancellation)
    {
        var tree = new TreeView { Background = Clear, Foreground = Ink, BorderThickness = new Thickness(0), Padding = new Thickness(0) };
        tree.ItemContainerStyle = (Style)FindResource("FylrPickerTreeItem");
        AutomationProperties.SetAutomationId(tree, thisPc ? "FylrPickerThisPcTree" : "FylrPickerDriveTree");
        if (thisPc) tree.Items.Add(Node(null, "This PC", "\uEDA2"));
        else foreach (var drive in DriveInfo.GetDrives()) tree.Items.Add(Node(drive.Name, DriveLabel(drive.Name), "\uEDA2"));
        return tree;

        string DriveLabel(string path)
        {
            try { return LabelFor(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return path; }
        }

        TreeViewItem Node(string? path, string label, string icon, bool hidden = false)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,5,0,5) };
            var symbol = FollowsWindowsAppearance && path != null ? WindowsItemGraphic(path, 14, folder: true, defer: false) : Glyph(icon, 14, Muted);
            FadeHiddenArtwork(symbol, hidden);
            symbol.Margin = new Thickness(0, 0, 5, 0);
            header.Children.Add(symbol);
            header.Children.Add(Text(label, 11.5, hidden ? HiddenItemForeground : Ink));
            var item = new TreeViewItem { Header = header, Tag = path, ToolTip = path ?? "Browse all drives" };
            item.Style = (Style)FindResource("FylrPickerTreeItem");
            AutomationProperties.SetName(item,label);
            if (hidden) AutomationProperties.SetItemStatus(item, "Hidden");
            item.Items.Add(new TreeViewItem { Header = "Loading…", IsEnabled = false });
            item.Selected += (_, e) => { if (e.OriginalSource != item) return; e.Handled = true; browse(path); };
            var loaded = false;
            var reading = false;
            item.Expanded += async (_, e) =>
            {
                if (e.OriginalSource != item || loaded || reading || cancellation.IsCancellationRequested) return;
                e.Handled = true;
                reading = true;
                try
                {
                    var visibility = CurrentFileVisibility;
                    var children = path == null ? DriveInfo.GetDrives().Select(drive => new FolderTreeEntry(drive.Name, false)).ToArray()
                        : await Task.Run(() => ReadPickerSubfolders(path, visibility, cancellation), cancellation);
                    if (cancellation.IsCancellationRequested) return;
                    item.Items.Clear();
                    var shown = 0;
                    void More()
                    {
                        foreach (var child in children.Skip(shown).Take(200))
                            item.Items.Add(Node(child.Path, path == null ? DriveLabel(child.Path) : Path.GetFileName(child.Path),
                                path == null ? "\uEDA2" : "\uE8B7", child.Hidden));
                        shown = Math.Min(shown + 200, children.Length);
                        if (shown < children.Length)
                        {
                            var more = new TreeViewItem { Header = Text("Show more folders…",11,Muted), Style = (Style)FindResource("FylrPickerTreeItem") };
                            more.Selected += (_, args) => { args.Handled = true; item.Items.Remove(more); More(); };
                            item.Items.Add(more);
                        }
                    }
                    More();
                    loaded = true;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    item.Items.Clear();
                    item.Items.Add(new TreeViewItem { Header = Text("Cannot read this folder",10,Muted), IsEnabled = false, ToolTip = error.Message });
                }
                finally { reading = false; }
            };
            return item;
        }
    }

    readonly record struct FolderTreeEntry(string Path, bool Hidden);

    static FolderTreeEntry[] ReadPickerSubfolders(string path, ExplorerFileVisibility visibility, CancellationToken cancellation)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint | visibility.AttributesToSkip };
        return new DirectoryInfo(path).EnumerateDirectories("*", options).Where(child =>
        {
            cancellation.ThrowIfCancellationRequested();
            return visibility.Includes(child.Attributes);
        }).OrderBy(child => child.Name, ExplorerNameOrder)
            .Select(child => new FolderTreeEntry(child.FullName, child.Attributes.HasFlag(FileAttributes.Hidden))).ToArray();
    }
}
