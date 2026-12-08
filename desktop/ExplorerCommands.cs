using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Fylr;

// File Explorer's command bar order and the smaller Explorer behaviours that sit around it:
// New, Cut, Copy, Paste, Rename, Delete, Sort, View, See more; multi-item Enter; "Compress to" ZIP or TAR.
sealed partial class FylrWindow
{
    readonly List<Button> explorerSelectionCommands = [];

    // Cut / Copy go between New and Paste, Rename / Delete after Paste, as in File Explorer.
    void AddExplorerEditCommands(FylrWindow browser, bool afterPaste)
    {
        if (!afterPaste)
        {
            AddSelectionCommand("", "Cut", () => browser.Stage(browser.selection.ToArray(), true));
            AddSelectionCommand("", "Copy", () => browser.Stage(browser.selection.ToArray(), false));
            return;
        }
        AddSelectionCommand("", "Rename", () =>
        {
            if (browser.selection.Count == 1) browser.Rename(browser.selection.First());
            else if (browser.selection.Count > 1) browser.RenameMany(browser.selection.ToArray());
        });
        AddSelectionCommand("", "Delete", () => browser.Remove(browser.selection.ToArray(), true));
        UpdateExplorerCommandStates();

        void AddSelectionCommand(string glyph, string label, Action action)
        {
            var button = Capsule(glyph, label, () => { if (browser.selection.Count > 0) action(); });
            button.ToolTip = label;
            explorerSelectionCommands.Add(button);
            fileCommands.Children.Add(button);
        }
    }

    void UpdateExplorerCommandStates()
    {
        var owner = splitOwner ?? this;
        var any = owner.ActiveSplitBrowser.selection.Count > 0;
        foreach (var button in owner.explorerSelectionCommands) button.IsEnabled = any;
    }

    // The "See more" (…) menu: Undo, Pin to Quick access, Select all / none / Invert selection, Properties, Options.
    Button ExplorerSeeMoreButton(FylrWindow browser)
    {
        var more = Capsule("", "See more", () => { });
        more.ToolTip = "See more";
        SetDropdown(more, []);
        more.ContextMenu!.Opened += (_, _) =>
        {
            var menu = more.ContextMenu;
            menu.Items.Clear();
            menu.Items.Add(MenuAction("Undo", () => browser.UndoOrRedo(redo: false), "Ctrl+Z", ""));
            menu.Items.Add(MenuAction("Redo", () => browser.UndoOrRedo(redo: true), "Ctrl+Y", ""));
            var folder = browser.Location;
            if (Directory.Exists(folder))
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(MenuAction(IsQuickAccessFolder(folder) ? "Unpin from Quick access" : "Pin to Quick access",
                    () => ToggleQuickAccessFolder(folder), null, ""));
            }
            menu.Items.Add(new Separator());
            var any = browser.drawnItems.Count > 0;
            var all = MenuAction("Select all", browser.SelectAllFiles, "Ctrl+A", "");
            all.IsEnabled = any;
            menu.Items.Add(all);
            var none = MenuAction("Select none", browser.ClearFileSelection, null, "");
            none.IsEnabled = browser.selection.Count > 0;
            menu.Items.Add(none);
            var invert = MenuAction("Invert selection", () =>
            {
                browser.selectionBeforeMenu = new HashSet<string>(browser.selection, StringComparer.OrdinalIgnoreCase);
                browser.InvertFileSelection();
            }, null, "");
            invert.IsEnabled = any;
            menu.Items.Add(invert);
            menu.Items.Add(new Separator());
            var target = browser.selection.FirstOrDefault() ?? (Directory.Exists(folder) ? folder : null);
            var properties = MenuAction("Properties", () => { if (target != null) browser.ShowItemProperties(target); }, "Alt+Enter", "");
            properties.IsEnabled = target != null;
            menu.Items.Add(properties);
            menu.Items.Add(MenuAction("Options", OpenSettings, null, ""));
        };
        return more;
    }

    // "N items selected  •  size", like File Explorer's status bar. Folder sizes are not counted, as in Explorer.
    string SelectionStatusText()
    {
        var count = selection.Count;
        var text = $"{count:N0} {(count == 1 ? "item" : "items")} selected";
        if (visible.Count > 50_000) return text;
        long bytes = 0;
        var files = 0;
        foreach (var entry in visible)
            if (!entry.Folder && selection.Contains(entry.Path)) { bytes += entry.Bytes; files++; }
        return files > 0 ? text + "  •  " + SizeText(bytes) : text;
    }

    // Enter with several items selected opens each one; folders open in background tabs.
    void OpenSelectedItems()
    {
        var paths = selection.ToArray();
        if (paths.Length > 15 && !ConfirmAction("Open items", $"Open {paths.Length:N0} items?",
            "Each selected file opens in its own app and each folder in a new tab.", "Open", "")) return;
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) OpenFolderInBackgroundTab(path);
            else OpenPath(path);
        }
    }

    // Explorer's "Compress to > ZIP file / TAR file": all selected items go into one archive next to them.
    void CompressItems(string[] paths, bool tar)
    {
        paths = paths.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
        if (paths.Length == 0) return;
        var first = Path.TrimEndingDirectorySeparator(paths[0]);
        var folder = Path.GetDirectoryName(first);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        var name = Directory.Exists(first) ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first);
        var target = UniqueTarget(folder, name + (tar ? ".tar" : ".zip"), false);
        RunFileAction(tar ? "TAR archive created." : "ZIP archive created.", () =>
        {
            var pending = Path.Combine(folder, ".fylr-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (tar) WriteTar(pending, paths);
                else
                {
                    using var zip = ZipFile.Open(pending, ZipArchiveMode.Create);
                    foreach (var path in paths)
                    {
                        var entry = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                        if (Directory.Exists(path)) AddFolderToZip(zip, path, entry);
                        else zip.CreateEntryFromFile(path, entry);
                    }
                }
                File.Move(pending, target);
            }
            finally
            {
                try { File.Delete(pending); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }, FeedbackCue.Done, () => RevealResult(target));
    }

    static void WriteTar(string archive, string[] paths)
    {
        using var stream = File.Create(archive);
        using var writer = new System.Formats.Tar.TarWriter(stream, System.Formats.Tar.TarEntryFormat.Pax, leaveOpen: false);
        foreach (var path in paths)
        {
            var root = Path.TrimEndingDirectorySeparator(path);
            var name = Path.GetFileName(root);
            if (!Directory.Exists(root)) { writer.WriteEntry(root, name); continue; }
            var folders = new Stack<(string Source, string Entry)>();
            folders.Push((root, name));
            while (folders.TryPop(out var current))
            {
                writer.WriteEntry(current.Source, current.Entry);
                foreach (var item in new DirectoryInfo(current.Source).EnumerateFileSystemInfos())
                {
                    if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    var entry = current.Entry + "/" + item.Name;
                    if (item is DirectoryInfo directory) folders.Push((directory.FullName, entry));
                    else writer.WriteEntry(item.FullName, entry);
                }
            }
        }
    }

    MenuItem CompressToMenu(string[] paths)
    {
        var compress = MenuEntry("Compress to", "");
        compress.Items.Add(MenuAction("ZIP file", () => CompressItems(paths, tar: false), null, ""));
        compress.Items.Add(MenuAction("TAR file", () => CompressItems(paths, tar: true), null, ""));
        return compress;
    }
}
