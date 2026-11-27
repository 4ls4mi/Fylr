using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Fylr
{
    internal static class WindowsDefaultApps
    {
        internal const string SettingsUri = "ms-settings:defaultapps?registeredAppUser=Fylr";
        const string RegisteredApps = @"Software\RegisteredApplications";
        const string Capabilities = @"Software\Fylr\Capabilities";
        const string ZipClass = @"Software\Classes\Fylr.ZipArchive";
        const string ZipProgId = "Fylr.ZipArchive";
        const string ZipOpenWith = @"Software\Classes\.zip\OpenWithProgids";
        const string LauncherValue = "FylrLauncher";

        internal static void Register(string launcher)
        {
            Register(Registry.CurrentUser, launcher);
            NotifyShell();
        }

        internal static void Register(RegistryKey user, string launcher)
        {
            using (var apps = user.CreateSubKey(RegisteredApps))
            {
                var registered = apps.GetValue("Fylr");
                if (registered != null && !Same(registered, Capabilities))
                    throw new IOException("Another application uses the Fylr name in Windows Default apps.");
                VerifyOwnership(user, Capabilities, launcher);
                VerifyOwnership(user, ZipClass, launcher);

                using (var archive = user.CreateSubKey(ZipClass))
                {
                    archive.SetValue(LauncherValue, launcher);
                    archive.SetValue("", "ZIP archive");
                    using (var icon = archive.CreateSubKey("DefaultIcon"))
                        icon.SetValue("", Quote(launcher) + ",0");
                    using (var command = archive.CreateSubKey(@"shell\open\command"))
                        command.SetValue("", Quote(launcher) + " --open-zip \"%1\"");
                }
                using (var openWith = user.CreateSubKey(ZipOpenWith))
                    openWith.SetValue(ZipProgId, new byte[0], RegistryValueKind.None);
                using (var capabilities = user.CreateSubKey(Capabilities))
                {
                    capabilities.SetValue(LauncherValue, launcher);
                    capabilities.SetValue("ApplicationName", "Fylr");
                    capabilities.SetValue("ApplicationDescription", "Browse and extract ZIP archives with Fylr.");
                    capabilities.SetValue("ApplicationIcon", Quote(launcher) + ",0");
                    using (var extensions = capabilities.CreateSubKey("FileAssociations"))
                        extensions.SetValue(".zip", ZipProgId);
                }
                apps.SetValue("Fylr", Capabilities);
            }
        }

        internal static void Unregister(string launcher)
        {
            Unregister(Registry.CurrentUser, launcher);
            NotifyShell();
        }

        internal static void Unregister(RegistryKey user, string launcher)
        {
            if (IsOwned(user, Capabilities, launcher))
            {
                using (var apps = user.OpenSubKey(RegisteredApps, true))
                    if (apps != null && Same(apps.GetValue("Fylr") ?? "", Capabilities)) apps.DeleteValue("Fylr", false);
                user.DeleteSubKeyTree(Capabilities, false);
            }
            if (IsOwned(user, ZipClass, launcher))
            {
                using (var openWith = user.OpenSubKey(ZipOpenWith, true))
                    if (openWith != null) openWith.DeleteValue(ZipProgId, false);
                user.DeleteSubKeyTree(ZipClass, false);
            }
        }

        static void VerifyOwnership(RegistryKey user, string path, string launcher)
        {
            using (var key = user.OpenSubKey(path))
                if (key != null && !Same(key.GetValue(LauncherValue) ?? "", launcher))
                    throw new IOException("A Fylr association is already registered by another installation.");
        }

        static bool IsOwned(RegistryKey user, string path, string launcher)
        {
            using (var key = user.OpenSubKey(path))
                return key != null && Same(key.GetValue(LauncherValue) ?? "", launcher);
        }

        static string Quote(string value) { return "\"" + value + "\""; }

        static bool Same(object value, string expected)
        {
            return string.Equals(value as string, expected, StringComparison.OrdinalIgnoreCase);
        }

        static void NotifyShell() { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); }

        [DllImport("Shell32.dll")]
        static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
    }
}
