using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    static MenuItem MenuAction(string text, Action click, string? key = null, string? glyph = null)
    {
        var item = MenuEntry(text, glyph);
        item.InputGestureText = key ?? "";
        item.Click += (_, _) => click();
        return item;
    }

    static MenuItem MenuEntry(string text, string? glyph = null, string? color = null)
    {
        var (symbol, actionTone) = MenuActionAppearance(text);
        var tone = color ?? actionTone;
        var accent = tone == null ? ThemeBrush("#CEAEFF") : BrushOf(LightAppearance.Tone(tone));
        var item = new MenuItem { Header = text, Icon = Glyph(glyph ?? symbol, 15, accent), BorderBrush = accent };
        if (tone != null) ActionHighlight.Apply(item, accent);
        return item;
    }

    static (string Glyph, string? Tone) MenuActionAppearance(string label) => label.ToLowerInvariant() switch
        {
            "cut" => ("\uE8C6", "#84DCCE"),
            "undo" => ("\uE7A7", "#A9C6FF"),
            "redo" => ("\uE7A6", "#A9C6FF"),
            "refresh" => ("\uE72C", "#97E8B9"),
            "select all" => ("\uE8B3", "#DDB1FF"),
            "paste" => ("\uE77F", "#A9C6FF"),
            var s when s.StartsWith("move to trash", StringComparison.Ordinal) => ("\uE74D", "#FFBC89"),
            var s when s.StartsWith("delete permanently", StringComparison.Ordinal) => ("\uEA39", "#FFA8BE"),
            var s when s.Contains("delete") || s.Contains("trash") || s.Contains("remove") => ("\uE74D", "#FFA5B8"),
            var s when s.StartsWith("rename", StringComparison.Ordinal) => ("\uE8AC", "#C6A5FF"),
            var s when s == "move" || s.StartsWith("move ", StringComparison.Ordinal) => ("\uE7C0", "#84DCCE"),
            var s when s.StartsWith("create link", StringComparison.Ordinal) || s.StartsWith("create shortcut", StringComparison.Ordinal) => ("\uE71B", "#FFD089"),
            var s when s.Contains("archive") || s.Contains("compress") || s.Contains("extract") => ("\uE7B8", "#FFD282"),
            var s when s.Contains("playlist") || s.Contains("play ") || s.Contains("queue") => ("\uE768", "#FFBA81"),
            var s when s.Contains("git") || s.Contains("terminal") || s.Contains("wezterm") => ("\uE756", "#97E8B9"),
            var s when s.Contains("scan") || s.Contains("access to") => ("\uEA18", "#78DFED"),
            var s when s.Contains("pin") || s.Contains("favourite") => ("\uE718", "#FFE08D"),
            var s when s.Contains("copy") => ("\uE8C8", "#9BBCFF"),
            var s when s.Contains("paste") => ("\uE8C8", "#A9C6FF"),
            var s when s.Contains("share") || s.Contains("send") => ("\uE72D", "#81E3D6"),
            var s when s.Contains("previous") || s.Contains("reset") => ("\uE777", "#A9C6FF"),
            var s when s.Contains("icon") || s.Contains("view") => ("\uE790", "#DDB1FF"),
            var s when s.Contains("open") => ("\uE8E5", "#9BBCFF"),
            var s when s.Contains("print") => ("\uE749", "#B7E5FF"),
            var s when s.Contains("folder") || s.Contains("library") => ("\uE8B7", "#FAC48D"),
            _ => ("\uE712", null)
        };

    ContextMenu ItemMenu(string? fixedPath = null, Func<string, string[]>? selectedPaths = null,
        Action<string>? openAction = null, Window? shellOwner = null, Action? refreshPicker = null)
    {
        var menu = AcrylicMenu();
        menu.MinWidth = 280;
        menu.MaxHeight = Math.Min(660, SystemParameters.WorkArea.Height * .84);
        ShellMenu? shellMenu = null;
        menu.Closed += (_, _) =>
        {
            var closed = shellMenu;
            shellMenu = null;
            if (closed != null) Dispatcher.BeginInvoke(closed.Dispose, System.Windows.Threading.DispatcherPriority.ContextIdle);
        };
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            var path = fixedPath ?? (menu.PlacementTarget as FrameworkElement)?.Tag as string;
            if (path == null) return;
            var paths = selectedPaths?.Invoke(path) ?? (selection.Contains(path) ? selection.ToArray() : [path]);
            var rootDrive = Path.GetPathRoot(path)?.Equals(path, StringComparison.OrdinalIgnoreCase) == true;
            var isFile = File.Exists(path);
            var isFolder = Directory.Exists(path);
            var locked = isFile && ProtectedFiles.IsLocked(path);
            // Windows 11 layout in Fylr's style: an icon row for the everyday actions, a short list of frequent commands,
            // grouped submenus, and "More options" with everything else, Windows' own entries included.
            // Shift+right-click (or Shift+F10) shows the full list flat, like Explorer's extended menu.
            var extended = forceExtendedMenu ?? Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (!rootDrive)
            {
                var actions = new UniformActionRow();
                actions.Add(ActionButton("Cut", () => Stage(paths, true), menu, "Cut (Ctrl+X) — move on paste"));
                actions.Add(ActionButton("Copy", () => Stage(paths, false), menu, "Copy (Ctrl+C)"));
                var renameHost = menu.PlacementTarget as FrameworkElement;
                // In the file area the tile is found by path; elsewhere (picker, tree, sidebar) the clicked element holds the name.
                actions.Add(ActionButton("Rename", () => Rename(path, refreshPicker,
                    renameHost != null && drawnItems.ContainsKey(path) && drawnItems[path] == renameHost ? null : renameHost), menu, "Rename (F2)"));
                actions.Add(ActionButton("Share", () => ShareItems(paths), menu, "Share with Windows"));
                actions.Add(ActionButton("Delete", () => Remove(paths, true, refreshPicker), menu, "Move to Trash (Del)"));
                menu.Items.Add(actions);
            }
            var openItem = MenuAction("Open", () => { if (openAction != null) openAction(path); else OpenPath(path); }, "Enter", "\uE8E5");
            menu.Items.Add(openItem);
            if (paths.Length > 1 && !rootDrive && selection.Contains(path))
                menu.Items.Add(MenuAction($"Batch rename {paths.Length:N0} items…", () => RenameMany(paths), "F2", "\uE932"));
            if (isFolder) menu.Items.Add(MenuAction("Open in new tab", () => OpenFolderInBackgroundTab(path), null, "\uE8F6"));

            var more = MenuEntry("More options", "\uE712");
            ItemsControl overflow = extended ? menu : more;
            void Group(MenuItem group) { if (group.Items.Count == 0) return; if (extended) foreach (var item in group.Items.OfType<object>().ToList()) { group.Items.Remove(item); menu.Items.Add(item); } else menu.Items.Add(group); }

            // Open ▸ new window, file location, Terminal, Quick view.
            var openIn = MenuEntry("Open in", "\uE8A7");
            if (isFolder) openIn.Items.Add(MenuAction("New window", () => OpenBrowserWindow(path), null, "\uE8A7"));
            // Search, Recent, Favourites and Tags list items from many folders; jump to the real folder with the item selected.
            if (openAction == null && !rootDrive && !string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)),
                Path.TrimEndingDirectorySeparator(Location), StringComparison.OrdinalIgnoreCase))
                openIn.Items.Add(MenuAction("File location", () => OpenFileLocation(path), null, "\uE838"));
            if (isFolder) openIn.Items.Add(MenuAction("Terminal", () => OpenTerminal(path), null, "\uE756"));
            openIn.Items.Add(MenuAction("Quick view", () => QuickView(path), "Space", "\uE8A7"));
            Group(openIn);
            if (isFolder && HasFileClipboard()) menu.Items.Add(MenuAction("Paste into folder", () => Paste(path, refreshPicker), "Ctrl+V", "\uE77F"));
            if (isFolder || IsQuickAccessFolder(path))
                menu.Items.Add(MenuAction(IsQuickAccessFolder(path) ? "Unpin from Quick access" : "Pin to Quick access",
                    () => ToggleQuickAccessFolder(path), null, "\uE718"));

            // OneDrive and other cloud folders: Explorer's two availability commands.
            if (!rootDrive && ShellProperties.InSyncRoot(path))
            {
                menu.Items.Add(MenuAction("Always keep on this device", () => SetCloudPinned(paths, true), null, "\uE73E"));
                menu.Items.Add(MenuAction("Free up space", () => SetCloudPinned(paths, false), null, "\uE753"));
            }
            if (!rootDrive && shellOwner == null)
            {
                var compress = CompressToMenu(paths);
                if (isFile && (IsZip(path) || IsTar(path) || IsSystemTarArchive(path)))
                {
                    compress.Items.Add(new Separator());
                    compress.Items.Add(MenuAction("Extract all…", () => Extract(path), null, "\uE8B5"));
                }
                compress.Items.Add(MenuAction("ZIP archive in another folder…", () => Compress(path), null, "\uE7B8"));
                menu.Items.Add(compress);
            }

            // Copy as ▸ path with quotes, plain path, shortcut.
            var copyAs = MenuEntry("Copy as", "\uE8C8");
            copyAs.Items.Add(MenuAction("Path in quotes", () => CopyText(string.Join(Environment.NewLine, paths.Select(item => "\"" + item + "\""))),
                shellOwner == null ? "Ctrl+Shift+C" : null, "\uE8C8"));
            copyAs.Items.Add(MenuAction("Plain path", () => CopyText(string.Join(Environment.NewLine, paths)), null, "\uE8C8"));
            if (!rootDrive) copyAs.Items.Add(MenuAction("Create link…", () => CreateLink(path), null, "\uE71B"));
            Group(copyAs);

            // Hide & Lock ▸ visibility and Fylr's password protection.
            var hideLock = MenuEntry("Hide & lock", "\uE72E");
            if (!rootDrive && CanEditItemAttributes(path) && ReadItemAttributes(path) is { } attributes)
            {
                var hide = !attributes.HasFlag(FileAttributes.Hidden);
                hideLock.Items.Add(MenuAction(hide ? "Hide" : "Unhide", () => ChangeItemVisibility(paths, hide, refreshPicker),
                    null, hide ? "\uED1A" : "\uE7B3"));
            }
            AddPasswordFileAction(hideLock, path, isFile, rootDrive, locked, refreshPicker);
            if (isFile && !locked) AddAppPasswordAction(hideLock, path);
            Group(hideLock);
            menu.Items.Add(MenuAction("Properties", () => ShowItemProperties(path, shellOwner, refreshPicker), shellOwner == null ? "Alt+Enter" : null, "\uE946"));

            // More options ▸ the rest of Fylr's commands, then every Windows and app entry.
            if (!rootDrive) overflow.Items.Add(DestructiveAction("Delete permanently", () => Remove(paths, false, refreshPicker)));
            var print = MenuAction("Print…", () => Print(path), null, "\uE749");
            print.IsEnabled = isFile;
            overflow.Items.Add(print);
            overflow.Items.Add(MenuAction("Share over LAN…", () => Share(path), null, "\uE72D"));
            var pinned = prefs.Favorites.Contains(path, StringComparer.OrdinalIgnoreCase);
            overflow.Items.Add(MenuAction(pinned ? "Remove from favourites" : "Add to favourites", () => ToggleFavorite(path), null, "\uE734"));
            overflow.Items.Add(MenuAction("Tags…", () => EditTag(path), null, "\uE8EC"));
            overflow.Items.Add(MenuAction("Change icon…", () => { ChangeIcon(path); refreshPicker?.Invoke(); }, null, "\uE790"));
            if (isFile && Path.HasExtension(path))
                overflow.Items.Add(MenuAction("Change icon for this file type…", () => { ChangeIcon(path, true); refreshPicker?.Invoke(); }));
            if (prefs.Icons.ContainsKey(path))
                overflow.Items.Add(MenuAction("Reset icon", () => { prefs.Icons.Remove(path); Save(); ApplyToBrowsers(window => window.RenderAll()); }));
            var typeIcon = "ext:" + Path.GetExtension(path).ToLowerInvariant();
            if (isFile && prefs.Icons.ContainsKey(typeIcon))
                overflow.Items.Add(MenuAction("Reset file type icon", () => { prefs.Icons.Remove(typeIcon); Save(); ApplyToBrowsers(window => window.RenderAll()); }));
            if (!visualTest)
            {
                shellMenu = ShellMenu.Open(new WindowInteropHelper(shellOwner ?? BrowserOwner).Handle, path, extended);
                var shellItems = new List<MenuItem>();
                if (shellMenu?.Actions.Count > 0)
                {
                    foreach (var command in shellMenu.Actions.Where(command => !DuplicatesFylrAction(command.Label)))
                    {
                        var entry = ShellAction(shellMenu, command, path, refreshPicker);
                        // Windows' "Open with" sits right under Open, as in File Explorer.
                        if (command.Label.Replace("&", "").TrimEnd('.', '…', ' ').Equals("Open with", StringComparison.CurrentCultureIgnoreCase))
                            menu.Items.Insert(menu.Items.IndexOf(openItem) + 1, entry);
                        else shellItems.Add(entry);
                    }
                }
                else
                {
                    var verbs = new ContextMenu();
                    AddShellVerbs(verbs, path, refreshPicker);
                    shellItems.AddRange(verbs.Items.OfType<MenuItem>().ToList());
                    verbs.Items.Clear();
                }
                if (shellItems.Count > 0)
                {
                    overflow.Items.Add(new Separator());
                    foreach (var entry in shellItems) overflow.Items.Add(entry);
                }
            }
            if (!extended)
            {
                menu.Items.Add(new Separator());
                more.InputGestureText = "Shift+F10";
                menu.Items.Add(more);
            }
            if (menu.Template.FindName("ContextMenuScroll", menu) is ScrollViewer scroll) scroll.ScrollToTop();
        };
        return menu;
    }

    MenuItem ShellAction(ShellMenu shellMenu, ShellMenu.Action action, string path, Action? completed = null)
    {
        if (action.Children.Count == 0)
            return MenuAction(action.Label, () =>
            {
                if (!AuthorizeAppLaunch(path)) return;
                if (shellMenu.Invoke(action.Command, path)) completed?.Invoke();
                else Notify("Windows could not run that action.");
            });
        var parent = MenuEntry(action.Label);
        foreach (var child in action.Children) parent.Items.Add(ShellAction(shellMenu, child, path, completed));
        return parent;
    }

    static bool DuplicatesFylrAction(string label) => label.ToLowerInvariant() is
        "open" or "open in fylr" or "open in new tab" or "open in new window" or "rename" or "copy" or "cut" or
        "delete" or "create shortcut" or "print" or "properties" or "hide" or "unhide" or "pin to quick access" or "unpin from quick access" or
        "copy as path" or "compress to" or "compress to zip file" or "share";

    sealed class UniformActionRow : System.Windows.Controls.Primitives.UniformGrid
    {
        public UniformActionRow() { Rows = 1; Margin = new Thickness(3, 4, 3, 5); }
        public void Add(UIElement child) => Children.Add(child);
    }

    Button ActionButton(string label, Action click, ContextMenu menu, string? tooltip = null)
    {
        var (glyph, tone) = MenuActionAppearance(label);
        var accent = tone == null ? Ink : BrushOf(LightAppearance.Tone(tone));
        var items = new StackPanel { Margin = new Thickness(0, 2, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        items.Children.Add(!SystemParameters.HighContrast && !FollowsWindowsAppearance
            ? NavigationArtwork.Command(glyph, 22, (accent as SolidColorBrush)?.Color)
            : Glyph(glyph, 22, accent));
        var title = Text(label, 10, accent, FontWeights.SemiBold);
        title.Margin = new Thickness(0, 4, 0, 0);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        items.Children.Add(title);
        var button = ButtonFor(items, () => { menu.IsOpen = false; click(); }, label);
        button.Style = (Style)FindResource("ContextActionButton");
        button.Foreground = accent;
        button.Background = ColoredWash(accent, 39);
        button.BorderBrush = ColoredWash(accent, 90);
        button.Padding = Box(6, 4);
        button.Margin = new Thickness(2, 0, 2, 0);
        if (tooltip != null) button.ToolTip = tooltip;
        return button;
    }

    MenuItem DestructiveAction(string label, Action click)
    {
        var item = MenuEntry(label);
        item.InputGestureText = label.StartsWith("Delete", StringComparison.Ordinal) ? "Shift+Del" : "Del";
        item.Foreground = item.BorderBrush;
        item.Click += (_, _) => click();
        return item;
    }

    void AddShellVerbs(ContextMenu menu, string path, Action? completed = null)
    {
        object? shell = null, folder = null, entry = null, verbs = null;
        var nativeItems = new List<(string name, int index)>();
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
            var parent = Directory.GetParent(path);
            if (parent != null)
            {
                folder = ((dynamic)shell!).NameSpace(parent.FullName);
                if (folder != null) entry = ((dynamic)folder).ParseName(Path.GetFileName(path));
            }
            else
            {
                folder = ((dynamic)shell!).NameSpace(path);
                if (folder != null) entry = ((dynamic)folder).Self;
            }
            if (entry == null) return;
            verbs = ((dynamic)entry).Verbs();
            int count = ((dynamic)verbs).Count;
            for (var index = 0; index < count; index++)
            {
                object verb = ((dynamic)verbs).Item(index);
                try
                {
                    string name = ((dynamic)verb).Name;
                    name = name.Replace("&", "").Trim();
                    if (name.Length == 0 || DuplicatesFylrAction(name)) continue;
                    nativeItems.Add((name, index));
                }
                finally { Release(verb); }
            }
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or ArgumentException) { }
        finally { Release(verbs); Release(entry); Release(folder); Release(shell); }
        foreach (var item in nativeItems.DistinctBy(x => x.name))
            menu.Items.Add(MenuAction(item.name, () =>
            {
                if (!AuthorizeAppLaunch(path)) return;
                InvokeShellVerb(path, item.index);
                completed?.Invoke();
            }));
    }

    void InvokeShellVerb(string path, int index)
    {
        object? shell = null, folder = null, entry = null, verbs = null, verb = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
            var parent = Directory.GetParent(path);
            folder = ((dynamic)shell!).NameSpace(parent?.FullName ?? path);
            entry = parent == null ? ((dynamic)folder!).Self : ((dynamic)folder!).ParseName(Path.GetFileName(path));
            verbs = ((dynamic)entry!).Verbs();
            verb = ((dynamic)verbs).Item(index);
            ((dynamic)verb).DoIt();
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or ArgumentException)
        {
            ShowActionMessage("Action unavailable", "Windows could not run this action for the selected item.");
        }
        finally { Release(verb); Release(verbs); Release(entry); Release(folder); Release(shell); }
    }

    static void Release(object? value) { if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }

    void OpenPath(string path)
    {
        var isFolder = Directory.Exists(path);
        if (!isFolder && ProtectedFiles.IsLocked(path)) { UnlockItemInPlace(path, openAfter: true); return; }
        var entry = drawnItems.TryGetValue(path, out var tile) ? tile.DataContext as FileEntry : null;
        if (isFolder || entry?.Folder == true)
        {
            var fileAreaFocused = scroll.IsKeyboardFocusWithin;
            TrackRecent(path, refreshView: false);
            Navigate(path);
            PlayFeedback(FeedbackCue.Open);
            if (fileAreaFocused) Keyboard.Focus(scroll);
        }
        else if (entry != null || File.Exists(path))
        {
            if (IsProtectedCopy(path)) { UnlockProtectedCopy(path); return; }
            if (UsesBuiltInViewer(path)) { OpenInBuiltInViewer(path); return; }
            if (IsVideo(path)) { PlayInMediaPlayer(path); return; }
            if (ShellExecute(path)) { PlayFeedback(FeedbackCue.Open); TrackRecent(path); }
        }
        else { PlayFeedback(FeedbackCue.Error); Notify("This item is no longer available."); }
    }

    bool ShellExecute(string path, string? verb = null)
    {
        try
        {
            if (string.Equals(verb, "properties", StringComparison.OrdinalIgnoreCase))
                return ShowItemProperties(path);
            if (!AuthorizeAppLaunch(path)) return false;
            // Start programs in their own folder, as File Explorer does. Without this they inherit Fylr's install folder
            // as the working directory, which breaks apps that load files relative to themselves.
            var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            var start = new ProcessStartInfo(path) { UseShellExecute = true, Verb = verb ?? "" };
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder)) start.WorkingDirectory = folder;
            try { Process.Start(start)?.Dispose(); }
            catch (System.ComponentModel.Win32Exception elevation) when (elevation.NativeErrorCode == 740 && string.IsNullOrEmpty(verb))
            {
                // The program always needs administrator rights; ask Windows for them explicitly.
                start.Verb = "runas";
                Process.Start(start)?.Dispose();
            }
            return true;
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            Notify("Windows approval was canceled, so " + Path.GetFileName(path) + " was not started.");
            return false;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Notify(error.Message);
            return false;
        }
    }

    void TrackRecent(string path, bool refreshView = true)
    {
        prefs.Recent.RemoveAll(x => x.Equals(path, StringComparison.OrdinalIgnoreCase));
        prefs.Recent.Insert(0, path);
        if (prefs.Recent.Count > 40) prefs.Recent.RemoveRange(40, prefs.Recent.Count - 40);
        if (browserSession != null && !visualTest) browserSession.QueuePreferencesSave();
        else Save();
        if (refreshView && Location is (Home or Recent)) RenderContent();
    }

    void ToggleFavorite(string path)
    {
        var removed = prefs.Favorites.RemoveAll(x => x.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) prefs.Favorites.Add(path);
        Save();
        RenderContent();
        Notify(removed == 0 ? "Added to favourites." : "Removed from favourites.");
    }

    void EditTag(string path)
    {
        var value = Prompt("Tags", "Tag for " + LabelFor(path), prefs.Tags.GetValueOrDefault(path, ""));
        if (value == null) return;
        if (value.Trim().Length == 0) prefs.Tags.Remove(path);
        else prefs.Tags[path] = value.Trim();
        Save();
        if (Location == Tags) RenderContent();
        Notify("Tags updated.");
    }

    void SaveWorkspace()
    {
        var name = Prompt("Save workspace", "Choose a name for this set of tabs.", "");
        if (string.IsNullOrWhiteSpace(name)) return;
        prefs.Workspaces[name.Trim()] = JsonSerializer.Serialize(tabs.Select(t => t.Location == Search ? Home : t.Location));
        Save();
        ApplyToBrowsers(window => window.RenderSidebar());
    }

    void OpenWorkspace(string name)
    {
        if (!prefs.Workspaces.TryGetValue(name, out var saved)) return;
        try
        {
            var paths = JsonSerializer.Deserialize<string[]>(saved) ?? [];
            tabs.Clear();
            tabs.AddRange(paths.Where(p => !string.IsNullOrEmpty(p) && (p.StartsWith('@') || Directory.Exists(p))).Select(p => new BrowserTab(p)));
            if (tabs.Count == 0) tabs.Add(new BrowserTab(Home));
            SwitchTab(0);
        }
        catch (JsonException) { Notify("Fylr could not open that workspace."); }
    }

    // Larger tool windows (Quick view, BitLocker, device properties) use the same themed window as Fylr's dialogs.
    Window Dialog(string title, FrameworkElement content, double width, double height, ScrollViewer? scroller = null)
    {
        FrameworkElement body = content;
        if (scroller != null) { scroller.Content = content; body = scroller; }
        return PickerWindow(title, body, width, height, this, resizable: true);
    }

    void Rename(string path, Action? completed = null, FrameworkElement? host = null)
    {
        // The item's own name becomes editable in place (file area, picker rows, tree and sidebar); the dialog is only
        // the fallback for items that are not on screen.
        if (selection.Count > 1 && selection.Contains(path) && host == null) { RenameMany(selection.ToArray()); return; }
        if (host == null && BeginInlineRename(path, (typed, after) => RenameTo(path, typed, () => { completed?.Invoke(); after?.Invoke(); })))
            return;
        if (BeginHostRename(host, path, (typed, after) => RenameTo(path, typed, () =>
            {
                completed?.Invoke();
                after?.Invoke();
                ApplyToBrowsers(window => window.RenderSidebar());
            })))
            return;
        if (host != null && BeginInlineRename(path, (typed, after) => RenameTo(path, typed, () => { completed?.Invoke(); after?.Invoke(); })))
            return;
        PromptToRename(path, completed);
    }

    void PromptToRename(string path, Action? completed)
    {
        var original = Path.GetFileName(path);
        var hiddenExtension = Directory.Exists(path) ? "" : HiddenExtension(original);
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        var name = Prompt("Rename", "Rename “" + original + "”", original[..(original.Length - hiddenExtension.Length)], "Rename",
            "\uE8AC", typed => RenameProblem(path, parent, typed.Trim() + hiddenExtension), detail: "Enter a new name.");
        if (!string.IsNullOrWhiteSpace(name)) RenameTo(path, name.Trim() + hiddenExtension, completed);
    }

    void RenameTo(string path, string name, Action? completed = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        if (!ValidName(name))
        {
            ShowActionMessage("Rename", "That name can’t be used", InvalidNameMessage, DialogTone.Warning);
            return;
        }
        var parent = Path.GetDirectoryName(path);
        if (parent == null) return;
        var target = Path.Combine(parent, name);
        if (!string.Equals(path, target, StringComparison.OrdinalIgnoreCase) && (File.Exists(target) || Directory.Exists(target)))
        {
            ShowActionMessage("Rename", "“" + name + "” already exists", "Another item in this folder already has that name. Choose a different name.", DialogTone.Warning);
            return;
        }
        var renamed = false;
        RunFileAction("Name changed.", () =>
        {
            if (!string.Equals(path, target, StringComparison.OrdinalIgnoreCase) && (File.Exists(target) || Directory.Exists(target)))
                throw new IOException("An item with that name already exists.");
            if (Directory.Exists(path)) Directory.Move(path, target);
            else File.Move(path, target);
            renamed = true;
            Dispatcher.Invoke(() => Remap(path, target));
        }, completed: () =>
        {
            if (renamed)
            {
                UndoHistory.Record("rename", () => RenamePathAsync(target, path), () => RenamePathAsync(path, target));
                Reveal([target]);
            }
            completed?.Invoke();
        });
    }

    const string InvalidNameMessage = "A name cannot contain any of these characters: \\ / : * ? \" < > |";

    // Why a typed name cannot be used for this item, or null when it can.
    static string? RenameProblem(string path, string? parent, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Enter a name.";
        if (!ValidName(name)) return InvalidNameMessage;
        if (parent == null) return null;
        var target = Path.Combine(parent, name);
        return !string.Equals(path, target, StringComparison.OrdinalIgnoreCase) && (File.Exists(target) || Directory.Exists(target))
            ? "An item with that name already exists. Choose a different name." : null;
    }

    // F2 or Rename with several items selected opens the batch rename window.
    void RenameMany(string[] paths) => OpenBatchRename(paths);

    // Used by undo and redo, which run on the UI thread after their own refresh.
    async Task<bool> RenamePathAsync(string from, string to)
    {
        var moved = await Task.Run(() =>
        {
            if (!File.Exists(from) && !Directory.Exists(from)) return false;
            if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase) && (File.Exists(to) || Directory.Exists(to))) return false;
            if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to);
            return true;
        });
        if (moved) Remap(from, to);
        return moved;
    }

    static bool ValidName(string value) => value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && value != "." && value != ".." && value == value.TrimEnd('.', ' ');

    void Remap(string from, string to)
    {
        string MovedPath(string value) => value.Equals(from, StringComparison.OrdinalIgnoreCase) ? to :
            value.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? to + value[from.Length..] : value;
        for (var i = 0; i < prefs.Recent.Count; i++) prefs.Recent[i] = MovedPath(prefs.Recent[i]);
        for (var i = 0; i < prefs.Favorites.Count; i++) prefs.Favorites[i] = MovedPath(prefs.Favorites[i]);
        if (prefs.QuickAccessFolders is { } pins)
            for (var i = 0; i < pins.Count; i++) pins[i] = MovedPath(pins[i]);
        if (prefs.ExplorerFolderViews != null)
            prefs.ExplorerFolderViews = prefs.ExplorerFolderViews.Where(entry => entry?.Path != null)
                .Select(entry => entry with { Path = MovedPath(entry.Path) }).DistinctBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var map in new[] { prefs.Icons, prefs.Tags })
        {
            foreach (var (key, value) in map.ToArray())
            {
                var moved = MovedPath(key);
                if (string.Equals(moved, key, StringComparison.Ordinal)) continue;
                map.Remove(key);
                map[moved] = value;
            }
        }
        Save();
    }

    void Stage(string[] items, bool moving)
    {
        if (items.Length == 0) return;
        FileClipboard = (items, moving);
        try
        {
            var data = new DataObject();
            var list = new System.Collections.Specialized.StringCollection();
            list.AddRange(items);
            data.SetFileDropList(list);
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(moving ? 2 : 1)));
            Clipboard.SetDataObject(data, true);
        }
        catch (ExternalException) { }
        RenderContent(true);
        PlayFeedback(FeedbackCue.Copy);
        Notify($"{items.Length} item(s) ready to {(moving ? "move" : "copy")}. Open a folder and choose Paste.");
    }

    void BeginDrag(Border origin, string path, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) { dragItem = null; return; }
        if (dragItem != path) return;
        var point = e.GetPosition(root);
        if (Math.Abs(point.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        dragItem = null;
        if (origin.IsMouseCaptured) origin.ReleaseMouseCapture();
        var paths = selection.Contains(path) ? selection.ToArray() : [path];
        paths = paths.Where(item => !string.Equals(item, Path.GetPathRoot(item), StringComparison.OrdinalIgnoreCase)).ToArray();
        if (paths.Length > 0) DragDrop.DoDragDrop(origin, new DataObject(DataFormats.FileDrop, paths),
            DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
    }

    static DragDropEffects DropEffect(string[] sources, string destination, DragDropKeyStates keys, DragDropEffects allowed)
    {
        var shift = keys.HasFlag(DragDropKeyStates.ShiftKey);
        var control = keys.HasFlag(DragDropKeyStates.ControlKey);
        if (keys.HasFlag(DragDropKeyStates.AltKey) || shift && control)
            return allowed.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : DragDropEffects.None;
        DragDropEffects effect;
        if (shift) effect = DragDropEffects.Move;
        else if (control) effect = DragDropEffects.Copy;
        else
        {
            var root = Path.GetPathRoot(destination);
            effect = sources.All(source => string.Equals(Path.GetPathRoot(source), root, StringComparison.OrdinalIgnoreCase))
                ? DragDropEffects.Move : DragDropEffects.Copy;
        }
        if (allowed.HasFlag(effect)) return effect;
        if (shift || control) return DragDropEffects.None;
        return allowed.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : allowed.HasFlag(DragDropEffects.Move) ? DragDropEffects.Move :
            allowed.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : DragDropEffects.None;
    }

    void ConfigureDrop(UIElement target, Func<string?> getFolder)
    {
        target.AllowDrop = true;
        target.DragOver += (_, args) =>
        {
            if (getFolder() is { } folder && args.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            {
                args.Effects = DropEffect(paths, folder, args.KeyStates, args.AllowedEffects);
                args.Handled = true;
            }
        };
        target.Drop += (_, args) =>
        {
            if (getFolder() is not { } folder || args.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;
            args.Handled = true;
            var effect = DropEffect(paths, folder, args.KeyStates, args.AllowedEffects);
            args.Effects = effect;
            if (effect == DragDropEffects.None) return;
            if (effect == DragDropEffects.Link) CreateLinks(paths, folder);
            else Transfer(paths, folder, effect == DragDropEffects.Move);
        };
    }

    // Dragging files onto the Recycle Bin in the left panel recycles them, as in File Explorer.
    void ConfigureRecycleDrop(UIElement target)
    {
        target.AllowDrop = true;
        static bool CanRecycle(DragEventArgs args) => args.AllowedEffects.HasFlag(DragDropEffects.Move) &&
            (args.KeyStates & (DragDropKeyStates.AltKey | DragDropKeyStates.ControlKey)) == 0;
        target.DragOver += (_, args) =>
        {
            if (args.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 }) return;
            args.Effects = CanRecycle(args) ? DragDropEffects.Move : DragDropEffects.None;
            args.Handled = true;
        };
        target.Drop += (_, args) =>
        {
            if (args.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;
            args.Handled = true;
            if (CanRecycle(args)) Remove(paths, true);
        };
    }

    DispatcherTimer? tabHoverTimer;
    int tabHoverIndex = -1;

    // Hold files over a tab to open it, then drop them in its folder; dropping on the tab itself moves or copies them there.
    void ConfigureTabDrop(UIElement target, int index)
    {
        void Hover(object sender, DragEventArgs args)
        {
            if (index == currentTab || args.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 }) return;
            if (tabHoverIndex == index && tabHoverTimer?.IsEnabled == true) return;
            tabHoverTimer?.Stop();
            tabHoverIndex = index;
            tabHoverTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Normal, (timer, _) =>
            {
                ((DispatcherTimer)timer!).Stop();
                tabHoverIndex = -1;
                if (index < tabs.Count && index != currentTab) SwitchTab(index);
            }, Dispatcher);
            tabHoverTimer.Start();
        }
        target.DragEnter += Hover;
        target.DragOver += Hover;
        target.DragLeave += (_, _) =>
        {
            if (tabHoverIndex != index) return;
            tabHoverTimer?.Stop();
            tabHoverIndex = -1;
        };
        ConfigureDrop(target, () => index < tabs.Count && Directory.Exists(tabs[index].Location) ? tabs[index].Location : null);
    }

    void Paste(string target, Action? completed = null)
    {
        if (!Directory.Exists(target)) { PlayFeedback(FeedbackCue.Error); Notify("Open a destination folder first."); return; }
        var (sources, move) = FileClipboard;
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                var system = Clipboard.GetFileDropList().Cast<string>().ToArray();
                if (!system.SequenceEqual(sources, StringComparer.OrdinalIgnoreCase))
                {
                    sources = system;
                    var data = Clipboard.GetData("Preferred DropEffect");
                    var effect = data switch { MemoryStream stream => stream.ToArray(), byte[] bytes => bytes, _ => [] };
                    move = effect.Length >= 4 && (BitConverter.ToInt32(effect) & 2) != 0;
                }
            }
        }
        catch (ExternalException) { }
        if (sources.Length == 0) { PlayFeedback(FeedbackCue.Error); Notify("There are no files on the clipboard."); return; }
        Transfer(sources, target, move, clearClipboard: move, completed: completed);
    }

    // Ctrl+Z and Ctrl+Y: undo or redo the last file action in any Fylr window.
    async void UndoOrRedo(bool redo)
    {
        if (UndoHistory.Busy) return;
        Notify(redo ? "Redoing…" : "Undoing…");
        var (ran, succeeded, label) = await (redo ? UndoHistory.RedoAsync() : UndoHistory.UndoAsync());
        if (shuttingDown) return;
        if (!ran)
        {
            PlayFeedback(FeedbackCue.Error);
            Notify(redo ? "There is nothing to redo." : "There is nothing to undo.");
            return;
        }
        ApplyToBrowsers(window => window.Refresh());
        ScheduleIndexRefresh();
        PlayFeedback(succeeded ? FeedbackCue.Done : FeedbackCue.Error);
        Notify(succeeded ? (redo ? "Redid " : "Undid ") + label + "."
            : "Could not " + (redo ? "redo " : "undo ") + label + ". An item may have changed or moved.");
    }

    static string FolderKey(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    // Copy and move run in Windows' own file-operation engine, so conflicts show the standard
    // Replace / Skip / Keep both prompt and progress, exactly as in File Explorer.
    void Transfer(string[] sources, string destination, bool move, bool clearClipboard = false, Action? completed = null)
    {
        var target = FolderKey(destination);
        if (move && sources.All(source => string.Equals(Path.GetDirectoryName(FolderKey(source)), target, StringComparison.OrdinalIgnoreCase)))
        {
            Notify("Those items are already in this folder.");
            return;
        }
        var finished = new List<TransferredItem>();
        RunFileActionAsync(move ? "Move complete." : "Copy complete.", async () =>
        {
            var requests = new List<TransferRequest>();
            foreach (var raw in sources)
            {
                var source = FolderKey(raw);
                var name = Path.GetFileName(source);
                if (name.Length == 0) throw new IOException("A drive cannot be copied as a folder.");
                var sameFolder = string.Equals(Path.GetDirectoryName(source), target, StringComparison.OrdinalIgnoreCase);
                // Pasting a copy into its own folder makes "name - Copy", as Explorer does, without asking.
                requests.Add(new TransferRequest(source, sameFolder && !move ? ShellFileOperations.CopyName(destination, name, Directory.Exists(source)) : null));
            }
            var outcome = await TransferInWindow(requests, destination, move ? TransferKind.Move : TransferKind.Copy);
            finished.AddRange(outcome.Items);
            if (move) foreach (var item in outcome.Items) Remap(item.Source, item.Target);
            if (outcome.Aborted) throw new OperationCanceledException(move ? "Move canceled." : "Copy canceled.");
            if (!outcome.Completed) throw new IOException("Fylr could not " + (move ? "move" : "copy") + " every item.");
            if (clearClipboard)
            {
                if (FileClipboard.Paths.SequenceEqual(sources, StringComparer.OrdinalIgnoreCase)) FileClipboard = ([], false);
                try
                {
                    if (Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList().Cast<string>().SequenceEqual(sources, StringComparer.OrdinalIgnoreCase))
                        Clipboard.Clear();
                }
                catch (ExternalException) { }
            }
        }, FeedbackCue.Paste, () =>
        {
            // Partial results count too: whatever finished before an error or a cancel can be undone.
            RecordTransfer(finished, destination, move);
            Reveal(finished.Select(item => item.Target));
            completed?.Invoke();
        });
    }

    void RecordTransfer(IReadOnlyList<TransferredItem> items, string destination, bool move)
    {
        if (items.Count == 0) return;
        var label = (move ? "move" : "copy") + (items.Count == 1 ? "" : " of " + items.Count + " items");
        var repeat = items.Select(item => new TransferRequest(item.Source,
            string.Equals(Path.GetFileName(item.Source), Path.GetFileName(item.Target), StringComparison.OrdinalIgnoreCase) ? null : Path.GetFileName(item.Target))).ToList();
        if (move)
        {
            UndoHistory.Record(label,
                // Put each item back in its original folder under its original name.
                async () =>
                {
                    var allMoved = true;
                    foreach (var group in items.GroupBy(item => Path.GetDirectoryName(item.Source)!, StringComparer.OrdinalIgnoreCase))
                    {
                        var back = group.Select(item => new TransferRequest(item.Target, Path.GetFileName(item.Source))).ToList();
                        var outcome = await TransferInWindow(back, group.Key, TransferKind.Move);
                        foreach (var item in outcome.Items) Remap(item.Source, item.Target);
                        allMoved &= outcome.Completed;
                    }
                    return allMoved;
                },
                async () =>
                {
                    var outcome = await TransferInWindow(repeat, destination, TransferKind.Move);
                    foreach (var item in outcome.Items) Remap(item.Source, item.Target);
                    return outcome.Completed;
                });
            return;
        }
        // Undoing a copy recycles the copies it made. A copy that replaced an existing file is left alone,
        // because the original it overwrote cannot be brought back.
        var copies = items.Where(item => !item.Replaced).Select(item => item.Target).ToList();
        if (copies.Count == 0) return;
        UndoHistory.Record(label, () => RecyclePathsAsync(copies),
            async () => (await TransferInWindow(repeat, destination, TransferKind.Copy)).Completed);
    }

    IntPtr ShellOwner() => new WindowInteropHelper(BrowserOwner).Handle;

    async Task<bool> RecyclePathsAsync(IReadOnlyList<string> paths)
    {
        var existing = paths.Where(path => File.Exists(path) || Directory.Exists(path)).ToList();
        if (existing.Count == 0) return false;
        return (await RecycleInWindow(existing)).Completed;
    }

    static string UniqueTarget(string destination, string name, bool folder)
    {
        var result = Path.Combine(destination, name);
        var stem = folder ? name : Path.GetFileNameWithoutExtension(name);
        var extension = folder ? "" : Path.GetExtension(name);
        for (var index = 2; File.Exists(result) || Directory.Exists(result); index++)
            result = Path.Combine(destination, $"{stem} ({index}){extension}");
        return result;
    }

    static void DeleteItem(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, true);
        else File.Delete(path);
    }

    void Remove(string[] paths, bool recycle, Action? completed = null)
    {
        paths = paths.Where(p => !string.Equals(Path.GetPathRoot(p), p, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (paths.Length == 0) return;
        var phrase = paths.Length == 1 ? $"“{LabelFor(paths[0])}”" : $"{paths.Length} items";
        if (!recycle && !ConfirmAction("Delete permanently", $"Delete {phrase} permanently?",
            "Permanent deletion bypasses the Recycle Bin.", "Delete", "\uEA39", destructive: true, primaryIsDefault: true)) return;
        var recycled = new List<RecycledItem>();
        // Removable and network drives have no Recycle Bin; File Explorer offers to delete permanently instead.
        if (recycle && paths.Any(p => { try { return new DriveInfo(Path.GetPathRoot(p)!).DriveType != DriveType.Fixed; } catch (ArgumentException) { return true; } }))
        {
            if (!ConfirmAction("Delete permanently", $"{phrase} can’t be moved to the Recycle Bin.",
                "It is on a drive without a Recycle Bin, so deleting it is permanent.", "Delete", "", destructive: true, primaryIsDefault: true)) return;
            recycle = false;
        }
        RunFileActionAsync(recycle ? "Moved to Trash." : "Deleted permanently.", async () =>
        {
            if (recycle)
            {
                var outcome = await RecycleInWindow(paths);
                recycled.AddRange(outcome.Items);
                if (outcome.Aborted) throw new OperationCanceledException("Delete canceled.");
                if (!outcome.Completed) throw new IOException("Windows could not move the selected items to Trash.");
            }
            else
            {
                var outcome = await DeleteInWindow(paths);
                if (outcome.Aborted) throw new OperationCanceledException("Delete canceled.");
                if (!outcome.Completed) throw new IOException("Fylr could not delete every selected item.");
            }
        }, recycle ? FeedbackCue.Trash : FeedbackCue.Delete, () =>
        {
            // Permanent deletion cannot be undone, as in File Explorer.
            if (recycled.Count > 0)
                UndoHistory.Record(recycled.Count == 1 ? "delete" : "delete of " + recycled.Count + " items",
                    async () => await ShellFileOperations.RestoreAsync(recycled.Select(item => item.RecycledPath).ToList()),
                    async () => (await RecycleInWindow(recycled.Select(item => item.Original).Where(path => File.Exists(path) || Directory.Exists(path)).ToList())).Completed);
            completed?.Invoke();
        });
    }

    void CreateLink(string path)
    {
        var targetFolder = PickFolder("Choose where to save the shortcut", Directory.Exists(Location) ? Location : Path.GetDirectoryName(path));
        if (targetFolder == null) return;
        CreateLinks([path], targetFolder);
    }

    void CreateLinks(string[] paths, string folder)
    {
        var created = new List<string>();
        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
            foreach (var path in paths)
            {
                var target = UniqueTarget(folder, LabelFor(path) + " - Shortcut.lnk", false);
                object? shortcut = null;
                try
                {
                    shortcut = ((dynamic)shell!).CreateShortcut(target);
                    ((dynamic)shortcut).TargetPath = path;
                    ((dynamic)shortcut).Save();
                    created.Add(target);
                }
                finally { Release(shortcut); }
            }
            Notify(created.Count == 1 ? "Shortcut created." : $"{created.Count:N0} shortcuts created.");
        }
        catch (Exception error) when (error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { Notify(error.Message); }
        finally
        {
            Release(shell);
            if (created.Count > 0)
            {
                Refresh();
                if (string.Equals(Path.TrimEndingDirectorySeparator(folder), Path.TrimEndingDirectorySeparator(Location), StringComparison.OrdinalIgnoreCase))
                    Reveal(created, folder);
            }
        }
    }

    string? PickFolder(string title, string? start) => ChoosePath(title, start);

    static bool IsTar(string path) => path.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);

    // Shows the folder that now holds a new item (an extracted folder, a new archive) and selects it.
    void RevealResult(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return;
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        if (parent == null) return;
        if (!string.Equals(Path.TrimEndingDirectorySeparator(Location), parent, StringComparison.OrdinalIgnoreCase)) Navigate(parent);
        Reveal([path]);
    }

    void Extract(string path)
    {
        var target = PickFolder("Choose where to extract the archive", Path.GetDirectoryName(path));
        if (target == null) return;
        var fileName = Path.GetFileNameWithoutExtension(path);
        if (path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)) fileName = Path.GetFileNameWithoutExtension(fileName);
        target = UniqueTarget(target, fileName, true);
        RunFileAction("Archive extracted.", () =>
        {
            Directory.CreateDirectory(target);
            if (IsZip(path)) ZipFile.ExtractToDirectory(path, target, false);
            else if (IsSystemTarArchive(path)) RunSystemTar(["-xf", path, "-C", target]);
            else
            {
                using var file = File.OpenRead(path);
                if (path.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) System.Formats.Tar.TarFile.ExtractToDirectory(file, target, false);
                else
                {
                    using var gzip = new GZipStream(file, CompressionMode.Decompress);
                    System.Formats.Tar.TarFile.ExtractToDirectory(gzip, target, false);
                }
            }
        }, FeedbackCue.Done, () => RevealResult(target));
    }

    void Compress(string path)
    {
        var targetFolder = PickFolder("Choose where to save the ZIP", Path.GetDirectoryName(path));
        if (targetFolder == null) return;
        var target = UniqueTarget(targetFolder, LabelFor(path) + ".zip", false);
        if (Directory.Exists(path) && target.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            Notify("Save the archive outside the selected folder.");
            return;
        }
        RunFileAction("ZIP archive created.", () =>
        {
            var pending = Path.Combine(targetFolder, ".fylr-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (Directory.Exists(path)) CompressFolder(path, pending, Path.GetFileName(path));
                else
                {
                    using var zip = ZipFile.Open(pending, ZipArchiveMode.Create);
                    zip.CreateEntryFromFile(path, Path.GetFileName(path));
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

    static void CompressFolder(string path, string archive, string name)
    {
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Create);
        AddFolderToZip(zip, path, name);
    }

    static void AddFolderToZip(ZipArchive zip, string path, string name)
    {
        var folders = new Stack<(string source, string entryName)>();
        folders.Push((path, name));
        while (folders.TryPop(out var folder))
        {
            zip.CreateEntry(folder.entryName + "/");
            foreach (var item in new DirectoryInfo(folder.source).EnumerateFileSystemInfos())
            {
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var entryName = folder.entryName + "/" + item.Name;
                if (item is DirectoryInfo directory) folders.Push((directory.FullName, entryName));
                else zip.CreateEntryFromFile(item.FullName, entryName, CompressionLevel.Fastest);
            }
        }
    }

    void NewMenu(FrameworkElement anchor)
    {
        if (!Directory.Exists(Location)) return;
        var path = Location;
        var menu = AcrylicMenu();
        menu.PlacementTarget = anchor;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        FillNewMenu(menu, path);
        menu.IsOpen = true;
    }

    void CreateItem(string parent, bool folder)
    {
        var name = Prompt(folder ? "New folder" : "New text document", "Enter a name.", folder ? "New folder" : "New document.txt", "Create",
            folder ? "\uE8F4" : "\uE7C3", typed =>
            {
                var value = typed.Trim();
                if (value.Length == 0) return "Enter a name.";
                if (!ValidName(value)) return InvalidNameMessage;
                if (!folder && !Path.HasExtension(value)) value += ".txt";
                var target = Path.Combine(parent, value);
                return File.Exists(target) || Directory.Exists(target) ? "An item with that name already exists. Choose a different name." : null;
            });
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (!ValidName(name)) { Notify("Enter a valid file or folder name."); return; }
        if (!folder && !Path.HasExtension(name)) name += ".txt";
        var path = Path.Combine(parent, name);
        var created = false;
        void Create()
        {
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException("An item with that name already exists.");
            if (folder) Directory.CreateDirectory(path);
            else File.Open(path, FileMode.CreateNew).Dispose();
        }
        RunFileAction("Created " + name, () => { Create(); created = true; }, completed: () =>
        {
            if (!created) return;
            // Undo recycles the new item, so nothing the user typed into it can be lost; redo makes it again.
            UndoHistory.Record(folder ? "new folder" : "new file", () => RecyclePathsAsync([path]),
                () => Task.Run(() => { try { Create(); return true; } catch (IOException) { return false; } }));
            Reveal([path]);
        });
    }

    static string? AddressCommandExecutable(string value) => value.Trim().Trim('"').ToLowerInvariant() switch
    {
        "cmd" or "cmd.exe" => "cmd.exe",
        "powershell" or "powershell.exe" => "powershell.exe",
        "pwsh" or "pwsh.exe" => "pwsh.exe",
        "wt" or "wt.exe" or "terminal" => "wt.exe",
        _ => null
    };

    bool TryOpenAddressCommand(string value)
    {
        var executable = AddressCommandExecutable(value);
        if (executable == null) return false;
        var workingDirectory = Directory.Exists(Location)
            ? Path.GetFullPath(Location)
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            Process.Start(new ProcessStartInfo(executable)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = true
            });
            PlayFeedback(FeedbackCue.Open);
            Notify($"Opened {executable} in {workingDirectory}.");
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            PlayFeedback(FeedbackCue.Error);
            Notify($"Could not launch {executable}: {error.Message}");
        }
        return true;
    }

    void OpenTerminal(string path)
    {
        try { Process.Start(new ProcessStartInfo("cmd.exe") { WorkingDirectory = path, UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception error) { Notify(error.Message); }
    }

    void CopyText(string value)
    {
        try { Clipboard.SetText(value); PlayFeedback(FeedbackCue.Copy); Notify("Copied to the clipboard."); }
        catch (Exception error) when (error is ExternalException or UnauthorizedAccessException)
        { Notify("Windows could not access the clipboard."); }
    }

    void QuickView(string path) => ShowQuickView(path);

    async void ShowQuickView(string path, bool zipActivation = false)
    {
        if (ProtectedFiles.IsLocked(path))
        {
            UnlockItemInPlace(path);
            return;
        }
        var item = ReadItem(path);
        if (item == null) return;
        var page = new StackPanel { Margin = new Thickness(20) };
        page.Children.Add(Text(item.Name, 26, Ink, FontWeights.SemiBold));
        var line = Text(item.Kind + (item.Folder ? "" : " · " + SizeText(item.Bytes)), 12, Violet);
        line.Margin = new Thickness(0, 8, 0, 12);
        page.Children.Add(line);
        var dialog = Dialog(zipActivation ? $"ZIP archive · {item.Name}" : $"Quick view · {item.Name}", page, 760, 580,
            new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        if (IsVideo(path) || Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".wav" or ".wma" or ".m4a")
        {
            page.Children.Add(CreateMediaPreview(path, IsVideo(path)));
            page.Children.Add(Capsule("\uE768", "Play in selected player", () => PlayInMediaPlayer(path)));
        }
        else
        {
            var image = IsImage(path) ? await Task.Run(() => Bitmap(path, 1280)) : await GetThumb(item);
            var (text, truncated) = await Task.Run(() => ReadQuickView(item));
            if (image != null) page.Children.Add(new Image { Source = image, Height = 370, Stretch = Stretch.Uniform });
            if (text.Length > 0)
            {
                var contents = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono"), MinHeight = 120, MaxHeight = 365, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                page.Children.Add(contents);
            }
            if (truncated) page.Children.Add(Text(zipActivation ? "Showing the first 500 entries." : "Open the item to see the rest.", 12, Muted));
            if (image == null && text.Length == 0)
                page.Children.Add(Text(zipActivation ? "This ZIP archive is empty." : "Open with your default Windows app to view this file.", 13, Muted));
        }
        var open = zipActivation
            ? Capsule("\uE8B7", "Extract…", () => { dialog.Close(); Extract(path); })
            : Capsule("\uE8E5", "Open", () => { dialog.Close(); OpenPath(path); });
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Margin = new Thickness(0, 12, 0, 0);
        page.Children.Add(open);
        dialog.Show();
    }

    static (string contents, bool truncated) ReadQuickView(FileEntry entry)
    {
        try
        {
            if (IsText(entry.Path))
            {
                using var reader = new StreamReader(entry.Path);
                var chars = new char[256 * 1024];
                var length = reader.ReadBlock(chars, 0, chars.Length);
                return (new string(chars, 0, length), !reader.EndOfStream);
            }
            if (entry.Folder)
            {
                var entries = Directory.EnumerateFileSystemEntries(entry.Path).Take(501).ToArray();
                return (string.Join("\n", entries.Take(500).Select(Path.GetFileName)), entries.Length > 500);
            }
            if (IsZip(entry.Path))
            {
                using var zip = ZipFile.OpenRead(entry.Path);
                return (string.Join("\n", zip.Entries.Take(500).Select(x => x.FullName)), zip.Entries.Count > 500);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return (error.Message, false); }
        return ("", false);
    }

    void Print(string path)
    {
        if (IsText(path) || IsImage(path))
        {
            var printer = new PrintDialog();
            if (printer.ShowDialog() != true) return;
            if (IsImage(path) && Bitmap(path, 2000) is { } bitmap)
            {
                var image = new Image { Source = bitmap, Stretch = Stretch.Uniform };
                var printSize = new Size(printer.PrintableAreaWidth, printer.PrintableAreaHeight);
                image.Measure(printSize);
                image.Arrange(new Rect(printSize));
                printer.PrintVisual(image, LabelFor(path));
                return;
            }
            if (IsText(path))
            {
                try
                {
                    var document = new System.Windows.Documents.FlowDocument(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(File.ReadAllText(path))))
                    {
                        FontFamily = FontFamily, FontSize = 12, Foreground = Brushes.Black, PagePadding = new Thickness(36),
                        PageWidth = printer.PrintableAreaWidth, PageHeight = printer.PrintableAreaHeight
                    };
                    printer.PrintDocument(((System.Windows.Documents.IDocumentPaginatorSource)document).DocumentPaginator, LabelFor(path));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Notify(error.Message); }
                return;
            }
        }
        ShellExecute(path, "print");
    }

    void RunFileAction(string done, Action action, FeedbackCue cue = FeedbackCue.Done, Action? completed = null) =>
        RunFileActionAsync(done, () => Task.Run(action), cue, completed);

    async void RunFileActionAsync(string done, Func<Task> action, FeedbackCue cue = FeedbackCue.Done, Action? completed = null)
    {
        Notify("Working…");
        var operations = browserSession?.FileActions ?? fileActions;
        browserSession?.BeginFileAction();
        await operations.WaitAsync();
        try
        {
            await action();
            await Dispatcher.InvokeAsync(() =>
            {
                if (!shuttingDown || browserSession?.IndexHost != null) ScheduleIndexRefresh();
                if (shuttingDown) return;
                Refresh(false);
                completed?.Invoke();
                PlayFeedback(cue);
                Notify(done);
            });
        }
        catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException))
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (shuttingDown) return;
                Refresh(false);
                completed?.Invoke();
                PlayFeedback(FeedbackCue.Error);
                Notify(error.Message);
            });
        }
        finally
        {
            operations.Release();
            if (browserSession != null) browserSession.FinishFileAction();
            else TryInstallUpdateInBackground();
        }
    }

    readonly System.Threading.SemaphoreSlim fileActions = new(1);
    (string[] Paths, bool Move) localFileClipboard = ([], false);
    (string[] Paths, bool Move) FileClipboard
    {
        get => browserSession?.Clipboard ?? localFileClipboard;
        set
        {
            if (browserSession == null) localFileClipboard = value;
            else browserSession.Clipboard = value;
        }
    }

    void HandleKeyboard(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        var ctrl = modifiers.HasFlag(ModifierKeys.Control);
        var shift = modifiers.HasFlag(ModifierKeys.Shift);
        var alt = modifiers.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // Tabs and shared chrome belong to the visible window, even with keyboard focus in an embedded pane.
        var pane = ActiveSplitBrowser;
        if (ctrl && shift && key == Key.Escape) OpenTaskManager();
        else if (key != Key.F11 && windowsLocationContent.Content is FrameworkElement { Tag: TaskManagerPage taskManager } &&
            Location == AppletLocation("Fylr.TaskManager"))
        {
            e.Handled = taskManager.HandleWindowKey(key, modifiers);
            return;
        }
        else if (ctrl && !alt && !shift && key == Key.T) NewTab(PreferredExplorerLanding);
        else if (ctrl && !alt && !shift && key == Key.N) OpenBrowserWindow(pane.Location == Search ? pane.tabs[pane.currentTab].SearchFrom : pane.Location);
        else if (ctrl && !alt && !shift && key == Key.W) CloseTab(currentTab);
        else if (ctrl && !alt && key == Key.Tab) SwitchTab((currentTab + (shift ? tabs.Count - 1 : 1)) % tabs.Count);
        else if (ctrl && !alt && !shift && key is >= Key.D1 and <= Key.D9)
        {
            var index = key - Key.D1;
            if (index < tabs.Count && index != currentTab) SwitchTab(index);
        }
        else if ((ctrl && !shift && !alt && key is Key.K or Key.F or Key.E) || (modifiers == ModifierKeys.None && key == Key.F3))
        {
            if (!search.IsVisible) return;
            search.Focus();
            search.SelectAll();
        }
        else if (key == Key.F6 && (modifiers == ModifierKeys.None || modifiers == ModifierKeys.Shift))
        {
            e.Handled = CycleExplorerFocus(shift);
            return;
        }
        else if (key == Key.F11 && modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat) e.Handled = ToggleExplorerFullScreen();
            return;
        }
        else if (alt && !ctrl && key == Key.P && pane.CanShowExplorerPane) pane.ToggleExplorerPane(details: shift);
        else if (ctrl && shift && !alt && key == Key.E && !ToolWindowActive)
        {
            e.Handled = RevealExplorerLocation(pane.Location);
            return;
        }
        else
        {
            var focusedPane = splitTree == null ? this : SplitLeaves(splitTree).Select(node => node.Browser!)
                .FirstOrDefault(browser => browser.splitFocusScope?.IsKeyboardFocusWithin == true) ?? pane;
            e.Handled = focusedPane.HandleExplorerFileKey(key, modifiers);
            return;
        }
        e.Handled = true;
    }

    bool HandleExplorerFileKey(Key key, ModifierKeys modifiers)
    {
        var ctrl = modifiers.HasFlag(ModifierKeys.Control);
        var shift = modifiers.HasFlag(ModifierKeys.Shift);
        var alt = modifiers.HasFlag(ModifierKeys.Alt);
        if (ctrl && !alt && key == Key.L || alt && !ctrl && key == Key.D)
        {
            if (splitPath is { IsVisible: true } localPath) { localPath.Focus(); localPath.SelectAll(); }
            else if (addressHost?.IsVisible == true) BeginAddressEdit(selectAll: true);
            else return false;
            return true;
        }
        if (key == Key.F4 && modifiers == ModifierKeys.None) return ShowKeyboardAddressHistory();
        if (modifiers == ModifierKeys.None && NavigateAddressHistory(key)) return true;
        if (key == Key.Escape && splitPath is { IsKeyboardFocusWithin: true } editingSplitPath)
        {
            editingSplitPath.Text = Location.StartsWith('@') ? LabelFor(Location) : Location;
            FocusExplorerListing();
            return true;
        }
        if (contentsPane?.IsKeyboardFocusWithin == true && key != Key.F5 && !(alt && key is Key.Left or Key.Right or Key.Up))
            return contentsPane.HandleKey(key, modifiers);
        if (key == Key.A && modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBoxBase && SelectAllRecycleBinItems())
            return true;
        if (!alt && Keyboard.FocusedElement is not TextBox && HandleFileSelectionKey(key, modifiers)) return true;
        if (alt && key == Key.Left) History(false);
        else if (alt && key == Key.Right) History(true);
        else if (alt && key == Key.Up) GoUp();
        else if (key == Key.F5) Refresh();
        else if (key == Key.Escape && address.IsKeyboardFocusWithin) FocusExplorerListing();
        else if (key == Key.Escape && (splitOwner ?? this).search is { IsKeyboardFocusWithin: true, Text.Length: > 0 } focusedSearch)
            focusedSearch.Clear();
        else if (Keyboard.FocusedElement is TextBox) return false;
        else if (modifiers == ModifierKeys.Control && key == Key.R) Refresh();
        else if (modifiers == ModifierKeys.None && key is Key.Space or Key.Enter && Keyboard.FocusedElement is Button) return false;
        else if (key == Key.Escape && (splitOwner ?? this).search.Text.Length > 0) (splitOwner ?? this).search.Clear();
        else if (key == Key.Escape && selection.Count > 0) ClearFileSelection();
        else if (ctrl && key == Key.Z && !shift) UndoOrRedo(redo: false);
        else if (ctrl && (key == Key.Y || (shift && key == Key.Z))) UndoOrRedo(redo: true);
        else if (ctrl && shift && key >= Key.D1 && key <= Key.D8) SetBrowserView(Views[key - Key.D1]);
        else if (ctrl && !alt && !shift && key == Key.Add) return FitDetailsColumns();
        else if (key == Key.Apps && modifiers == ModifierKeys.None || key == Key.F10 && modifiers == ModifierKeys.Shift)
            return ShowKeyboardFileMenu();
        else if (ctrl && key == Key.A) SelectAllFiles();
        else if (ctrl && shift && key == Key.C && selection.Count > 0) CopyText(string.Join(Environment.NewLine, selection.Select(path => "\"" + path + "\"")));
        else if ((ctrl && key is Key.C or Key.X) || (ctrl && key == Key.Insert)) Stage(selection.ToArray(), key == Key.X);
        else if ((ctrl && key == Key.V) || (shift && key == Key.Insert)) Paste(Location);
        else if (alt && key == Key.Enter && selection.Count > 0) ShowItemProperties(selection.First());
        else if (alt && key == Key.Enter && Directory.Exists(Location)) ShowItemProperties(Location);
        else if (modifiers == ModifierKeys.Control && key == Key.D && selection.Count > 0) Remove(selection.ToArray(), true);
        else if (key == Key.Back && Keyboard.Modifiers == ModifierKeys.None) History(false);
        else if (ctrl && shift && key == Key.N && Directory.Exists(Location)) CreateItem(Location, true);
        else if (key == Key.F2 && selection.Count == 1) Rename(selection.First());
        else if (key == Key.F2 && selection.Count > 1) RenameMany(selection.ToArray());
        else if (key == Key.Delete && (modifiers is ModifierKeys.None or ModifierKeys.Shift) && selection.Count > 0) Remove(selection.ToArray(), !shift);
        else if (key == Key.Space && selection.Count == 1) QuickView(selection.First());
        else if (key == Key.Enter && selection.Count == 1) OpenPath(selection.First());
        else if (key == Key.Enter && modifiers == ModifierKeys.None && selection.Count > 1) OpenSelectedItems();
        else return false;
        return true;
    }
}
