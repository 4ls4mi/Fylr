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

        // True while the registration points at a Fylr copy that exists.
        public static bool IsEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Key(OpenDialog, false) + Server))
                {
                    var path = key == null ? null : key.GetValue("") as string;
                    return path != null && IsFylrFile(path) && File.Exists(path);
                }
            }
            catch (Exception error)
            {
                if (error is System.Security.SecurityException || error is UnauthorizedAccessException || error is IOException) return false;
                throw;
            }
        }

        // Copies the component out of the install folder (programs keep a loaded copy locked, which would otherwise
        // block updates) and registers the copy. Returns false and an explanation when that is not possible.
        public static bool Enable(string installFolder, string version, out string problem)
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
                Directory.CreateDirectory(CopyFolder);
                var copy64 = Path.Combine(CopyFolder, "fylrdlg-" + version + "-x64.dll");
                if (!File.Exists(copy64)) File.Copy(source64, copy64);
                var source32 = Path.Combine(installFolder, "fylrdlg32.dll");
                string copy32 = null;
                if (File.Exists(source32))
                {
                    copy32 = Path.Combine(CopyFolder, "fylrdlg-" + version + "-x86.dll");
                    if (!File.Exists(copy32)) File.Copy(source32, copy32);
                }
                foreach (var clsid in Classes)
                {
                    Register(Key(clsid, false), copy64);
                    if (copy32 != null) Register(Key(clsid, true), copy32);
                    else Unregister(clsid, true);
                }
                RemoveOldCopies(copy64, copy32);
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
            foreach (var clsid in Classes)
            {
                Unregister(clsid, false);
                Unregister(clsid, true);
            }
        }

        static void Register(string key, string dll)
        {
            using (var server = Registry.CurrentUser.CreateSubKey(key + Server))
            {
                server.SetValue("", dll, RegistryValueKind.String);
                server.SetValue("ThreadingModel", "Apartment", RegistryValueKind.String);
            }
        }

        // Only entries that point at a Fylr file are removed; anything else under these keys belongs to someone else.
        static void Unregister(string clsid, bool thirtyTwoBit)
        {
            try
            {
                var key = Key(clsid, thirtyTwoBit);
                using (var server = Registry.CurrentUser.OpenSubKey(key + Server))
                {
                    var path = server == null ? null : server.GetValue("") as string;
                    if (path == null || !IsFylrFile(path)) return;
                }
                Registry.CurrentUser.DeleteSubKeyTree(key, false);
            }
            catch (Exception error)
            {
                if (!(error is System.Security.SecurityException || error is UnauthorizedAccessException || error is IOException || error is ArgumentException)) throw;
            }
        }

        static bool IsFylrFile(string path)
        {
            return path.StartsWith(CopyFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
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
