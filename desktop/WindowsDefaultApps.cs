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
        const string LibraryClass = @"Software\Classes\Fylr.WindowsLibrary";
        const string LibraryProgId = "Fylr.WindowsLibrary";
        const string LibraryOpenWith = @"Software\Classes\.library-ms\OpenWithProgids";
        const string ExecutableApp = @"Software\Classes\Applications\Fylr.exe";
        const string OpenCommand = @"shell\open\command";
        const string LauncherValue = "FylrLauncher";

        const string ZipIconName = "zip-archive";
        const string LibraryIconName = "windows-library";

        internal static void Register(string launcher)
        {
            Register(Registry.CurrentUser, launcher);
            // Badges on the other Windows items Fylr opens are cosmetic and never block registration.
            ControlPanelStartShortcut.RefreshBadgedIcons(launcher);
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
                VerifyOwnership(user, LibraryClass, launcher);

                RegisterType(user, launcher, ZipClass, ZipOpenWith, ZipProgId, "ZIP archive", ZipCommand(launcher),
                    BadgedOr(ZipIconName, ZipIconLocation(), launcher));
                RegisterType(user, launcher, LibraryClass, LibraryOpenWith, LibraryProgId, "Windows library", AssociatedCommand(launcher),
                    BadgedOr(LibraryIconName, LibraryIconLocation(), launcher));
                using (var capabilities = user.CreateSubKey(Capabilities))
                {
                    capabilities.SetValue(LauncherValue, launcher);
                    capabilities.SetValue("ApplicationName", "Fylr");
                    capabilities.SetValue("ApplicationDescription", "Browse Windows libraries and ZIP archives with Fylr.");
                    capabilities.SetValue("ApplicationIcon", Quote(launcher) + ",0");
                    using (var extensions = capabilities.CreateSubKey("FileAssociations"))
                    {
                        extensions.SetValue(".zip", ZipProgId);
                        extensions.SetValue(".library-ms", LibraryProgId);
                    }
                }
                apps.SetValue("Fylr", Capabilities);
                RegisterExecutable(user, launcher);
            }
        }

        static void RegisterType(RegistryKey user, string launcher, string classKey, string openWithPath,
            string progId, string displayName, string openCommand, string iconLocation)
        {
            using (var type = user.CreateSubKey(classKey))
            {
                type.SetValue(LauncherValue, launcher);
                type.SetValue("", displayName);
                using (var icon = type.CreateSubKey("DefaultIcon")) icon.SetValue("", iconLocation);
                using (var command = type.CreateSubKey(OpenCommand)) command.SetValue("", openCommand);
            }
            using (var openWith = user.CreateSubKey(openWithPath))
                openWith.SetValue(progId, new byte[0], RegistryValueKind.None);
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
            UnregisterType(user, launcher, ZipClass, ZipOpenWith, ZipProgId, ZipIconName);
            UnregisterType(user, launcher, LibraryClass, LibraryOpenWith, LibraryProgId, LibraryIconName);
        }

        static void UnregisterType(RegistryKey user, string launcher, string classKey, string openWithPath, string progId,
            string iconName)
        {
            if (!IsOwned(user, classKey, launcher)) return;
            using (var openWith = user.OpenSubKey(openWithPath, true))
                if (openWith != null) openWith.DeleteValue(progId, false);
            user.DeleteSubKeyTree(classKey, false);
            BadgedIcons.Delete(iconName);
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
                {
                    supported.SetValue(".zip", "");
                    supported.SetValue(".library-ms", "");
                }
                using (var command = app.CreateSubKey(OpenCommand))
                    command.SetValue("", AssociatedCommand(launcher));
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
                    if (supported != null)
                    {
                        RemoveMatchingValue(supported, ".zip", "");
                        RemoveMatchingValue(supported, ".library-ms", "");
                    }
                using (var command = app.OpenSubKey(OpenCommand, true))
                    if (command != null)
                    {
                        RemoveMatchingValue(command, "", AssociatedCommand(launcher));
                        RemoveMatchingValue(command, "", ZipCommand(launcher));
                    }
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

        // ZIP files keep the familiar Windows compressed-folder icon instead of the Fylr app icon.
        static string ZipIconLocation()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "zipfldr.dll") + ",0";
        }

        // Libraries keep the icon Windows shows for them, falling back to the stock library icon.
        static string LibraryIconLocation()
        {
            try
            {
                using (var icon = Registry.ClassesRoot.OpenSubKey(@"LibraryFolder\DefaultIcon"))
                {
                    var value = icon == null ? null : icon.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (!string.IsNullOrWhiteSpace(value) && !BadgedIcons.IsBadged(value)) return value;
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            return @"%SystemRoot%\System32\imageres.dll,-8";
        }

        // The native icon with a Fylr badge, or the plain native icon when the badge cannot be built.
        static string BadgedOr(string name, string nativeIcon, string launcher)
        {
            var badged = BadgedIcons.Create(name, nativeIcon, launcher);
            return badged == null ? nativeIcon : BadgedIcons.RegistryLocation(badged);
        }

        static string Quote(string value) { return "\"" + value + "\""; }
        static string ZipCommand(string launcher) { return Quote(launcher) + " --open-zip \"%1\""; }
        static string AssociatedCommand(string launcher) { return Quote(launcher) + " --open-associated \"%1\""; }

        static bool Same(object value, string expected)
        {
            return string.Equals(value as string, expected, StringComparison.OrdinalIgnoreCase);
        }

        static void NotifyShell() { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); }

        [DllImport("Shell32.dll")]
        static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
    }
}
