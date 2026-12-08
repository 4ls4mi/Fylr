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
        const string ChoiceKey = @"Software\Fylr\FolderIntegration";
        const string Clsid = "CLSID";
        const string ThisPc = Clsid + @"\{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        const string LegacyExplorerShortcut = Clsid + @"\{52205FD8-5DFB-447D-801A-D0B52F2E83E1}\shell\opennewwindow\command";
        const string DelegateExecute = "DelegateExecute";
        const string DirectoryClass = "Directory", DriveClass = "Drive";
        const string Verb = "Fylr.OpenFolder";
        const string Owner = "FylrLauncher";
        const string ExplicitOwner = "FylrExplicitFolderLauncher";
        const string Previous = "FylrPreviousDefault";
        const string Created = "FylrCreatedKeys";
        const string ProgrammaticOnly = "ProgrammaticAccessOnly";
        const int CreatedClass = 1, CreatedShell = 2, CreatedClsid = 4;
        const int ShellAssociationsChanged = 0x08000000;
        const uint ShellItemIdList = 0;
        const RegistryValueOptions RawValue = RegistryValueOptions.DoNotExpandEnvironmentNames;
        static readonly string[] Associations = { DirectoryClass, DriveClass, ThisPc };
        static readonly string[] ExplicitVerbs = { "open", "explore" };
        static readonly string[] LegacyFolderRequests = {
            @"Directory\shell\open", @"Directory\shell\explore", @"Drive\shell\open", @"Drive\shell\explore"
        };
        static readonly string[] LegacyExplorerCommands = {
            @"Folder\shell\open\command", @"Folder\shell\explore\command", LegacyExplorerShortcut
        };
        static readonly object MissingDefault = new object();

        internal static bool IsEnabled(string launcher)
        {
            return IsEnabled(Registry.ClassesRoot, launcher);
        }

        internal static bool WantsIntegration(string launcher)
        {
            return WantsIntegration(Registry.CurrentUser, launcher);
        }

        internal static bool HasRegistration(string launcher)
        {
            using (var classes = Registry.CurrentUser.OpenSubKey(Classes))
            {
                if (classes == null) return false;
                if (HasRegistration(classes, launcher)) return true;
                foreach (var association in Associations)
                foreach (var verbName in ExplicitVerbs)
                    using (var verb = classes.OpenSubKey(association + @"\shell\" + verbName))
                        if (verb != null && Matches(verb, ExplicitOwner, launcher)) return true;
                return false;
            }
        }

        internal static Action CaptureRollback(string launcher)
        {
            var rollback = CaptureRollback(Registry.CurrentUser, launcher, useMergedClasses: true);
            return () => WithRegistrationLock(() =>
            {
                try { rollback(); }
                finally { SHChangeNotify(ShellAssociationsChanged, ShellItemIdList, IntPtr.Zero, IntPtr.Zero); }
            });
        }

        internal static Action CaptureRollback(RegistryKey user, string launcher, bool useMergedClasses)
        {
            var previousChoice = ReadChoice(user, launcher);
            var previousDefaults = new HashSet<string>();
            var previousExplicit = new HashSet<string>();
            using (var classes = user.OpenSubKey(Classes))
            {
                if (classes != null)
                foreach (var association in Associations)
                {
                    if (UsesDefaultVerb(useMergedClasses ? Registry.ClassesRoot : classes, association, launcher))
                        previousDefaults.Add(association);
                    foreach (var verbName in ExplicitVerbs)
                    {
                        var path = association + @"\shell\" + verbName;
                        using (var verb = classes.OpenSubKey(path))
                            if (verb != null && Matches(verb, ExplicitOwner, launcher)) previousExplicit.Add(path);
                    }
                }
            }
            return () =>
            {
                try
                {
                    using (var classes = user.OpenSubKey(Classes, true))
                    {
                        if (classes == null) return;
                        foreach (var association in Associations)
                        {
                            if (previousDefaults.Contains(association)) Register(classes, association, launcher);
                            else Restore(classes, association, launcher);
                            foreach (var verbName in ExplicitVerbs)
                            {
                                var path = association + @"\shell\" + verbName;
                                if (!previousExplicit.Contains(path)) RestoreExplicitVerb(classes, association, path, launcher);
                            }
                        }
                        RegisterExplicitVerbs(classes, useMergedClasses ? Registry.ClassesRoot : classes, launcher, previousExplicit.Contains);
                    }
                }
                finally { SaveChoice(user, launcher, previousChoice); }
            };
        }

        internal static bool WantsIntegration(RegistryKey user, string launcher)
        {
            return ReadChoice(user, launcher) ?? HasUserRegistration(user, launcher);
        }

        static bool HasUserRegistration(RegistryKey user, string launcher)
        {
            using (var classes = user.OpenSubKey(Classes))
                return classes != null && HasRegistration(classes, launcher);
        }

        static bool? ReadChoice(RegistryKey user, string launcher)
        {
            using (var choices = user.OpenSubKey(ChoiceKey))
            {
                var enabled = choices == null ? null : choices.GetValue(launcher) as int?;
                return enabled.HasValue ? (bool?)(enabled.Value != 0) : null;
            }
        }

        static void SaveChoice(RegistryKey user, string launcher, bool? enabled)
        {
            using (var choices = enabled.HasValue ? user.CreateSubKey(ChoiceKey) : user.OpenSubKey(ChoiceKey, true))
            {
                if (enabled.HasValue) choices.SetValue(launcher, enabled.Value ? 1 : 0, RegistryValueKind.DWord);
                else if (choices != null) choices.DeleteValue(launcher, false);
            }
        }

        internal static bool IsEnabled(RegistryKey classes, string launcher)
        {
            foreach (var association in Associations)
                if (!UsesDefaultVerb(classes, association, launcher)) return false;
            return true;
        }

        static bool UsesDefaultVerb(RegistryKey classes, string association, string launcher)
        {
            using (var shell = classes.OpenSubKey(association + @"\shell"))
            {
                if (shell == null || !IsDefault(shell)) return false;
                using (var verb = shell.OpenSubKey(Verb))
                using (var command = shell.OpenSubKey(Verb + @"\command"))
                    return verb != null && command != null && Owns(verb, launcher) && !HasAlternateHandler(verb) &&
                        !HasValue(verb, "LegacyDisable") && !HasValue(verb, ProgrammaticOnly) &&
                        UsesCommand(command, Command(association, launcher));
            }
        }

        internal static void SetEnabled(string launcher, bool enabled)
        {
            WithRegistrationLock(() =>
            {
                try { SetUserIntegration(Registry.CurrentUser, launcher, enabled, useMergedClasses: true); }
                finally { SHChangeNotify(ShellAssociationsChanged, ShellItemIdList, IntPtr.Zero, IntPtr.Zero); }
            });
        }

        internal static void SetUserIntegration(RegistryKey user, string launcher, bool enabled)
        {
            SetUserIntegration(user, launcher, enabled, useMergedClasses: false);
        }

        static void SetUserIntegration(RegistryKey user, string launcher, bool enabled, bool useMergedClasses)
        {
            using (var classes = enabled ? user.CreateSubKey(Classes) : user.OpenSubKey(Classes, true))
                if (classes != null) SetEnabled(classes, useMergedClasses ? Registry.ClassesRoot : classes, launcher, enabled);
            SaveChoice(user, launcher, enabled);
        }

        internal static void Upgrade(string launcher)
        {
            WithRegistrationLock(() =>
            {
                try { Upgrade(Registry.CurrentUser, launcher, useMergedClasses: true); }
                finally { SHChangeNotify(ShellAssociationsChanged, ShellItemIdList, IntPtr.Zero, IntPtr.Zero); }
            });
        }

        internal static void Upgrade(RegistryKey user, string launcher)
        {
            Upgrade(user, launcher, useMergedClasses: false);
        }

        static void Upgrade(RegistryKey user, string launcher, bool useMergedClasses)
        {
            using (var classes = user.OpenSubKey(Classes, true))
            {
                if (classes == null) return;
                try
                {
                    // Remember older opt-ins before removing legacy commands. Leave selected defaults as found.
                    if (!ReadChoice(user, launcher).HasValue && HasRegistration(classes, launcher))
                        SaveChoice(user, launcher, true);
                }
                finally { RestoreLegacyCommands(classes, launcher); }
                // A repair or update may extend an active opt-in, but never overrides a change
                // the user or another application already made to a default.
                var effectiveClasses = useMergedClasses ? Registry.ClassesRoot : classes;
                if (ReadChoice(user, launcher) == true && IsEnabled(effectiveClasses, launcher))
                    RegisterExplicitVerbs(classes, effectiveClasses, launcher, _ => true);
                else
                    RestoreExplicitVerbs(classes, launcher);
            }
        }

        static void WithRegistrationLock(Action change)
        {
            using (var gate = new Mutex(false, @"Local\FylrFolderAssociation"))
            {
                bool entered;
                try { entered = gate.WaitOne(TimeSpan.FromSeconds(5)); }
                catch (AbandonedMutexException) { entered = true; }
                if (!entered) throw new IOException("Another Fylr window is changing this setting.");
                try { change(); }
                finally { gate.ReleaseMutex(); }
            }
        }

        internal static bool HasRegistration(RegistryKey classes, string launcher)
        {
            foreach (var association in Associations)
                using (var verb = classes.OpenSubKey(association + @"\shell\" + Verb))
                    if (verb != null && Owns(verb, launcher)) return true;
            foreach (var path in LegacyFolderRequests)
                using (var verb = classes.OpenSubKey(path))
                    if (verb != null && Owns(verb, launcher)) return true;
            foreach (var path in LegacyExplorerCommands)
                using (var command = classes.OpenSubKey(path))
                    if (command != null && Owns(command, launcher)) return true;
            return false;
        }

        internal static void SetEnabled(RegistryKey classes, string launcher, bool enabled)
        {
            SetEnabled(classes, classes, launcher, enabled);
        }

        static void SetEnabled(RegistryKey classes, RegistryKey effectiveClasses, string launcher, bool enabled)
        {
            RestoreLegacyCommands(classes, launcher);
            if (!enabled)
            {
                RestoreExplicitVerbs(classes, launcher);
                foreach (var association in Associations) Restore(classes, association, launcher);
                return;
            }

            var changed = new List<string>();
            try
            {
                foreach (var association in Associations)
                    if (Register(classes, association, launcher)) changed.Add(association);
                RegisterExplicitVerbs(classes, effectiveClasses, launcher, _ => true);
            }
            catch
            {
                foreach (var association in changed) Restore(classes, association, launcher);
                throw;
            }
        }

        static void RegisterExplicitVerbs(RegistryKey classes, RegistryKey effectiveClasses, string launcher,
            Predicate<string> include)
        {
            var added = new List<KeyValuePair<string, string>>();
            try
            {
                foreach (var association in Associations)
                foreach (var verbName in ExplicitVerbs)
                {
                    var path = association + @"\shell\" + verbName;
                    if (!include(path)) continue;
                    using (var own = classes.OpenSubKey(path))
                    using (var existing = ReferenceEquals(effectiveClasses, classes) ? null : effectiveClasses.OpenSubKey(path))
                        if (own != null || existing != null) continue;

                    using (var verb = classes.CreateSubKey(path))
                    {
                        if (verb.ValueCount != 0 || verb.SubKeyCount != 0) continue;
                        verb.SetValue(ExplicitOwner, launcher, RegistryValueKind.String);
                        added.Add(new KeyValuePair<string, string>(association, path));
                        verb.SetValue(ProgrammaticOnly, "", RegistryValueKind.String);
                        using (var command = verb.CreateSubKey("command"))
                        {
                            command.SetValue("", Command(association, launcher), RegistryValueKind.String);
                            // Stop a per-value lookup from inheriting Folder's Explorer delegate.
                            command.SetValue(DelegateExecute, "", RegistryValueKind.String);
                        }
                    }
                }
            }
            catch
            {
                foreach (var verb in added) RestoreExplicitVerb(classes, verb.Key, verb.Value, launcher);
                throw;
            }
        }

        static void RestoreExplicitVerbs(RegistryKey classes, string launcher)
        {
            foreach (var association in Associations)
            foreach (var verbName in ExplicitVerbs)
                RestoreExplicitVerb(classes, association, association + @"\shell\" + verbName, launcher);
        }

        static void RestoreExplicitVerb(RegistryKey classes, string association, string path, string launcher)
        {
            using (var verb = classes.OpenSubKey(path, true))
            {
                if (verb == null || !Matches(verb, ExplicitOwner, launcher) || HasAlternateHandler(verb)) return;
                using (var command = verb.OpenSubKey("command", true))
                {
                    if (command != null)
                    {
                        if (HasAlternateHandler(command) || !MissingOrMatches(command, "", Command(association, launcher))) return;
                        command.DeleteValue("", false);
                        if (Matches(command, DelegateExecute, "")) command.DeleteValue(DelegateExecute, false);
                    }
                }
                verb.DeleteValue(ExplicitOwner, false);
                if (Matches(verb, ProgrammaticOnly, "")) verb.DeleteValue(ProgrammaticOnly, false);
                DeleteEmptyKey(verb, "command");
            }
            DeleteEmptyKey(classes, path);
        }

        static void RestoreLegacyCommands(RegistryKey classes, string launcher)
        {
            // Generic Folder verbs also cover virtual Windows locations such as Control Panel.
            foreach (var path in LegacyExplorerCommands) RestoreLegacyExplorerCommand(classes, path, launcher);
            foreach (var path in LegacyFolderRequests) RestoreLegacyFolderRequest(classes, path, launcher);
        }

        static void RestoreLegacyExplorerCommand(RegistryKey classes, string path, string launcher)
        {
            using (var command = classes.OpenSubKey(path, true))
            {
                if (command != null)
                {
                    var legacyCommand = "\"" + launcher +
                        (path == LegacyExplorerShortcut ? "\" --show" : "\" --shell-folder \"%1\\.\"");
                    if (!Owns(command, launcher) || !MissingOrMatches(command, "", legacyCommand)) return;
                    command.DeleteValue("", false);
                    if (Matches(command, DelegateExecute, "")) command.DeleteValue(DelegateExecute, false);
                    command.DeleteValue(Owner, false);
                }
            }
            PruneLegacyBranch(classes, path);
        }

        static void RestoreLegacyFolderRequest(RegistryKey classes, string path, string launcher)
        {
            using (var verb = classes.OpenSubKey(path, true))
            {
                if (verb != null)
                {
                    if (!Owns(verb, launcher)) return;
                    using (var command = verb.OpenSubKey("command", true))
                    {
                        if (command != null && !MissingOrMatches(command, "", Command(DirectoryClass, launcher))) return;
                        if (command != null) command.DeleteValue("", false);
                    }
                    verb.DeleteValue(Owner, false);
                    if (Matches(verb, ProgrammaticOnly, "")) verb.DeleteValue(ProgrammaticOnly, false);
                }
            }
            PruneLegacyBranch(classes, path + @"\command");
        }

        static void PruneLegacyBranch(RegistryKey classes, string path)
        {
            while (path.Length > 0 && path != Clsid && DeleteEmptyKey(classes, path))
            {
                var separator = path.LastIndexOf('\\');
                path = separator < 0 ? "" : path.Substring(0, separator);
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
                using (var verb = shell.OpenSubKey(Verb, true))
                {
                    if (verb == null || !CanManage(verb, association, launcher)) return;
                    created = verb.GetValue(Created) as int? ?? 0;
                    if (IsDefault(shell))
                    {
                        var previous = verb.GetValue(Previous, null, RawValue);
                        if (previous == null) shell.DeleteValue("", false);
                        else shell.SetValue("", previous, verb.GetValueKind(Previous));
                    }
                    using (var command = verb.OpenSubKey("command", true))
                        if (command != null) command.DeleteValue("", false);
                    verb.DeleteValue(Owner, false);
                    verb.DeleteValue(Created, false);
                    verb.DeleteValue(Previous, false);
                    if (Matches(verb, "MUIVerb", "Open in Fylr")) verb.DeleteValue("MUIVerb", false);
                    if (Matches(verb, "Icon", "\"" + launcher + "\",0")) verb.DeleteValue("Icon", false);
                }
                DeleteEmptyKey(shell, Verb + @"\command");
                DeleteEmptyKey(shell, Verb);
            }
            Prune(classes, association, created);
        }

        static void Prune(RegistryKey classes, string association, int created)
        {
            if ((created & CreatedShell) != 0) DeleteEmptyKey(classes, association + @"\shell");
            if ((created & CreatedClass) != 0) DeleteEmptyKey(classes, association);
            if (association == ThisPc && (created & CreatedClsid) != 0) DeleteEmptyKey(classes, Clsid);
        }

        static bool DeleteEmptyKey(RegistryKey classes, string path)
        {
            using (var key = classes.OpenSubKey(path))
            {
                if (key == null) return true;
                if (key.SubKeyCount != 0 || key.ValueCount != 0) return false;
            }
            classes.DeleteSubKey(path, false);
            return true;
        }

        static bool CanManage(RegistryKey verb, string association, string launcher)
        {
            if (!Owns(verb, launcher) || HasAlternateHandler(verb)) return false;
            using (var command = verb.OpenSubKey("command"))
                return command == null || (!HasAlternateHandler(command) && MissingOrMatches(command, "", Command(association, launcher)));
        }

        static bool UsesCommand(RegistryKey command, string target)
        {
            return Matches(command, "", target) && !HasAlternateHandler(command);
        }

        static bool HasAlternateHandler(RegistryKey key)
        {
            if (!MissingOrMatches(key, DelegateExecute, "") || !MissingOrMatches(key, "ExplorerCommandHandler", "")) return true;
            using (var dropTarget = key.OpenSubKey("DropTarget"))
            using (var dde = key.OpenSubKey("ddeexec"))
                return dropTarget != null || dde != null;
        }

        static bool HasValue(RegistryKey key, string name)
        {
            return !ReferenceEquals(key.GetValue(name, MissingDefault, RawValue), MissingDefault);
        }

        static bool MissingOrMatches(RegistryKey key, string name, string expected)
        {
            var value = key.GetValue(name, MissingDefault, RawValue);
            return ReferenceEquals(value, MissingDefault) || SameValue(value, expected);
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
            return SameValue(key.GetValue(name, null, RawValue) ?? MissingDefault, expected);
        }

        static bool SameValue(object value, string expected)
        {
            return string.Equals(value as string, expected, StringComparison.OrdinalIgnoreCase);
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
