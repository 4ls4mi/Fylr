using System;
using System.IO;
using Microsoft.Win32;

namespace Fylr
{
    // Registers (or removes) Fylr's stand-in for the Windows Open and Save dialogs for the current user.
    //
    // Windows creates these dialogs by looking up two COM classes. A per-user entry under HKCU takes priority over the
    // machine-wide one, so while it exists every program of this user that asks Windows for a file dialog gets Fylr's
    // fylrdlg.dll, which hands the request to Fylr and falls back to the real Windows dialog whenever Fylr is not
    // running. Nothing in Windows is modified: deleting the two HKCU keys restores the original behaviour exactly.
    //
    // The file is written in the C# 5 subset because the uninstaller (built with the .NET Framework compiler) removes the
    // registration with this same code.
    internal static class ShellDialogReplacement
    {
        const string OpenDialog = "{DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7}";
        const string SaveDialog = "{C0B4E2F3-BA21-4773-8DBA-335EC946EB8B}";
        const string Server = @"\InprocServer32";

        static string[] Classes { get { return new[] { OpenDialog, SaveDialog }; } }

        static string CopyFolder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fylr", "dialog"); }
        }

        static string Key(string clsid, bool thirtyTwoBit)
        {
            return @"Software\Classes\" + (thirtyTwoBit ? @"WOW6432Node\" : "") + @"CLSID\" + clsid;
        }

        public static bool IsEnabled(string installFolder)
        {
            var user = Registry.CurrentUser;
            var has32BitComponent = File.Exists(Path.Combine(installFolder, "fylrdlg32.dll"));
            foreach (var clsid in Classes)
                if (!IsRegistered(user, clsid, false, true) || (has32BitComponent && !IsRegistered(user, clsid, true, true))) return false;
            return true;
        }

        public static bool HasRegistration()
        {
            var user = Registry.CurrentUser;
            foreach (var clsid in Classes)
                if (IsRegistered(user, clsid, false, false) || IsRegistered(user, clsid, true, false)) return true;
            return false;
        }

        public static Action CaptureRollback()
        {
            return CaptureRollback(Registry.CurrentUser);
        }

        internal static Action CaptureRollback(RegistryKey user)
        {
            var paths = new string[Classes.Length, 2];
            var classes = Classes;
            for (var i = 0; i < classes.Length; i++)
            for (var bitness = 0; bitness < 2; bitness++)
            {
                using (var server = user.OpenSubKey(Key(classes[i], bitness == 1) + Server))
                {
                    var path = server == null ? null : server.GetValue("") as string;
                    if (path != null && IsFylrFile(path)) paths[i, bitness] = path;
                }
            }
            return () =>
            {
                for (var i = 0; i < classes.Length; i++)
                for (var bitness = 0; bitness < 2; bitness++)
                {
                    var path = paths[i, bitness];
                    if (path == null) Unregister(user, classes[i], bitness == 1);
                    else Register(user, classes[i], bitness == 1, path);
                }
            };
        }

        static bool IsRegistered(RegistryKey user, string clsid, bool thirtyTwoBit, bool requireFile)
        {
            using (var server = user.OpenSubKey(Key(clsid, thirtyTwoBit) + Server))
            {
                var path = server == null ? null : server.GetValue("") as string;
                return path != null && IsFylrFile(path) && (!requireFile || File.Exists(path));
            }
        }

        static void EnsureAvailable(RegistryKey user, string clsid, bool thirtyTwoBit)
        {
            using (var server = user.OpenSubKey(Key(clsid, thirtyTwoBit) + Server))
                if (server != null && server.GetValue("") != null && !IsRegistered(user, clsid, thirtyTwoBit, false))
                    throw new IOException("Another app already handles a Windows file dialog for this user.");
        }

        // Copies the component out of the install folder (programs keep a loaded copy locked, which would otherwise
        // block updates) and registers the copy. Returns false and an explanation when that is not possible.
        public static bool Enable(string installFolder, string version, out string problem, bool removeOldCopies)
        {
            problem = null;
            try
            {
                var source64 = Path.Combine(installFolder, "fylrdlg.dll");
                if (!File.Exists(source64))
                {
                    problem = "The file dialog component is not part of this copy of Fylr.";
                    return false;
                }
                var source32 = Path.Combine(installFolder, "fylrdlg32.dll");
                var has32BitComponent = File.Exists(source32);
                var user = Registry.CurrentUser;
                foreach (var clsid in Classes)
                {
                    EnsureAvailable(user, clsid, false);
                    if (has32BitComponent) EnsureAvailable(user, clsid, true);
                }
                Directory.CreateDirectory(CopyFolder);
                var copy64 = Path.Combine(CopyFolder, "fylrdlg-" + version + "-x64.dll");
                if (!File.Exists(copy64)) File.Copy(source64, copy64);
                string copy32 = null;
                if (has32BitComponent)
                {
                    copy32 = Path.Combine(CopyFolder, "fylrdlg-" + version + "-x86.dll");
                    if (!File.Exists(copy32)) File.Copy(source32, copy32);
                }
                foreach (var clsid in Classes)
                {
                    Register(user, clsid, false, copy64);
                    if (copy32 != null) Register(user, clsid, true, copy32);
                    else Unregister(user, clsid, true);
                }
                if (removeOldCopies) RemoveOldCopies(copy64, copy32);
                return true;
            }
            catch (Exception error)
            {
                if (error is IOException || error is UnauthorizedAccessException || error is System.Security.SecurityException)
                {
                    problem = error.Message;
                    return false;
                }
                throw;
            }
        }

        // Removes the registration. Programs that already loaded the component keep working until they close.
        public static void Disable()
        {
            var user = Registry.CurrentUser;
            foreach (var clsid in Classes)
            {
                Unregister(user, clsid, false);
                Unregister(user, clsid, true);
            }
        }

        static void Register(RegistryKey user, string clsid, bool thirtyTwoBit, string dll)
        {
            EnsureAvailable(user, clsid, thirtyTwoBit);
            using (var server = user.CreateSubKey(Key(clsid, thirtyTwoBit) + Server))
            {
                server.SetValue("", dll, RegistryValueKind.String);
                server.SetValue("ThreadingModel", "Apartment", RegistryValueKind.String);
            }
        }

        // Only entries that point at a Fylr file are removed; anything else under these keys belongs to someone else.
        static void Unregister(RegistryKey user, string clsid, bool thirtyTwoBit)
        {
            if (!IsRegistered(user, clsid, thirtyTwoBit, false)) return;
            var key = Key(clsid, thirtyTwoBit);
            using (var server = user.OpenSubKey(key + Server, true))
            {
                if (server == null) return;
                var path = server.GetValue("") as string;
                if (path == null || !IsFylrFile(path)) return;
                server.DeleteValue("", false);
                if (string.Equals(server.GetValue("ThreadingModel") as string, "Apartment", StringComparison.OrdinalIgnoreCase))
                    server.DeleteValue("ThreadingModel", false);
            }
            DeleteEmptyKey(user, key + Server);
            DeleteEmptyKey(user, key);
        }

        static void DeleteEmptyKey(RegistryKey user, string path)
        {
            using (var key = user.OpenSubKey(path))
                if (key == null || key.SubKeyCount != 0 || key.ValueCount != 0) return;
            user.DeleteSubKey(path, false);
        }

        static bool IsFylrFile(string path)
        {
            return path.StartsWith(CopyFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetDirectoryName(path), CopyFolder, StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(path).StartsWith("fylrdlg-", StringComparison.OrdinalIgnoreCase);
        }

        // Earlier versions' copies are deleted when nothing has them loaded any more; the others are tried again next time.
        static void RemoveOldCopies(string keep64, string keep32)
        {
            foreach (var file in Directory.GetFiles(CopyFolder, "fylrdlg-*.dll"))
            {
                if (string.Equals(file, keep64, StringComparison.OrdinalIgnoreCase) ||
                    (keep32 != null && string.Equals(file, keep32, StringComparison.OrdinalIgnoreCase))) continue;
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
