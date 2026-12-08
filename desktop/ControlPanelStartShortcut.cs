using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security;
using System.Security.Cryptography;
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
        const string RecycleBinOpenCommandKey = @"Software\Classes\CLSID\{645FF040-5081-101B-9F08-00AA002F954E}\shell\open\command";
        const string RecycleBinBackupKey = @"Software\Fylr\DesktopRecycleBin";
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

        const string NetworkCommandKey = @"Software\Classes\CLSID\{7007ACC7-3202-11D1-AAD2-00805FC1270E}\shell\open\command";
        const string NetworkBackupKey = @"Software\Fylr\NetworkConnections";
        const string NetworkArguments = "--show \"@windows:control:Fylr.NetworkConnections\"";
        const string NetworkDescription = "Network Connections in Fylr";

        // Redirected Windows items keep their native icon with a small Fylr badge. Originals are
        // saved under each integration's backup key and restored when the integration is turned off.
        const string ClassesPrefix = @"Software\Classes\";
        const string NetworkIconKey = @"Software\Classes\CLSID\{7007ACC7-3202-11D1-AAD2-00805FC1270E}\DefaultIcon";
        const string NetworkIconBackupKey = NetworkBackupKey + @"\BadgedIcons";
        static readonly string[] NetworkIconNames = new string[] { "" };
        static readonly string[] NetworkIconFallbacks = new string[] { @"%SystemRoot%\system32\netshell.dll,0" };
        static readonly string[] NetworkIconFiles = new string[] { "network-connections" };
        const string RecycleBinIconKey = @"Software\Classes\CLSID\{645FF040-5081-101B-9F08-00AA002F954E}\DefaultIcon";
        const string RecycleBinIconBackupKey = RecycleBinBackupKey + @"\BadgedIcons";
        static readonly string[] RecycleBinIconNames = new string[] { "Empty", "Full", "" };
        static readonly string[] RecycleBinIconFallbacks = new string[]
        {
            @"%SystemRoot%\System32\imageres.dll,-55", @"%SystemRoot%\System32\imageres.dll,-54", @"%SystemRoot%\System32\imageres.dll,-55"
        };
        static readonly string[] RecycleBinIconFiles = new string[] { "recycle-bin-empty", "recycle-bin-full", "recycle-bin" };

        internal static bool IsNetworkConnectionsEnabled(string launcher)
        {
            return TryInspect(() => {
                using (var command = Registry.CurrentUser.OpenSubKey(NetworkCommandKey))
                    return command != null && string.Equals(command.GetValue("") as string,
                        "\"" + Path.GetFullPath(launcher) + "\" " + NetworkArguments, StringComparison.OrdinalIgnoreCase);
            });
        }

        internal static bool HasNetworkConnectionsIntegration(string launcher)
        {
            if (IsNetworkConnectionsEnabled(launcher)) return true;
            var shortcut = NetworkShortcut();
            return TryInspect(() => IsPlainFile(shortcut) && ReadShellLink(shortcut,
                link => MatchesTarget(link, launcher, NetworkArguments, NetworkDescription)));
        }

        // Only Open is redirected. Windows retains its other connection-folder shell actions.
        internal static void SetNetworkConnections(string launcher, bool enabled)
        {
            var shortcut = NetworkShortcut();
            Func<bool> ownsShortcut = () => IsPlainFile(shortcut) && ReadShellLink(shortcut,
                link => MatchesTarget(link, launcher, NetworkArguments, NetworkDescription));
            if (enabled)
            {
                if (!File.Exists(launcher)) throw new IOException("Install Fylr before enabling Network Connections integration.");
                using (var backup = Registry.CurrentUser.CreateSubKey(NetworkBackupKey))
                {
                    if (backup == null) throw new IOException("Could not preserve Network Connections settings.");
                    if (!Equals(backup.GetValue("Ready"), 1))
                    {
                        using (var original = Registry.CurrentUser.OpenSubKey(NetworkCommandKey))
                        {
                            foreach (var name in new[] { "", "DelegateExecute" })
                            {
                                var slot = name.Length == 0 ? "Default" : name;
                                var present = original != null && original.GetValueNames().Contains(name);
                                backup.SetValue(slot + "Present", present ? 1 : 0);
                                if (present && original != null)
                                {
                                    var kind = original.GetValueKind(name);
                                    backup.SetValue(slot + "Kind", (int)kind);
                                    backup.SetValue(slot, original.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames), kind);
                                }
                            }
                        }
                        backup.SetValue("Ready", 1);
                    }
                    using (var command = Registry.CurrentUser.CreateSubKey(NetworkCommandKey))
                    {
                        if (command == null) throw new IOException("Could not redirect Network Connections.");
                        command.SetValue("", "\"" + Path.GetFullPath(launcher) + "\" " + NetworkArguments);
                        command.SetValue("DelegateExecute", "");
                    }
                }
                var icon = BestEffort(() => ApplyNetworkIcon(launcher));
                if (!File.Exists(shortcut) || ownsShortcut())
                {
                    Directory.CreateDirectory(ParentDirectory(shortcut));
                    EditLink(shortcut, launcher, NetworkArguments, NetworkDescription, true, null, icon);
                }
            }
            else
            {
                RestoreClassIcon(NetworkIconKey, NetworkIconBackupKey, NetworkIconNames, NetworkIconFiles);
                if (IsNetworkConnectionsEnabled(launcher))
                {
                    using (var backup = Registry.CurrentUser.OpenSubKey(NetworkBackupKey))
                    using (var command = Registry.CurrentUser.OpenSubKey(NetworkCommandKey, true))
                    {
                        if (backup == null || command == null || !Equals(backup.GetValue("Ready"), 1)) return;
                        foreach (var name in new[] { "", "DelegateExecute" })
                        {
                            var slot = name.Length == 0 ? "Default" : name;
                            // Preserve a delegate installed by another program after Fylr.
                            if (name.Length != 0 && !Equals(command.GetValue(name), "")) continue;
                            if (Equals(backup.GetValue(slot + "Present"), 1))
                                command.SetValue(name, backup.GetValue(slot, "", RegistryValueOptions.DoNotExpandEnvironmentNames),
                                    (RegistryValueKind)(int)backup.GetValue(slot + "Kind", (int)RegistryValueKind.String));
                            else command.DeleteValue(name, false);
                        }
                    }
                    Registry.CurrentUser.DeleteSubKeyTree(NetworkBackupKey, false);
                }
                if (ownsShortcut()) File.Delete(shortcut);
            }
        }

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
                    // The Fylr File Browser shortcut keeps the plain Fylr icon.
                    EditLink(pending, launcher, BrowseArguments, BrowserDescription, true, BrowserHotkey, null);
                    if (!OwnsBrowserShortcut(pending, launcher)) throw new IOException("Windows could not create the Fylr keyboard shortcut.");
                    File.Move(pending, shortcut);
                    SHChangeNotify(CreateItem, UnicodePath, shortcut, IntPtr.Zero);
                }
                finally { TryDelete(pending); }
            });
        }

        internal static bool IsDesktopRecycleBinAvailable(string launcher)
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            return TryInspect(() => !string.IsNullOrEmpty(desktop) && Directory.Exists(desktop) && File.Exists(launcher));
        }

        internal static bool IsDesktopRecycleBinEnabled(string launcher)
        {
            return TryInspect(() => IsRecycleBinOpenCommandOwned(launcher) &&
                !RecycleBinIconBranches.Any(IsRecycleBinIconHidden));
        }

        internal static bool HasDesktopRecycleBinIntegration(string launcher)
        {
            var shortcut = DesktopRecycleBinShortcut();
            return TryInspect(() => IsRecycleBinOpenCommandOwned(launcher) ||
                (!string.IsNullOrEmpty(shortcut) && IsPlainFile(shortcut) && OwnsRecycleBinShortcut(shortcut, launcher)));
        }

        internal static void SetDesktopRecycleBin(string launcher, string dataDirectory, bool enabled)
        {
            var shortcut = DesktopRecycleBinShortcut();
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrEmpty(desktop)) throw new IOException("Windows could not find the Desktop folder.");
            ChangeShortcuts(() =>
            {
                if (enabled)
                {
                    if (!File.Exists(launcher)) throw new IOException("Windows could not find the installed Fylr launcher.");
                    EnsureRecycleBinBackup(launcher, dataDirectory);
                    ShowNativeRecycleBinIcon();
                    SetRecycleBinOpenCommand(launcher);
                    BestEffort(() => ApplyRecycleBinIcon(launcher));
                    if (!string.IsNullOrEmpty(shortcut) && IsPlainFile(shortcut) && OwnsRecycleBinShortcut(shortcut, launcher))
                    {
                        File.Delete(shortcut);
                        SHChangeNotify(DeleteItem, UnicodePath, shortcut, IntPtr.Zero);
                    }
                    RefreshDesktop();
                }
                else
                {
                    // Before RestoreRecycleBinIcons, which removes the whole DesktopRecycleBin backup.
                    RestoreClassIcon(RecycleBinIconKey, RecycleBinIconBackupKey, RecycleBinIconNames, RecycleBinIconFiles);
                    RestoreRecycleBinOpenCommand(launcher, dataDirectory);
                    RestoreRecycleBinIcons(launcher, dataDirectory);
                    if (!string.IsNullOrEmpty(shortcut) && IsPlainFile(shortcut) && OwnsRecycleBinShortcut(shortcut, launcher))
                    {
                        File.Delete(shortcut);
                        SHChangeNotify(DeleteItem, UnicodePath, shortcut, IntPtr.Zero);
                    }
                    RefreshDesktop();
                }
            });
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
                    using (var update = Registry.CurrentUser.CreateSubKey(path))
                    {
                        if (update == null) throw new IOException("Fylr could not update the Desktop Recycle Bin backup.");
                        if (!(update.GetValue("IconOverride") is int)) update.SetValue("IconOverride", 0, RegistryValueKind.DWord);
                        if (!(update.GetValue("OpenCommandBackupReady") is int))
                            SaveOriginalRecycleBinOpenCommand(update);
                    }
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
                backup.SetValue("IconOverride", 0, RegistryValueKind.DWord);
                SaveOriginalRecycleBinOpenCommand(backup);
                backup.SetValue("Ready", 1, RegistryValueKind.DWord);
            }
        }

        static void SaveOriginalRecycleBinOpenCommand(RegistryKey backup)
        {
            using (var saved = backup.CreateSubKey("OpenCommand"))
            {
                if (saved == null) throw new IOException("Fylr could not preserve the original Recycle Bin Open action.");
                using (var original = Registry.CurrentUser.OpenSubKey(RecycleBinOpenCommandKey))
                {
                    string[] names = original == null ? new string[0] : original.GetValueNames();
                    saved.SetValue("Present", original == null ? 0 : 1, RegistryValueKind.DWord);
                    saved.SetValue("Count", names.Length, RegistryValueKind.DWord);
                    for (var index = 0; index < names.Length; index++)
                    {
                        var name = names[index];
                        var kind = original.GetValueKind(name);
                        if (kind != RegistryValueKind.DWord && kind != RegistryValueKind.QWord &&
                            kind != RegistryValueKind.String && kind != RegistryValueKind.ExpandString &&
                            kind != RegistryValueKind.Binary && kind != RegistryValueKind.MultiString)
                            throw new IOException("Windows has an unsupported Recycle Bin Open action. Fylr left it unchanged.");
                        var value = original.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        saved.SetValue("Name" + index, name, RegistryValueKind.String);
                        saved.SetValue("Kind" + index, (int)kind, RegistryValueKind.DWord);
                        if (value != null) saved.SetValue("Value" + index, value, kind);
                    }
                }
                saved.SetValue("Ready", 1, RegistryValueKind.DWord);
                backup.SetValue("OpenCommandBackupReady", 1, RegistryValueKind.DWord);
            }
        }

        static string RecycleBinOpenCommand(string launcher)
        {
            return "\"" + Path.GetFullPath(launcher) + "\" " + RecycleBinArguments;
        }

        static bool IsRecycleBinOpenCommandOwned(string launcher)
        {
            using (var command = Registry.CurrentUser.OpenSubKey(RecycleBinOpenCommandKey))
            {
                return command != null && string.Equals(command.GetValue(null) as string,
                    RecycleBinOpenCommand(launcher), StringComparison.OrdinalIgnoreCase);
            }
        }

        static void SetRecycleBinOpenCommand(string launcher)
        {
            using (var command = Registry.CurrentUser.CreateSubKey(RecycleBinOpenCommandKey))
            {
                if (command == null) throw new IOException("Windows could not route the Recycle Bin Open action to Fylr.");
                command.SetValue(null, RecycleBinOpenCommand(launcher), RegistryValueKind.String);
            }
        }

        static void RestoreRecycleBinOpenCommand(string launcher, string dataDirectory)
        {
            if (!IsRecycleBinOpenCommandOwned(launcher)) return;
            var path = RecycleBinStatePath(dataDirectory);
            using (var backup = Registry.CurrentUser.OpenSubKey(path))
            {
                if (backup == null) return;
                var backupReady = backup.GetValue("Ready");
                if (!(backupReady is int) || (int)backupReady != 1 ||
                    !string.Equals(backup.GetValue("Launcher") as string, launcher, StringComparison.OrdinalIgnoreCase)) return;
                using (var saved = backup.OpenSubKey("OpenCommand"))
                {
                    if (saved == null) return;
                    var savedReady = saved.GetValue("Ready");
                    if (!(savedReady is int) || (int)savedReady != 1) return;
                    var presentValue = saved.GetValue("Present");
                    var present = presentValue is int && (int)presentValue == 1;
                    if (present)
                    {
                        using (var command = Registry.CurrentUser.CreateSubKey(RecycleBinOpenCommandKey))
                        {
                            if (command == null) throw new IOException("Windows could not restore its original Recycle Bin Open action.");
                            var countValue = saved.GetValue("Count");
                            var count = countValue is int ? (int)countValue : 0;
                            var hadDefault = false;
                            for (var index = 0; index < count; index++)
                            {
                                var name = saved.GetValue("Name" + index) as string;
                                if (name == null) name = "";
                                if (name.Length == 0) hadDefault = true;
                                var storedKind = saved.GetValue("Kind" + index);
                                var kind = (RegistryValueKind)(storedKind is int
                                    ? (int)storedKind : (int)RegistryValueKind.String);
                                var value = saved.GetValue("Value" + index, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                                if (value != null) command.SetValue(name, value, kind);
                            }
                            if (!hadDefault) command.DeleteValue("", false);
                        }
                    }
                    else
                    {
                        using (var open = Registry.CurrentUser.OpenSubKey(
                            @"Software\Classes\CLSID\" + RecycleBinClassId + @"\shell\open", true))
                        {
                            if (open == null) return;
                            var removeCommand = false;
                            using (var command = open.OpenSubKey("command", true))
                            {
                                if (command == null) return;
                                command.DeleteValue("", false);
                                removeCommand = command.ValueCount == 0 && command.SubKeyCount == 0;
                            }
                            if (removeCommand) open.DeleteSubKey("command", false);
                        }
                    }
                }
            }
        }

        static void ShowNativeRecycleBinIcon()
        {
            foreach (var branch in RecycleBinIconBranches)
            {
                using (var key = Registry.CurrentUser.OpenSubKey(branch, true))
                {
                    if (key != null) key.SetValue(RecycleBinClassId, 0, RegistryValueKind.DWord);
                }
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
                        var overrideValue = backup.GetValue("IconOverride");
                        var ownedValue = overrideValue is int ? (int)overrideValue : 1;
                        if (!(current is int) || (int)current != ownedValue) continue;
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
                EditLink(pending, launcher, EntryArguments(entry), EntryDescription(entry), false, null, EntryIcon(launcher, pending, entry));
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

        internal sealed class ShortcutProperties
        {
            internal string Target = "", Arguments = "", WorkingDirectory = "", Description = "", IconPath = "", ContentHash = "";
            internal int IconIndex, ShowCommand;
            internal ushort Hotkey;
            internal bool? RunAsAdministrator;
            internal bool ManagedTarget;
        }

        internal static ShortcutProperties ReadShortcutProperties(string filename)
        {
            return ReadShellLink(filename, ReadShortcutFields);
        }

        static ShortcutProperties ReadShortcutFields(IShellLink link)
        {
            uint flags = 0;
            ushort hotkey;
            int show, iconIndex;
            var icon = new StringBuilder(32768);
            var data = link as IShellLinkDataList;
            var hasFlags = data != null && data.GetFlags(out flags) == 0;
            Marshal.ThrowExceptionForHR(link.GetHotkey(out hotkey));
            Marshal.ThrowExceptionForHR(link.GetShowCommand(out show));
            Marshal.ThrowExceptionForHR(link.GetIconLocation(icon, icon.Capacity, out iconIndex));
            return new ShortcutProperties
            {
                // SLGP_RAWPATH returns the stored target without resolving or starting it.
                Target = BestEffort(() => ReadText((path, length) => link.GetPath(path, length, IntPtr.Zero, 4), 32768)) ?? "",
                Arguments = BestEffort(() => ReadText(link.GetArguments, 32768)) ?? "",
                WorkingDirectory = BestEffort(() => ReadText(link.GetWorkingDirectory, 32768)) ?? "",
                Description = BestEffort(() => ReadText(link.GetDescription)) ?? "",
                Hotkey = hotkey, ShowCommand = show, IconPath = icon.ToString(), IconIndex = iconIndex,
                RunAsAdministrator = hasFlags ? (bool?)((flags & ShortcutRunAsUser) != 0) : null,
                ManagedTarget = !hasFlags || (flags & 0x00001000) != 0 // SLDF_HAS_DARWINID
            };
        }

        const uint ShortcutRunAsUser = 0x00002000;
        static readonly object ShortcutEditLock = new object();

        internal static ShortcutProperties LoadShortcutForEditing(string path)
        {
            using (var source = OpenShortcutForReading(path))
            {
                var values = ReadShortcutProperties(path);
                values.ContentHash = ShortcutHash(source);
                return values;
            }
        }

        internal static ShortcutProperties SaveShortcutProperties(string path, ShortcutProperties original, ShortcutProperties values)
        {
            lock (ShortcutEditLock)
            {
                using (var source = OpenShortcutForReading(path))
                {
                    if (original.ContentHash != ShortcutHash(source)) throw new IOException("The shortcut changed. Close and reopen Properties before editing it.");
                    var temporary = Path.Combine(ParentDirectory(path), ".fylr-" + Guid.NewGuid().ToString("N") + ".lnk");
                    try
                    {
                        ReadShellLink(path, link =>
                        {
                            var requestedTargetChanged = values.Target != original.Target;
                            if (requestedTargetChanged)
                            {
                                if (original.ManagedTarget || string.IsNullOrEmpty(original.Target))
                                    throw new IOException("Windows manages the target of this shortcut.");
                                Marshal.ThrowExceptionForHR(link.SetPath(values.Target));
                            }
                            if (values.Arguments != original.Arguments) Marshal.ThrowExceptionForHR(link.SetArguments(values.Arguments));
                            if (values.WorkingDirectory != original.WorkingDirectory) Marshal.ThrowExceptionForHR(link.SetWorkingDirectory(values.WorkingDirectory));
                            if (values.Description != original.Description) Marshal.ThrowExceptionForHR(link.SetDescription(values.Description));
                            if (values.Hotkey != original.Hotkey) Marshal.ThrowExceptionForHR(link.SetHotkey(values.Hotkey));
                            if (values.ShowCommand != original.ShowCommand) Marshal.ThrowExceptionForHR(link.SetShowCommand(values.ShowCommand));
                            if (values.IconPath != original.IconPath || values.IconIndex != original.IconIndex)
                                Marshal.ThrowExceptionForHR(link.SetIconLocation(values.IconPath, values.IconIndex));
                            if (values.RunAsAdministrator != original.RunAsAdministrator && values.RunAsAdministrator.HasValue)
                            {
                                var data = (IShellLinkDataList)link;
                                uint flags;
                                Marshal.ThrowExceptionForHR(data.GetFlags(out flags));
                                Marshal.ThrowExceptionForHR(data.SetFlags(values.RunAsAdministrator.Value ?
                                    flags | ShortcutRunAsUser : flags & ~ShortcutRunAsUser));
                            }
                            ((IPersistFile)link).Save(temporary, false);
                            return true;
                        });
                        var saved = LoadShortcutForEditing(temporary);
                        if (!PathValuesMatch(values.Target, saved.Target) || !PathValuesMatch(values.WorkingDirectory, saved.WorkingDirectory) ||
                            !TextValuesMatch(values.Arguments, saved.Arguments) || !TextValuesMatch(values.Description, saved.Description) ||
                            values.Hotkey != saved.Hotkey || values.ShowCommand != saved.ShowCommand ||
                            !PathValuesMatch(values.IconPath, saved.IconPath) || values.IconIndex != saved.IconIndex ||
                            values.RunAsAdministrator != saved.RunAsAdministrator)
                            throw new IOException("Windows could not keep the requested shortcut settings.");
                        using (var current = OpenShortcutForReading(path))
                            if (original.ContentHash != ShortcutHash(current)) throw new IOException("The shortcut changed before it could be saved. Reopen Properties to edit the current version.");
                        File.Replace(temporary, path, null);
                        SHChangeNotify(UpdateItem, UnicodePath, path, IntPtr.Zero);
                        return saved;
                    }
                    finally
                    {
                        if (File.Exists(temporary)) BestEffort(() => { File.Delete(temporary); return true; });
                    }
                }
            }
        }

        static bool TextValuesMatch(string first, string second)
        {
            return string.Equals(first ?? "", second ?? "", StringComparison.Ordinal);
        }

        static bool PathValuesMatch(string first, string second)
        {
            return string.Equals(Environment.ExpandEnvironmentVariables(first ?? ""),
                Environment.ExpandEnvironmentVariables(second ?? ""), StringComparison.OrdinalIgnoreCase);
        }

        static FileStream OpenShortcutForReading(string path)
        {
            if (!Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException("Only regular Windows shortcut files can be edited.");
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }

        static string ShortcutHash(FileStream source)
        {
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(source));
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

        static void EditLink(string filename, string launcher, string arguments, string description, bool create, ushort? hotkey,
            string icon)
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
                if (icon != null) Marshal.ThrowExceptionForHR(link.SetIconLocation(icon, 0));
                file.Save(filename, true);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }

        static void SetLinkIcon(string filename, string icon)
        {
            var link = NewShellLink();
            try
            {
                var file = (IPersistFile)link;
                file.Load(filename, 2);
                Marshal.ThrowExceptionForHR(link.SetIconLocation(icon, 0));
                file.Save(filename, true);
            }
            finally { Marshal.FinalReleaseComObject(link); }
            SHChangeNotify(UpdateItem, UnicodePath, filename, IntPtr.Zero);
        }

        static string ReadIconLocation(IShellLink link)
        {
            var path = new StringBuilder(1024);
            int index;
            if (link.GetIconLocation(path, path.Capacity, out index) != 0 || path.Length == 0) return "";
            return path.ToString() + "," + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        static string NetworkShortcut()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "View network connections (Fylr).lnk");
        }

        // Re-creates every badge for the integrations this launcher currently owns, for example
        // after an update changes the Fylr icon. Cosmetic and best effort: it never throws.
        internal static void RefreshBadgedIcons(string launcher)
        {
            if (string.IsNullOrEmpty(launcher) || !File.Exists(launcher)) return;
            BestEffort(() =>
            {
                if (!IsRecycleBinOpenCommandOwned(launcher)) return false;
                ApplyRecycleBinIcon(launcher);
                RefreshDesktop();
                return true;
            });
            BestEffort(() =>
            {
                if (!IsNetworkConnectionsEnabled(launcher)) return false;
                var icon = ApplyNetworkIcon(launcher);
                var shortcut = NetworkShortcut();
                if (icon != null && IsPlainFile(shortcut) &&
                    ReadShellLink(shortcut, link => MatchesTarget(link, launcher, NetworkArguments, NetworkDescription)))
                    ChangeShortcuts(() => SetLinkIcon(shortcut, icon));
                return true;
            });
            foreach (var entry in new Entry[] { Entry.ControlPanel, Entry.FileExplorer })
            {
                var current = entry;
                BestEffort(() =>
                {
                    var shortcut = WindowsShortcut(current);
                    if (!IsPlainFile(shortcut) || !IsOwned(shortcut, launcher, current)) return false;
                    var icon = EntryIcon(launcher, shortcut, current);
                    if (icon != null) ChangeShortcuts(() => SetLinkIcon(shortcut, icon));
                    return true;
                });
            }
        }

        // The badged icon for a redirected Start shortcut, built from the icon the Windows
        // shortcut shows (or the stock Windows icon when it names none). Null if unavailable.
        static string EntryIcon(string launcher, string linkFile, Entry entry)
        {
            return BestEffort(() =>
            {
                var current = ReadShellLink(linkFile, link => ReadIconLocation(link));
                var source = current.Length != 0 && !BadgedIcons.IsBadged(current) ? current
                    : entry == Entry.ControlPanel ? @"%SystemRoot%\System32\imageres.dll,-27" : @"%SystemRoot%\explorer.exe,0";
                return BadgedIcons.Create(entry == Entry.ControlPanel ? "control-panel" : "file-explorer", source, launcher);
            });
        }

        static string ApplyNetworkIcon(string launcher)
        {
            return ApplyClassIcon(launcher, NetworkIconKey, NetworkIconBackupKey, NetworkIconNames, NetworkIconFallbacks, NetworkIconFiles)[0];
        }

        static bool ApplyRecycleBinIcon(string launcher)
        {
            ApplyClassIcon(launcher, RecycleBinIconKey, RecycleBinIconBackupKey, RecycleBinIconNames, RecycleBinIconFallbacks, RecycleBinIconFiles);
            return true;
        }

        // Saves the HKCU DefaultIcon values once, then points each one at a badged copy of the
        // icon it showed: the saved HKCU value when it is not a Fylr badge, else the HKLM value,
        // else the stock Windows icon. Returns the badge file for each name, or null where none.
        static string[] ApplyClassIcon(string launcher, string iconKey, string backupKey, string[] names, string[] fallbacks,
            string[] files)
        {
            var badged = new string[names.Length];
            using (var backup = Registry.CurrentUser.CreateSubKey(backupKey))
            {
                if (backup == null) return badged;
                if (!Equals(backup.GetValue("Ready"), 1))
                {
                    using (var original = Registry.CurrentUser.OpenSubKey(iconKey))
                    {
                        backup.SetValue("KeyPresent", original == null ? 0 : 1, RegistryValueKind.DWord);
                        for (var index = 0; index < names.Length; index++)
                        {
                            var value = original == null ? null
                                : original.GetValue(names[index], null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                            // A badge left by an interrupted run is not an original.
                            var present = value != null && !BadgedIcons.IsBadged(value);
                            backup.SetValue("Present" + index, present ? 1 : 0, RegistryValueKind.DWord);
                            if (!present) continue;
                            var kind = original.GetValueKind(names[index]);
                            backup.SetValue("Kind" + index, (int)kind, RegistryValueKind.DWord);
                            backup.SetValue("Value" + index, value, kind);
                        }
                    }
                    backup.SetValue("Ready", 1, RegistryValueKind.DWord);
                }
                for (var index = 0; index < names.Length; index++)
                    badged[index] = BadgedIcons.Create(files[index], NativeClassIcon(backup, iconKey, index, names[index], fallbacks[index]),
                        launcher);
            }
            using (var icon = Registry.CurrentUser.CreateSubKey(iconKey))
            {
                if (icon == null) return badged;
                for (var index = 0; index < names.Length; index++)
                    if (badged[index] != null)
                        icon.SetValue(names[index], BadgedIcons.RegistryLocation(badged[index]), RegistryValueKind.String);
            }
            return badged;
        }

        static string NativeClassIcon(RegistryKey backup, string iconKey, int index, string name, string fallback)
        {
            if (Equals(backup.GetValue("Present" + index), 1))
            {
                var saved = backup.GetValue("Value" + index, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                if (!string.IsNullOrWhiteSpace(saved)) return saved;
            }
            using (var machine = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Classes\" + iconKey.Substring(ClassesPrefix.Length)))
            {
                var value = machine == null ? null
                    : machine.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                if (!string.IsNullOrWhiteSpace(value) && !BadgedIcons.IsBadged(value)) return value;
            }
            return fallback;
        }

        // Puts back each DefaultIcon value that still shows a Fylr badge, leaving values another
        // program changed since, then removes the backup and the badge files. Never throws.
        static void RestoreClassIcon(string iconKey, string backupKey, string[] names, string[] files)
        {
            BestEffort(() =>
            {
                var keyPresent = true;
                using (var backup = Registry.CurrentUser.OpenSubKey(backupKey))
                {
                    if (backup == null) return false;
                    if (Equals(backup.GetValue("Ready"), 1))
                    {
                        keyPresent = !Equals(backup.GetValue("KeyPresent"), 0);
                        using (var icon = Registry.CurrentUser.OpenSubKey(iconKey, true))
                        {
                            if (icon != null)
                            {
                                for (var index = 0; index < names.Length; index++)
                                {
                                    if (!BadgedIcons.IsBadged(icon.GetValue(names[index], null, RegistryValueOptions.DoNotExpandEnvironmentNames)))
                                        continue;
                                    if (Equals(backup.GetValue("Present" + index), 1))
                                        icon.SetValue(names[index],
                                            backup.GetValue("Value" + index, "", RegistryValueOptions.DoNotExpandEnvironmentNames),
                                            (RegistryValueKind)(int)backup.GetValue("Kind" + index, (int)RegistryValueKind.String));
                                    else icon.DeleteValue(names[index], false);
                                }
                            }
                        }
                    }
                }
                if (!keyPresent)
                {
                    var empty = false;
                    using (var icon = Registry.CurrentUser.OpenSubKey(iconKey))
                        empty = icon != null && icon.ValueCount == 0 && icon.SubKeyCount == 0;
                    if (empty) Registry.CurrentUser.DeleteSubKey(iconKey, false);
                }
                Registry.CurrentUser.DeleteSubKeyTree(backupKey, false);
                foreach (var file in files) BadgedIcons.Delete(file);
                return true;
            });
        }

        static T BestEffort<T>(Func<T> action)
        {
            try { return action(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            catch (COMException) { }
            catch (ArgumentException) { }
            return default(T);
        }

        static IShellLink NewShellLink()
        {
            var type = Type.GetTypeFromCLSID(ShellLinkClass, true);
            if (type == null) throw new COMException("The Windows shortcut service is unavailable.");
            var link = Activator.CreateInstance(type) as IShellLink;
            if (link == null) throw new COMException("Windows could not create a shortcut object.");
            return link;
        }

        static string ReadText(Func<StringBuilder, int, int> get, int capacity = 1024)
        {
            var buffer = new StringBuilder(capacity);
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
            [PreserveSig] int GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, int length);
            [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
            [PreserveSig] int GetArguments([MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, int length);
            [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
            [PreserveSig] int GetHotkey(out ushort hotkey);
            [PreserveSig] int SetHotkey(ushort hotkey);
            [PreserveSig] int GetShowCommand(out int command);
            [PreserveSig] int SetShowCommand(int command);
            [PreserveSig] int GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length, out int index);
            [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath();
            void Resolve();
            [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }

        [ComImport, Guid("45E2B4AE-B1C3-11D0-B92F-00A0C90312E1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkDataList
        {
            [PreserveSig] int AddDataBlock(IntPtr block);
            [PreserveSig] int CopyDataBlock(uint signature, out IntPtr block);
            [PreserveSig] int RemoveDataBlock(uint signature);
            [PreserveSig] int GetFlags(out uint flags);
            [PreserveSig] int SetFlags(uint flags);
        }

        [DllImport("shell32.dll")]
        static extern int SHGetNameFromIDList(IntPtr idList, uint nameKind, out IntPtr name);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern void SHChangeNotify(uint eventId, uint flags, string path, IntPtr unused);
    }
}
