using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Fylr
{
    internal static class ControlPanelStartShortcut
    {
        const string AllControlPanelItems = "::{21EC2020-3AEA-1069-A2DD-08002B30309D}";
        const string ControlPanelCategories = "::{26EE0668-A00A-44D7-9371-BEB064C98683}";
        const string DefaultControlPanel = "::{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}";
        const string ExplorerHome = "::{52205FD8-5DFB-447D-801A-D0B52F2E83E1}";
        const string BrowseArguments = "--show --this-pc";
        const string BrowserDescription = "Fylr file browser shortcut";
        const string RecycleBinArguments = "--shell-folder \"shell:RecycleBinFolder\"";
        const string RecycleBinDescription = "Recycle Bin in Fylr";
        const string RecycleBinClassId = "{645FF040-5081-101B-9F08-00AA002F954E}";
        const string RecycleBinBackupKey = @"Software\Fylr\DesktopRecycleBin";
        const string RecycleBinOpenPath = @"CLSID\{645FF040-5081-101B-9F08-00AA002F954E}\shell\open";
        const string RecycleBinOpenCommandPath = RecycleBinOpenPath + @"\command";
        const string RecycleBinOpenStatePath = @"Software\Fylr\DesktopRecycleBinOpen";
        const string RecycleBinOpenStateLauncher = "Launcher";
        const string RecycleBinOpenDelegateExecute = "DelegateExecute";
        const int ShellAssociationsChanged = 0x08000000;
        const uint ShellItemIdList = 0;
        static readonly string[] RecycleBinIconBranches = new string[]
        {
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel",
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\ClassicStartMenu"
        };
        const ushort BrowserHotkey = 0x0645; // Ctrl+Alt+E.
        const uint DesktopAbsoluteParsing = 0x80028000;
        const uint CreateItem = 0x00000002;
        const uint DeleteItem = 0x00000004;
        const uint UpdateItem = 0x00002000;
        const uint UnicodePath = 0x0005;
        const uint UpdateDirectory = 0x00001000;
        const int MaximumLinkBytes = 1024 * 1024;
        static readonly Guid ShellLinkClass = new Guid("00021401-0000-0000-C000-000000000046");
        enum Entry { ControlPanel, FileExplorer }

        internal static bool IsAvailable(string launcher, string dataDirectory)
        {
            return IsAvailable(launcher, WindowsShortcut(Entry.ControlPanel), BackupPath(dataDirectory, Entry.ControlPanel));
        }

        internal static bool IsEnabled(string launcher, string dataDirectory)
        {
            return IsEnabled(launcher, WindowsShortcut(Entry.ControlPanel), BackupPath(dataDirectory, Entry.ControlPanel));
        }

        internal static void SetEnabled(string launcher, string dataDirectory, bool enabled)
        {
            SetBuiltIn(launcher, dataDirectory, enabled, Entry.ControlPanel);
        }

        internal static bool IsExplorerAvailable(string launcher, string dataDirectory)
        {
            return IsExplorerAvailableAt(launcher, WindowsShortcut(Entry.FileExplorer), BackupPath(dataDirectory, Entry.FileExplorer));
        }

        internal static bool IsExplorerEnabled(string launcher, string dataDirectory)
        {
            return IsExplorerEnabledAt(launcher, WindowsShortcut(Entry.FileExplorer));
        }

        internal static void SetExplorerEnabled(string launcher, string dataDirectory, bool enabled)
        {
            SetBuiltIn(launcher, dataDirectory, enabled, Entry.FileExplorer);
        }

        // Explicit paths also allow verification without touching the user's Start menu.
        internal static bool IsExplorerAvailableAt(string launcher, string shortcut, string backup)
        {
            return IsAvailable(launcher, shortcut, backup, Entry.FileExplorer);
        }

        internal static bool IsExplorerEnabledAt(string launcher, string shortcut)
        {
            return TryInspect(() => IsPlainFile(shortcut) && IsOwned(shortcut, launcher, Entry.FileExplorer));
        }

        internal static void SetExplorerEnabledAt(string launcher, string shortcut, string backup, bool enabled)
        {
            SetEnabled(launcher, shortcut, backup, enabled, Entry.FileExplorer);
        }

        internal static bool HasBrowserHotkey(string launcher)
        {
            return HasBrowserHotkeyAt(launcher, BrowserShortcut());
        }

        internal static bool IsBrowserHotkeyAvailable(string launcher)
        {
            var shortcut = BrowserShortcut();
            return TryInspect(() => !string.IsNullOrEmpty(shortcut) && Directory.Exists(ParentDirectory(shortcut)) &&
                (!File.Exists(shortcut) || HasBrowserHotkeyAt(launcher, shortcut)));
        }

        internal static bool HasBrowserHotkeyAt(string launcher, string shortcut)
        {
            return TryInspect(() => IsPlainFile(shortcut) && OwnsBrowserShortcut(shortcut, launcher));
        }

        internal static void SetBrowserHotkey(string launcher, bool enabled)
        {
            SetBrowserHotkeyAt(launcher, BrowserShortcut(), enabled);
        }

        internal static void SetBrowserHotkeyAt(string launcher, string shortcut, bool enabled)
        {
            ChangeShortcuts(() =>
            {
                if (string.IsNullOrEmpty(shortcut))
                {
                    if (enabled) throw new IOException("Windows could not find your Start menu.");
                    return;
                }
                if (!enabled)
                {
                    if (HasBrowserHotkeyAt(launcher, shortcut))
                    {
                        File.Delete(shortcut);
                        SHChangeNotify(DeleteItem, UnicodePath, shortcut, IntPtr.Zero);
                    }
                    return;
                }
                if (!File.Exists(launcher)) throw new IOException("Windows could not find the installed Fylr launcher.");
                if (File.Exists(shortcut))
                {
                    if (!IsPlainFile(shortcut) || !OwnsBrowserShortcut(shortcut, launcher))
                        throw new IOException("A different shortcut named Fylr File Browser already exists in Start.");
                    return;
                }

                var pending = NewNearbyPath(shortcut);
                try
                {
                    EditLink(pending, launcher, BrowseArguments, BrowserDescription, true, BrowserHotkey);
                    if (!OwnsBrowserShortcut(pending, launcher)) throw new IOException("Windows could not create the Fylr keyboard shortcut.");
                    File.Move(pending, shortcut);
                    SHChangeNotify(CreateItem, UnicodePath, shortcut, IntPtr.Zero);
                }
                finally { TryDelete(pending); }
            });
        }

        internal static bool IsDesktopRecycleBinAvailable(string launcher)
        {
            var shortcut = DesktopRecycleBinShortcut();
            return TryInspect(() => !string.IsNullOrEmpty(shortcut) && Directory.Exists(ParentDirectory(shortcut)) &&
                File.Exists(launcher) && (!File.Exists(shortcut) || (IsPlainFile(shortcut) && OwnsRecycleBinShortcut(shortcut, launcher))));
        }

        internal static bool IsDesktopRecycleBinEnabled(string launcher)
        {
            var shortcut = DesktopRecycleBinShortcut();
            return TryInspect(() => IsPlainFile(shortcut) && OwnsRecycleBinShortcut(shortcut, launcher) &&
                RecycleBinIconBranches.All(IsRecycleBinIconHidden));
        }

        internal static void SetDesktopRecycleBin(string launcher, string dataDirectory, bool enabled)
        {
            var shortcut = DesktopRecycleBinShortcut();
            if (string.IsNullOrEmpty(shortcut)) throw new IOException("Windows could not find the Desktop folder.");
            ChangeShortcuts(() =>
            {
                if (enabled)
                {
                    if (!File.Exists(launcher)) throw new IOException("Windows could not find the installed Fylr launcher.");
                    if (File.Exists(shortcut) && (!IsPlainFile(shortcut) || !OwnsRecycleBinShortcut(shortcut, launcher)))
                        throw new IOException("A different Recycle Bin shortcut already exists on the Desktop. It was left untouched.");
                    EnsureRecycleBinBackup(launcher, dataDirectory);
                    if (!File.Exists(shortcut))
                    {
                        var pending = NewNearbyPath(shortcut);
                        try
                        {
                            EditLink(pending, launcher, RecycleBinArguments, RecycleBinDescription, true, null);
                            if (!OwnsRecycleBinShortcut(pending, launcher))
                                throw new IOException("Windows could not create the Fylr Recycle Bin shortcut.");
                            File.Move(pending, shortcut);
                            SHChangeNotify(CreateItem, UnicodePath, shortcut, IntPtr.Zero);
                        }
                        finally { TryDelete(pending); }
                    }
                    foreach (var branch in RecycleBinIconBranches)
                    {
                        using (var key = Registry.CurrentUser.CreateSubKey(branch))
                        {
                            if (key == null) throw new IOException("Windows could not hide its Desktop Recycle Bin icon.");
                            key.SetValue(RecycleBinClassId, 1, RegistryValueKind.DWord);
                        }
                    }
                    SHChangeNotify(UpdateItem, UnicodePath, shortcut, IntPtr.Zero);
                    RefreshDesktop();
                }
                else
                {
                    if (IsPlainFile(shortcut) && OwnsRecycleBinShortcut(shortcut, launcher))
                    {
                        File.Delete(shortcut);
                        SHChangeNotify(DeleteItem, UnicodePath, shortcut, IntPtr.Zero);
                    }
                    RestoreRecycleBinIcons(launcher, dataDirectory);
                    RefreshDesktop();
                }
            });
        }

        internal static void SetDesktopRecycleBinOpenInFylr(string launcher, bool enabled)
        {
            ChangeShortcuts(() =>
            {
                using (var classes = enabled
                    ? Registry.CurrentUser.CreateSubKey(@"Software\Classes")
                    : Registry.CurrentUser.OpenSubKey(@"Software\Classes", true))
                {
                    if (classes != null)
                    {
                        if (enabled) RedirectRecycleBinOpen(classes, launcher);
                        else RestoreRecycleBinOpen(classes, launcher);
                    }
                    else if (enabled) throw new IOException("Windows could not open the current user's shell registrations.");
                }
                SHChangeNotify(ShellAssociationsChanged, ShellItemIdList, IntPtr.Zero, IntPtr.Zero);
            });
        }

        static void RedirectRecycleBinOpen(RegistryKey classes, string launcher)
        {
            if (!File.Exists(launcher)) throw new IOException("Windows could not find the installed Fylr launcher.");
            var commandLine = RecycleBinOpenCommand(launcher);
            var previousLauncher = "";
            using (var state = Registry.CurrentUser.OpenSubKey(RecycleBinOpenStatePath))
                previousLauncher = state == null ? "" : state.GetValue(RecycleBinOpenStateLauncher) as string ?? "";

            using (var command = classes.OpenSubKey(RecycleBinOpenCommandPath, true))
            {
                var current = command == null ? null : command.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                var delegateExecute = command == null ? null : command.GetValue(RecycleBinOpenDelegateExecute, null,
                    RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                var previousCommand = previousLauncher.Length == 0 ? null : RecycleBinOpenCommand(previousLauncher);
                var ownedCommand = current != null &&
                    (string.Equals(current, commandLine, StringComparison.Ordinal) ||
                     string.Equals(current, previousCommand, StringComparison.Ordinal));
                if (ownedCommand && (delegateExecute == null || delegateExecute.Length == 0))
                {
                    using (var writable = classes.CreateSubKey(RecycleBinOpenCommandPath))
                    {
                        if (writable == null) throw new IOException("Windows could not update the Recycle Bin Open command.");
                        writable.SetValue("", commandLine, RegistryValueKind.String);
                        writable.SetValue(RecycleBinOpenDelegateExecute, "", RegistryValueKind.String);
                    }
                    SaveRecycleBinOpenOwner(launcher);
                    return;
                }
                if (previousLauncher.Length > 0)
                {
                    if (command != null && (command.ValueCount != 0 || command.SubKeyCount != 0))
                        throw new IOException("A different Recycle Bin Open command is active. Fylr left it unchanged.");
                }
                if (command != null && (command.ValueCount != 0 || command.SubKeyCount != 0))
                    throw new IOException("A per-user Recycle Bin Open command already exists. Fylr left it unchanged.");
            }

            using (var command = classes.CreateSubKey(RecycleBinOpenCommandPath))
            {
                if (command == null) throw new IOException("Windows could not register the Recycle Bin Open command.");
                command.SetValue("", commandLine, RegistryValueKind.String);
                command.SetValue(RecycleBinOpenDelegateExecute, "", RegistryValueKind.String);
            }
            SaveRecycleBinOpenOwner(launcher);
        }

        static void RestoreRecycleBinOpen(RegistryKey classes, string launcher)
        {
            var owner = "";
            using (var state = Registry.CurrentUser.OpenSubKey(RecycleBinOpenStatePath))
                owner = state == null ? "" : state.GetValue(RecycleBinOpenStateLauncher) as string ?? "";
            if (!string.Equals(owner, launcher, StringComparison.OrdinalIgnoreCase)) return;

            using (var command = classes.OpenSubKey(RecycleBinOpenCommandPath, true))
            {
                if (command != null)
                {
                    if (string.Equals(command.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string,
                        RecycleBinOpenCommand(owner), StringComparison.Ordinal)) command.DeleteValue("", false);
                    if (string.Equals(command.GetValue(RecycleBinOpenDelegateExecute, null,
                        RegistryValueOptions.DoNotExpandEnvironmentNames) as string, "", StringComparison.Ordinal))
                        command.DeleteValue(RecycleBinOpenDelegateExecute, false);
                }
            }
            using (var root = Registry.CurrentUser.OpenSubKey(@"Software\Fylr", true))
                if (root != null) root.DeleteSubKeyTree("DesktopRecycleBinOpen", false);
            PruneRecycleBinOpenBranch(classes);
        }

        static void SaveRecycleBinOpenOwner(string launcher)
        {
            using (var state = Registry.CurrentUser.CreateSubKey(RecycleBinOpenStatePath))
            {
                if (state == null) throw new IOException("Fylr could not save ownership of the Recycle Bin Open command.");
                state.SetValue(RecycleBinOpenStateLauncher, launcher, RegistryValueKind.String);
            }
        }

        static string RecycleBinOpenCommand(string launcher)
        {
            return "\"" + launcher + "\" " + RecycleBinArguments;
        }

        static void PruneRecycleBinOpenBranch(RegistryKey classes)
        {
            foreach (var path in new[]
            {
                RecycleBinOpenCommandPath,
                RecycleBinOpenPath,
                @"CLSID\{645FF040-5081-101B-9F08-00AA002F954E}\shell",
                @"CLSID\{645FF040-5081-101B-9F08-00AA002F954E}"
            })
                if (!DeleteEmptyKey(classes, path)) return;
        }

        static bool DeleteEmptyKey(RegistryKey root, string path)
        {
            using (var key = root.OpenSubKey(path))
            {
                if (key == null) return true;
                if (key.SubKeyCount != 0 || key.ValueCount != 0) return false;
            }
            root.DeleteSubKey(path, false);
            return true;
        }

        static void EnsureRecycleBinBackup(string launcher, string dataDirectory)
        {
            var path = RecycleBinStatePath(dataDirectory);
            using (var existing = Registry.CurrentUser.OpenSubKey(path))
            {
                var ready = existing == null ? null : existing.GetValue("Ready");
                if (ready is int && (int)ready == 1)
                {
                    if (!string.Equals(existing.GetValue("Launcher") as string, launcher, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("A different Fylr installation owns the Desktop Recycle Bin setting.");
                    return;
                }
            }

            using (var backup = Registry.CurrentUser.CreateSubKey(path))
            {
                if (backup == null) throw new IOException("Fylr could not preserve the original Desktop Recycle Bin setting.");
                backup.SetValue("Launcher", launcher, RegistryValueKind.String);
                for (var index = 0; index < RecycleBinIconBranches.Length; index++)
                {
                    using (var original = Registry.CurrentUser.OpenSubKey(RecycleBinIconBranches[index]))
                    {
                        var present = original != null && original.GetValueNames().Contains(RecycleBinClassId, StringComparer.OrdinalIgnoreCase);
                        backup.SetValue("OriginalPresent" + index, present ? 1 : 0, RegistryValueKind.DWord);
                        if (!present || original == null) continue;
                        var kind = original.GetValueKind(RecycleBinClassId);
                        if (kind != RegistryValueKind.DWord && kind != RegistryValueKind.QWord &&
                            kind != RegistryValueKind.String && kind != RegistryValueKind.ExpandString)
                            throw new IOException("Windows has an unsupported Desktop Recycle Bin setting. Fylr left it unchanged.");
                        backup.SetValue("OriginalKind" + index, (int)kind, RegistryValueKind.DWord);
                        var value = original.GetValue(RecycleBinClassId, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if (value != null) backup.SetValue("OriginalValue" + index, value, kind);
                    }
                }
                backup.SetValue("Ready", 1, RegistryValueKind.DWord);
            }
        }

        static void RestoreRecycleBinIcons(string launcher, string dataDirectory)
        {
            var path = RecycleBinStatePath(dataDirectory);
            using (var backup = Registry.CurrentUser.OpenSubKey(path))
            {
                if (backup == null) return;
                var ready = backup.GetValue("Ready");
                if (!(ready is int) || (int)ready != 1 ||
                    !string.Equals(backup.GetValue("Launcher") as string, launcher, StringComparison.OrdinalIgnoreCase)) return;
                for (var index = 0; index < RecycleBinIconBranches.Length; index++)
                {
                    using (var key = Registry.CurrentUser.CreateSubKey(RecycleBinIconBranches[index]))
                    {
                        if (key == null) throw new IOException("Windows could not restore its Desktop Recycle Bin icon.");
                        var current = key.GetValue(RecycleBinClassId);
                        if (!(current is int) || (int)current != 1) continue;
                        var saved = backup.GetValue("OriginalPresent" + index);
                        if (saved is int && (int)saved == 1)
                        {
                            var storedKind = backup.GetValue("OriginalKind" + index);
                            var kind = (RegistryValueKind)(storedKind is int ? (int)storedKind : (int)RegistryValueKind.DWord);
                            var value = backup.GetValue("OriginalValue" + index);
                            if (value != null) key.SetValue(RecycleBinClassId, value, kind);
                        }
                        else key.DeleteValue(RecycleBinClassId, false);
                    }
                }
            }
            using (var root = Registry.CurrentUser.OpenSubKey(@"Software\Fylr", true))
            {
                if (root != null) root.DeleteSubKeyTree("DesktopRecycleBin", false);
            }
        }

        static string RecycleBinStatePath(string dataDirectory)
        {
            return RecycleBinBackupKey;
        }

        static void RefreshDesktop()
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!string.IsNullOrEmpty(desktop)) SHChangeNotify(UpdateDirectory, UnicodePath, desktop, IntPtr.Zero);
        }

        static bool IsRecycleBinIconHidden(string branch)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(branch))
            {
                if (key == null) return false;
                var hidden = key.GetValue(RecycleBinClassId);
                return hidden is int && (int)hidden == 1;
            }
        }

        static string DesktopRecycleBinShortcut()
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            return string.IsNullOrEmpty(desktop) ? "" : Path.Combine(desktop, "Recycle Bin.lnk");
        }

        static void SetBuiltIn(string launcher, string dataDirectory, bool enabled, Entry entry)
        {
            var shortcut = WindowsShortcut(entry);
            if (string.IsNullOrEmpty(shortcut))
            {
                if (enabled) throw new IOException("Windows could not find your Start menu.");
                return;
            }
            SetEnabled(launcher, shortcut, BackupPath(dataDirectory, entry), enabled, entry);
        }

        internal static bool IsAvailable(string launcher, string shortcut, string backup)
        {
            return IsAvailable(launcher, shortcut, backup, Entry.ControlPanel);
        }

        static bool IsAvailable(string launcher, string shortcut, string backup, Entry entry)
        {
            return TryInspect(() =>
            {
                if (!IsPlainFile(shortcut)) return false;
                if (IsOwned(shortcut, launcher, entry)) return IsPlainFile(backup) && IsWindowsShortcut(backup, entry);
                return IsWindowsShortcut(shortcut, entry) &&
                    (!File.Exists(backup) || (IsPlainFile(backup) && SameFile(backup, ReadLink(shortcut))));
            });
        }

        internal static bool IsEnabled(string launcher, string shortcut, string backup)
        {
            return TryInspect(() => IsPlainFile(shortcut) && IsOwned(shortcut, launcher, Entry.ControlPanel));
        }

        internal static void SetEnabled(string launcher, string shortcut, string backup, bool enabled)
        {
            SetEnabled(launcher, shortcut, backup, enabled, Entry.ControlPanel);
        }

        static void SetEnabled(string launcher, string shortcut, string backup, bool enabled, Entry entry)
        {
            ChangeShortcuts(() =>
            {
                if (enabled) Redirect(launcher, shortcut, backup, entry);
                else Restore(launcher, shortcut, backup, entry);
            });
        }

        static void ChangeShortcuts(Action change)
        {
            using (var mutex = new Mutex(false, @"Local\FylrControlPanelStartShortcut"))
            {
                bool locked;
                try { locked = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
                catch (AbandonedMutexException) { locked = true; }
                if (!locked) throw new IOException("Another Fylr window is updating a Windows shortcut.");
                try { change(); }
                finally { mutex.ReleaseMutex(); }
            }
        }

        static void Redirect(string launcher, string shortcut, string backup, Entry entry)
        {
            if (!File.Exists(launcher)) throw new IOException("Windows could not find the installed Fylr launcher.");
            if (!IsPlainFile(shortcut)) throw new IOException("Windows could not find the original " + EntryName(entry) + " shortcut in Start.");
            if (IsOwned(shortcut, launcher, entry))
            {
                if (!IsPlainFile(backup) || !IsWindowsShortcut(backup, entry)) throw MissingBackup(entry);
                return;
            }

            var original = ReadLink(shortcut);
            var pending = NewNearbyPath(shortcut);
            try
            {
                WriteNew(pending, original);
                if (!IsWindowsShortcut(pending, entry))
                    throw new IOException("The " + EntryName(entry) + " shortcut in Start already points to a different destination.");
                SaveBackup(backup, original, entry);
                EditLink(pending, launcher, EntryArguments(entry), EntryDescription(entry), false, null);
                if (!IsOwned(pending, launcher, entry)) throw new IOException("Windows could not create the Fylr " + EntryName(entry) + " shortcut.");
                ReplaceShortcut(pending, shortcut, original);
            }
            finally { TryDelete(pending); }
        }

        static void Restore(string launcher, string shortcut, string backup, Entry entry)
        {
            if (!IsPlainFile(shortcut) || !IsOwned(shortcut, launcher, entry)) return;
            if (!IsPlainFile(backup)) throw MissingBackup(entry);
            var redirected = ReadLink(shortcut);
            var pending = NewNearbyPath(shortcut);
            try
            {
                WriteNew(pending, ReadLink(backup));
                if (!IsWindowsShortcut(pending, entry)) throw MissingBackup(entry);
                if (!IsOwned(shortcut, launcher, entry))
                    throw new IOException("The " + EntryName(entry) + " shortcut changed while Fylr was restoring it.");
                ReplaceShortcut(pending, shortcut, redirected);
                TryDelete(backup);
            }
            finally { TryDelete(pending); }
        }

        static void SaveBackup(string backup, byte[] original, Entry entry)
        {
            if (File.Exists(backup))
            {
                if (!SameFile(backup, original))
                    throw new IOException("Fylr has a different saved " + EntryName(entry) + " shortcut. The current shortcut was preserved.");
                return;
            }
            Directory.CreateDirectory(ParentDirectory(backup));
            var pending = NewNearbyPath(backup);
            try
            {
                WriteNew(pending, original);
                File.Move(pending, backup);
            }
            finally { TryDelete(pending); }
        }

        static void ReplaceShortcut(string pending, string shortcut, byte[] expected)
        {
            if (!SameFile(shortcut, expected)) throw new IOException("The Start shortcut changed while Fylr was updating it.");
            File.Replace(pending, shortcut, null);
            SHChangeNotify(UpdateItem, UnicodePath, shortcut, IntPtr.Zero);
        }

        static bool SameFile(string filename, byte[] expected)
        {
            return IsPlainFile(filename) && ReadLink(filename).SequenceEqual(expected);
        }

        static bool IsPlainFile(string filename)
        {
            return !string.IsNullOrEmpty(filename) && File.Exists(filename) &&
                (File.GetAttributes(filename) & FileAttributes.ReparsePoint) == 0;
        }

        static byte[] ReadLink(string filename)
        {
            using (var file = File.Open(filename, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (file.Length <= 0 || file.Length > MaximumLinkBytes)
                    throw new IOException("The Control Panel shortcut has an unexpected size.");
                var bytes = new byte[(int)file.Length];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int count = file.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0) throw new EndOfStreamException();
                    offset += count;
                }
                return bytes;
            }
        }

        static void WriteNew(string filename, byte[] data)
        {
            using (var file = File.Open(filename, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data, 0, data.Length);
                file.Flush(true);
            }
        }

        static string NewNearbyPath(string filename)
        {
            return Path.Combine(ParentDirectory(filename), ".fylr-shortcut-" + Guid.NewGuid().ToString("N") + ".lnk");
        }

        static string ParentDirectory(string filename)
        {
            var directory = Path.GetDirectoryName(filename);
            if (directory == null || directory.Length == 0) throw new IOException("Windows could not find the shortcut directory.");
            return directory;
        }

        static string WindowsShortcut(Entry entry)
        {
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            return string.IsNullOrEmpty(programs) ? "" : entry == Entry.ControlPanel
                ? Path.Combine(programs, "System Tools", "Control Panel.lnk")
                : Path.Combine(programs, "File Explorer.lnk");
        }

        static string BrowserShortcut()
        {
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            return string.IsNullOrEmpty(programs) ? "" : Path.Combine(programs, "Fylr File Browser.lnk");
        }

        static string BackupPath(string dataDirectory, Entry entry)
        {
            return Path.Combine(dataDirectory, "Shortcuts", EntryName(entry) + " (Windows original).lnk");
        }

        static string EntryName(Entry entry)
        {
            return entry == Entry.ControlPanel ? "Control Panel" : "File Explorer";
        }

        static string EntryDescription(Entry entry)
        {
            return EntryName(entry) + " in Fylr";
        }

        static string EntryArguments(Entry entry)
        {
            return entry == Entry.ControlPanel ? "--shell-folder \"shell:" + AllControlPanelItems + "\"" : BrowseArguments;
        }

        static IOException MissingBackup(Entry entry)
        {
            return new IOException("Fylr could not verify its saved copy of the Windows " + EntryName(entry) + " shortcut.");
        }

        static void TryDelete(string filename)
        {
            try { File.Delete(filename); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
        }

        static bool TryInspect(Func<bool> inspect)
        {
            try { return inspect(); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (SecurityException) { return false; }
            catch (COMException) { return false; }
        }

        static bool IsOwned(string filename, string launcher, Entry entry)
        {
            return ReadShellLink(filename, link => MatchesTarget(link, launcher, EntryArguments(entry), EntryDescription(entry)));
        }

        static bool OwnsBrowserShortcut(string filename, string launcher)
        {
            return ReadShellLink(filename, link =>
            {
                ushort hotkey;
                return MatchesTarget(link, launcher, BrowseArguments, BrowserDescription) &&
                    link.GetHotkey(out hotkey) == 0 && hotkey == BrowserHotkey;
            });
        }

        static bool OwnsRecycleBinShortcut(string filename, string launcher)
        {
            return ReadShellLink(filename, link => MatchesTarget(link, launcher, RecycleBinArguments, RecycleBinDescription));
        }

        static bool MatchesTarget(IShellLink link, string launcher, string arguments, string description)
        {
            return string.Equals(ReadText((path, length) => link.GetPath(path, length, IntPtr.Zero, 0)), launcher, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(ReadText(link.GetArguments), arguments, StringComparison.Ordinal) &&
                string.Equals(ReadText(link.GetDescription), description, StringComparison.Ordinal);
        }

        static bool IsWindowsShortcut(string filename, Entry entry)
        {
            return ReadShellLink(filename, link =>
            {
                if (ReadText((path, length) => link.GetPath(path, length, IntPtr.Zero, 0)).Length != 0 ||
                    ReadText(link.GetArguments).Length != 0) return false;
                IntPtr idList = IntPtr.Zero, name = IntPtr.Zero;
                try
                {
                    if (link.GetIdList(out idList) != 0 || idList == IntPtr.Zero ||
                        SHGetNameFromIDList(idList, DesktopAbsoluteParsing, out name) < 0 || name == IntPtr.Zero) return false;
                    var target = Marshal.PtrToStringUni(name);
                    if (entry == Entry.FileExplorer) return string.Equals(target, ExplorerHome, StringComparison.OrdinalIgnoreCase);
                    return string.Equals(target, DefaultControlPanel, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(target, AllControlPanelItems, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(target, ControlPanelCategories, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(target, ControlPanelCategories + @"\0", StringComparison.OrdinalIgnoreCase);
                }
                finally
                {
                    if (name != IntPtr.Zero) Marshal.FreeCoTaskMem(name);
                    if (idList != IntPtr.Zero) Marshal.FreeCoTaskMem(idList);
                }
            });
        }

        static T ReadShellLink<T>(string filename, Func<IShellLink, T> read)
        {
            var link = NewShellLink();
            try
            {
                ((IPersistFile)link).Load(filename, 0);
                return read(link);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }

        static void EditLink(string filename, string launcher, string arguments, string description, bool create, ushort? hotkey)
        {
            var link = NewShellLink();
            try
            {
                var file = (IPersistFile)link;
                if (!create) file.Load(filename, 2);
                Marshal.ThrowExceptionForHR(link.SetPath(launcher));
                Marshal.ThrowExceptionForHR(link.SetArguments(arguments));
                Marshal.ThrowExceptionForHR(link.SetDescription(description));
                Marshal.ThrowExceptionForHR(link.SetWorkingDirectory(ParentDirectory(launcher)));
                if (hotkey.HasValue) Marshal.ThrowExceptionForHR(link.SetHotkey(hotkey.Value));
                file.Save(filename, true);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }

        static IShellLink NewShellLink()
        {
            var type = Type.GetTypeFromCLSID(ShellLinkClass, true);
            if (type == null) throw new COMException("The Windows shortcut service is unavailable.");
            var link = Activator.CreateInstance(type) as IShellLink;
            if (link == null) throw new COMException("Windows could not create a shortcut object.");
            return link;
        }

        static string ReadText(Func<StringBuilder, int, int> get)
        {
            var buffer = new StringBuilder(1024);
            Marshal.ThrowExceptionForHR(get(buffer, buffer.Capacity));
            return buffer.ToString();
        }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLink
        {
            [PreserveSig] int GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length, IntPtr findData, uint flags);
            [PreserveSig] int GetIdList(out IntPtr idList);
            void SetIdList();
            [PreserveSig] int GetDescription([MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, int length);
            [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
            void GetWorkingDirectory();
            [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
            [PreserveSig] int GetArguments([MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, int length);
            [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
            [PreserveSig] int GetHotkey(out ushort hotkey);
            [PreserveSig] int SetHotkey(ushort hotkey);
            void GetShowCommand();
            void SetShowCommand();
            void GetIconLocation();
            void SetIconLocation();
            void SetRelativePath();
            void Resolve();
            [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }

        [DllImport("shell32.dll")]
        static extern int SHGetNameFromIDList(IntPtr idList, uint nameKind, out IntPtr name);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern void SHChangeNotify(uint eventId, uint flags, string path, IntPtr unused);

        [DllImport("shell32.dll", ExactSpelling = true)]
        static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
    }
}
