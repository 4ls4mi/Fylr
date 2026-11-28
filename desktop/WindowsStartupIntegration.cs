using System;
using System.IO;
using Microsoft.Win32;

namespace Fylr
{
    internal static class WindowsStartupIntegration
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Entry = "Fylr";

        internal static bool IsAvailable(string launcher)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                var value = key == null ? null : key.GetValue(Entry, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                return value == null || Matches(value, launcher);
            }
        }

        internal static bool IsEnabled(string launcher) { return IsEnabled(Registry.CurrentUser, launcher); }

        internal static bool IsEnabled(RegistryKey user, string launcher)
        {
            using (var key = user.OpenSubKey(RunKey))
            {
                var value = key == null ? null : key.GetValue(Entry, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                return value != null && Matches(value, launcher);
            }
        }

        internal static void SetEnabled(string launcher, bool enabled) { SetEnabled(Registry.CurrentUser, launcher, enabled); }

        internal static void SetEnabled(RegistryKey user, string launcher, bool enabled)
        {
            using (var key = enabled ? user.CreateSubKey(RunKey) : user.OpenSubKey(RunKey, true))
            {
                if (key == null)
                {
                    if (enabled) throw new IOException("Windows could not open the sign-in startup list.");
                    return;
                }
                var current = key.GetValue(Entry, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (!enabled)
                {
                    if (current != null && Matches(current, launcher)) key.DeleteValue(Entry, false);
                    return;
                }
                if (current != null)
                {
                    if (!Matches(current, launcher)) throw new IOException("A different Fylr entry already exists in the sign-in startup list.");
                    if (string.Equals(current as string, Command(launcher), StringComparison.OrdinalIgnoreCase)) return;
                }
                key.SetValue(Entry, Command(launcher), RegistryValueKind.String);
            }
        }

        static string LegacyCommand(string launcher) { return "\"" + launcher + "\""; }
        static string Command(string launcher) { return LegacyCommand(launcher) + " --startup"; }

        static bool Matches(object entry, string launcher)
        {
            return string.Equals(entry as string, Command(launcher), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entry as string, LegacyCommand(launcher), StringComparison.OrdinalIgnoreCase);
        }
    }
}
