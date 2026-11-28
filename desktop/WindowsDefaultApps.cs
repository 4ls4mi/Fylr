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
        const string ExecutableApp = @"Software\Classes\Applications\Fylr.exe";
        const string OpenCommand = @"shell\open\command";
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
                    using (var command = archive.CreateSubKey(OpenCommand))
                        command.SetValue("", ZipCommand(launcher));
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
                RegisterExecutable(user, launcher);
            }
        }

        internal static void Unregister(string launcher)
        {
            Unregister(Registry.CurrentUser, launcher);
            NotifyShell();
        }

        internal static void Unregister(RegistryKey user, string launcher)
        {
            UnregisterExecutable(user, launcher);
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

        static void RegisterExecutable(RegistryKey user, string launcher)
        {
            using (var existing = user.OpenSubKey(ExecutableApp))
                if (existing != null && !Same(existing.GetValue(LauncherValue) ?? "", launcher)) return;
            using (var app = user.CreateSubKey(ExecutableApp))
            {
                app.SetValue(LauncherValue, launcher);
                app.SetValue("FriendlyAppName", "Fylr");
                using (var supported = app.CreateSubKey("SupportedTypes"))
                    supported.SetValue(".zip", "");
                using (var command = app.CreateSubKey(OpenCommand))
                    command.SetValue("", ZipCommand(launcher));
            }
        }

        static void UnregisterExecutable(RegistryKey user, string launcher)
        {
            using (var app = user.OpenSubKey(ExecutableApp, true))
            {
                if (app == null || !Same(app.GetValue(LauncherValue) ?? "", launcher)) return;
                app.DeleteValue(LauncherValue, false);
                RemoveMatchingValue(app, "FriendlyAppName", "Fylr");
                using (var supported = app.OpenSubKey("SupportedTypes", true))
                    if (supported != null) RemoveMatchingValue(supported, ".zip", "");
                using (var command = app.OpenSubKey(OpenCommand, true))
                    if (command != null) RemoveMatchingValue(command, "", ZipCommand(launcher));
                DeleteEmptyKey(app, "SupportedTypes");
                DeleteEmptyKey(app, OpenCommand);
                DeleteEmptyKey(app, @"shell\open");
                DeleteEmptyKey(app, "shell");
            }
            DeleteEmptyKey(user, ExecutableApp);
        }

        static void RemoveMatchingValue(RegistryKey key, string name, string expected)
        {
            var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value != null && Same(value, expected)) key.DeleteValue(name, false);
        }

        static void DeleteEmptyKey(RegistryKey root, string path)
        {
            using (var key = root.OpenSubKey(path))
                if (key == null || key.SubKeyCount != 0 || key.ValueCount != 0) return;
            root.DeleteSubKey(path, false);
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
        static string ZipCommand(string launcher) { return Quote(launcher) + " --open-zip \"%1\""; }

        static bool Same(object value, string expected)
        {
            return string.Equals(value as string, expected, StringComparison.OrdinalIgnoreCase);
        }

        static void NotifyShell() { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); }

        [DllImport("Shell32.dll")]
        static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
    }
}
