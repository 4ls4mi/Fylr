using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace Fylr
{
    // The desktop app and the uninstaller share ownership of the same shell verb.
    internal static class FolderAssociation
    {
        const string Classes = @"Software\Classes";
        const string Clsid = "CLSID";
        const string ThisPc = Clsid + @"\{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        const string DirectoryClass = "Directory", DriveClass = "Drive";
        const string Verb = "Fylr.OpenFolder";
        const string Owner = "FylrLauncher";
        const string Previous = "FylrPreviousDefault";
        const string Created = "FylrCreatedKeys";
        const int CreatedClass = 1, CreatedShell = 2, CreatedClsid = 4;
        const int ShellAssociationsChanged = 0x08000000;
        const uint ShellItemIdList = 0;
        const RegistryValueOptions RawValue = RegistryValueOptions.DoNotExpandEnvironmentNames;
        static readonly string[] Associations = { DirectoryClass, DriveClass, ThisPc };
        static readonly object MissingDefault = new object();

        internal static bool IsEnabled(string launcher)
        {
            using (var classes = Registry.CurrentUser.OpenSubKey(Classes))
                return classes != null && IsEnabled(classes, launcher);
        }

        internal static bool IsEnabled(RegistryKey classes, string launcher)
        {
            foreach (var association in Associations)
                if (!IsEnabled(classes, association, launcher)) return false;
            return true;
        }

        static bool IsEnabled(RegistryKey classes, string association, string launcher)
        {
            using (var shell = classes.OpenSubKey(association + @"\shell"))
            {
                if (shell == null || !IsDefault(shell)) return false;
                using (var verb = shell.OpenSubKey(Verb))
                using (var command = shell.OpenSubKey(Verb + @"\command"))
                    return verb != null && Owns(verb, launcher) && command != null &&
                        Matches(command, "", Command(association, launcher));
            }
        }

        internal static void SetEnabled(string launcher, bool enabled)
        {
            MutateClasses(enabled, classes => HasManagedVerb(classes, launcher),
                classes => SetEnabled(classes, launcher, enabled));
        }

        internal static void Upgrade(string launcher)
        {
            MutateClasses(false, classes => CanUpgrade(classes, launcher), classes => Upgrade(classes, launcher));
        }

        internal static void Upgrade(RegistryKey classes, string launcher)
        {
            if (CanUpgrade(classes, launcher)) Register(classes, ThisPc, launcher);
        }

        static bool CanUpgrade(RegistryKey classes, string launcher)
        {
            if (!IsEnabled(classes, DirectoryClass, launcher) || !IsEnabled(classes, DriveClass, launcher)) return false;
            using (var shell = classes.OpenSubKey(ThisPc + @"\shell"))
            {
                if (shell == null) return true;
                if (Array.IndexOf(shell.GetValueNames(), "") >= 0) return false;
                using (var verb = shell.OpenSubKey(Verb))
                    return verb == null || CanManage(verb, ThisPc, launcher);
            }
        }

        static void MutateClasses(bool create, Func<RegistryKey, bool> canChange, Action<RegistryKey> change)
        {
            using (var gate = new Mutex(false, @"Local\FylrFolderAssociation"))
            {
                bool entered;
                try { entered = gate.WaitOne(TimeSpan.FromSeconds(5)); }
                catch (AbandonedMutexException) { entered = true; }
                if (!entered) throw new IOException("Another Fylr window is changing this setting.");
                try
                {
                    if (!create)
                    {
                        using (var existing = Registry.CurrentUser.OpenSubKey(Classes))
                            if (existing == null || !canChange(existing)) return;
                    }
                    using (var classes = create ? Registry.CurrentUser.CreateSubKey(Classes) : Registry.CurrentUser.OpenSubKey(Classes, true))
                    {
                        if (classes == null) return;
                        try { change(classes); }
                        finally { SHChangeNotify(ShellAssociationsChanged, ShellItemIdList, IntPtr.Zero, IntPtr.Zero); }
                    }
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        static bool HasManagedVerb(RegistryKey classes, string launcher)
        {
            foreach (var association in Associations)
            {
                using (var verb = classes.OpenSubKey(association + @"\shell\" + Verb))
                    if (verb != null && CanManage(verb, association, launcher)) return true;
            }
            return false;
        }

        internal static void SetEnabled(RegistryKey classes, string launcher, bool enabled)
        {
            if (!enabled)
            {
                foreach (var association in Associations) Restore(classes, association, launcher);
                return;
            }

            var changed = new List<string>();
            try
            {
                foreach (var association in Associations)
                    if (Register(classes, association, launcher)) changed.Add(association);
            }
            catch
            {
                foreach (var association in changed) Restore(classes, association, launcher);
                throw;
            }
        }

        static bool Register(RegistryKey classes, string association, string launcher)
        {
            int created = 0;
            bool repair = false;
            var backup = MissingDefault;
            var backupKind = RegistryValueKind.Unknown;
            var shellPath = association + @"\shell";
            var launchCommand = Command(association, launcher);

            if (association == ThisPc)
            {
                using (var clsidRoot = classes.OpenSubKey(Clsid))
                    if (clsidRoot == null) created |= CreatedClsid;
            }
            using (var associationKey = classes.OpenSubKey(association))
            using (var shell = classes.OpenSubKey(shellPath))
            {
                if (associationKey == null) created |= CreatedClass;
                if (shell == null) created |= CreatedShell;
                if (shell != null)
                {
                    using (var verb = shell.OpenSubKey(Verb))
                    {
                        if (verb != null)
                        {
                            if (!CanManage(verb, association, launcher))
                                throw new IOException("Fylr’s shell command is already in use.");
                            if (IsDefault(shell))
                            {
                                using (var command = verb.OpenSubKey("command"))
                                    if (command != null && Matches(command, "", launchCommand)) return false;
                                repair = true;
                            }
                            created = verb.GetValue(Created) as int? ?? created;
                        }
                    }
                    if (!repair && Array.IndexOf(shell.GetValueNames(), "") >= 0)
                    {
                        backup = shell.GetValue("", null, RawValue) ?? MissingDefault;
                        backupKind = shell.GetValueKind("");
                        if (ReferenceEquals(backup, MissingDefault) || backupKind == RegistryValueKind.Unknown || backupKind == RegistryValueKind.None)
                            throw new IOException("Windows uses a shell default that Fylr cannot restore.");
                    }
                }
            }

            if (repair)
            {
                using (var command = classes.CreateSubKey(shellPath + @"\" + Verb + @"\command"))
                    command.SetValue("", launchCommand, RegistryValueKind.String);
                return false;
            }

            try
            {
                using (var shell = classes.CreateSubKey(shellPath))
                using (var verb = shell.CreateSubKey(Verb))
                {
                    verb.SetValue(Owner, launcher, RegistryValueKind.String);
                    verb.SetValue(Created, created, RegistryValueKind.DWord);
                    if (!ReferenceEquals(backup, MissingDefault)) verb.SetValue(Previous, backup, backupKind);
                    else verb.DeleteValue(Previous, false);
                    verb.SetValue("MUIVerb", "Open in Fylr", RegistryValueKind.String);
                    verb.SetValue("Icon", "\"" + launcher + "\",0", RegistryValueKind.String);
                    using (var command = verb.CreateSubKey("command"))
                        command.SetValue("", launchCommand, RegistryValueKind.String);
                    shell.SetValue("", Verb, RegistryValueKind.String);
                }
            }
            catch
            {
                Restore(classes, association, launcher);
                Prune(classes, association, created);
                throw;
            }
            return true;
        }

        static void Restore(RegistryKey classes, string association, string launcher)
        {
            var created = 0;
            using (var shell = classes.OpenSubKey(association + @"\shell", true))
            {
                if (shell == null) return;
                using (var verb = shell.OpenSubKey(Verb))
                {
                    if (verb == null || !CanManage(verb, association, launcher)) return;
                    created = verb.GetValue(Created) as int? ?? 0;
                    if (IsDefault(shell))
                    {
                        var previous = verb.GetValue(Previous, null, RawValue);
                        if (previous == null) shell.DeleteValue("", false);
                        else shell.SetValue("", previous, verb.GetValueKind(Previous));
                    }
                }
                shell.DeleteSubKeyTree(Verb, false);
            }
            Prune(classes, association, created);
        }

        static void Prune(RegistryKey classes, string association, int created)
        {
            if ((created & CreatedShell) != 0) DeleteEmptyKey(classes, association + @"\shell");
            if ((created & CreatedClass) != 0) DeleteEmptyKey(classes, association);
            if (association == ThisPc && (created & CreatedClsid) != 0) DeleteEmptyKey(classes, Clsid);
        }

        static void DeleteEmptyKey(RegistryKey classes, string path)
        {
            using (var key = classes.OpenSubKey(path))
                if (key == null || key.SubKeyCount != 0 || key.ValueCount != 0) return;
            classes.DeleteSubKey(path, false);
        }

        static bool CanManage(RegistryKey verb, string association, string launcher)
        {
            if (!Owns(verb, launcher)) return false;
            using (var command = verb.OpenSubKey("command"))
            {
                var value = command == null ? null : command.GetValue("", null, RawValue);
                return value == null || string.Equals(value as string, Command(association, launcher), StringComparison.OrdinalIgnoreCase);
            }
        }

        static bool Owns(RegistryKey verb, string launcher)
        {
            return Matches(verb, Owner, launcher);
        }

        static bool IsDefault(RegistryKey shell)
        {
            return Matches(shell, "", Verb);
        }

        static bool Matches(RegistryKey key, string name, string expected)
        {
            return string.Equals(key.GetValue(name, null, RawValue) as string, expected, StringComparison.OrdinalIgnoreCase);
        }

        static string Command(string association, string launcher)
        {
            if (association == ThisPc) return "\"" + launcher + "\" --show --this-pc";
            // The dot keeps a drive root's trailing backslash from escaping the closing argument quote.
            return "\"" + launcher + "\" --show \"%1\\.\"";
        }

        [DllImport("Shell32.dll")]
        static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
    }
}
