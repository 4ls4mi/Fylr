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
            _ = ShellNewTypes();
            AddSelectionCommand("", "Cut", () => browser.Stage(browser.selection.ToArray(), true));
            AddSelectionCommand("", "Copy", () => browser.Stage(browser.selection.ToArray(), false));
            return;
        }
        AddSelectionCommand("", "Rename", () =>
        {
            if (browser.selection.Count == 1) browser.Rename(browser.selection.First());
            else if (browser.selection.Count > 1) browser.RenameMany(browser.selection.ToArray());
        });
        // Its own button, so batch rename is not hidden behind Rename with several items selected.
        AddSelectionCommand("\uE932", "Batch rename", () => browser.RenameMany(browser.selection.ToArray()));
        explorerSelectionCommands[^1].ToolTip = "Batch rename: rename many files at once with ready-made presets (select files, then F2)";
        AddSelectionCommand("\uE72D", "Share", () => browser.ShareItems(browser.selection.ToArray()));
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
        if (files > 0) text += "  •  " + SizeText(bytes);
        return count > 1 ? text + "  •  F2 to batch rename" : text;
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
    void CompressItems(string[] paths, bool tar, bool sevenZip = false)
    {
        paths = paths.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
        if (paths.Length == 0) return;
        var first = Path.TrimEndingDirectorySeparator(paths[0]);
        var folder = Path.GetDirectoryName(first);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        var name = Directory.Exists(first) ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first);
        var target = UniqueTarget(folder, name + (sevenZip ? ".7z" : tar ? ".tar" : ".zip"), false);
        RunFileAction(sevenZip ? "7z archive created." : tar ? "TAR archive created." : "ZIP archive created.", () =>
        {
            var pending = Path.Combine(folder, ".fylr-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (sevenZip) Write7z(pending, paths);
                else if (tar) WriteTar(pending, paths);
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

    // Windows 11 ships bsdtar (libarchive) as tar.exe: it writes 7z and reads 7z and RAR, so no extra download is needed.
    static string SystemTar => Path.Combine(Environment.SystemDirectory, "tar.exe");

    static bool IsSystemTarArchive(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".7z" or ".rar" or ".xz" or ".bz2" or ".tbz2" or ".txz" or ".zst" && File.Exists(SystemTar);

    static void Write7z(string archive, string[] paths)
    {
        List<string> arguments = ["--format", "7zip", "-cf", archive];
        foreach (var path in paths)
        {
            var root = Path.TrimEndingDirectorySeparator(path);
            arguments.AddRange(["-C", Path.GetDirectoryName(root) ?? root, Path.GetFileName(root)]);
        }
        RunSystemTar(arguments);
    }

    static void RunSystemTar(IEnumerable<string> arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo(SystemTar)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException("Windows could not start tar.exe.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        _ = output.Result;
        if (process.ExitCode != 0)
            throw new IOException(string.IsNullOrWhiteSpace(errors) ? "The archive tool reported an error." : errors.Trim().Split('\n')[^1].Trim());
    }

    MenuItem CompressToMenu(string[] paths)
    {
        var compress = MenuEntry("Compress to", "");
        compress.Items.Add(MenuAction("ZIP file", () => CompressItems(paths, tar: false), null, ""));
        var sevenZip = MenuAction("7z file", () => CompressItems(paths, tar: false, sevenZip: true), null, "\uE7B8");
        sevenZip.IsEnabled = File.Exists(SystemTar);
        compress.Items.Add(sevenZip);
        compress.Items.Add(MenuAction("TAR file", () => CompressItems(paths, tar: true), null, "\uE7B8"));
        return compress;
    }
}

sealed partial class FylrWindow
{
    // Windows' own Share sheet (the modern share UI), opened through the shell's "Windows.ModernShare" command for the
    // selected items, owned by this window, exactly as Explorer's Share button does.
    void ShareItems(string[] paths)
    {
        paths = paths.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
        if (paths.Length == 0) return;
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(paths[0]));
        var sameFolder = paths.Where(path => string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)), parent, StringComparison.OrdinalIgnoreCase)).ToArray();
        var owner = new System.Windows.Interop.WindowInteropHelper(BrowserOwner).Handle;
        var menu = ShellMenu.OpenPaths(owner, sameFolder);
        if (menu == null) { Notify("Windows could not open Share for these items."); return; }
        var share = FindShare(menu, menu.Actions);
        if (share == null || !menu.Invoke(share.Command, sameFolder[0])) Notify("Sharing isn't available for these items.");
        // The share sheet runs on its own; the menu object can go once the command has been sent.
        Dispatcher.BeginInvoke(menu.Dispose, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    static ShellMenu.Action? FindShare(ShellMenu menu, IReadOnlyList<ShellMenu.Action> actions)
    {
        foreach (var action in actions)
        {
            if (action.Children.Count == 0 && (menu.CanonicalVerb(action.Command).Equals("Windows.ModernShare", StringComparison.OrdinalIgnoreCase) ||
                action.Label.Equals("Share", StringComparison.CurrentCultureIgnoreCase))) return action;
            if (FindShare(menu, action.Children) is { } nested) return nested;
        }
        return null;
    }
}
