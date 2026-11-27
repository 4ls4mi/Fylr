using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using Microsoft.Win32;

static class LegacyBrowserBridge
{
    const string HostName = "com.fylr.downloads";
    const string ManifestName = HostName + ".json";
    static readonly string[] RegistryPaths = {
        @"Software\Google\Chrome\NativeMessagingHosts\" + HostName,
        @"Software\Chromium\NativeMessagingHosts\" + HostName
    };

    // Retire only the values that previous versions registered for this user.
    internal static void Unregister(string dataRoot)
    {
        var hostRoot = Path.Combine(dataRoot, "BrowserBridge");
        try
        {
            using (var gate = new Mutex(false, @"Local\FylrBrowserBridgeSetup"))
            {
                bool entered;
                try { entered = gate.WaitOne(TimeSpan.FromSeconds(5)); }
                catch (AbandonedMutexException) { entered = true; }
                if (!entered) return;
                try
                {
                    foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                        foreach (var path in RegistryPaths)
                            RemoveOwnedValue(view, path, hostRoot);
                }
                finally { gate.ReleaseMutex(); }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
    }

    static void RemoveOwnedValue(RegistryView view, string path, string root)
    {
        try
        {
            using (var current = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view))
            using (var key = current.OpenSubKey(path, true))
            {
                if (key != null && OwnsManifest(key.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string, root))
                    key.DeleteValue("", false);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
    }

    internal static bool OwnsManifest(string path, string root)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            if (!Path.IsPathRooted(path) || !string.Equals(Path.GetFileName(path), ManifestName, StringComparison.OrdinalIgnoreCase))
                return false;
            var parent = Path.GetDirectoryName(Path.GetFullPath(path));
            var fingerprint = Path.GetFileName(parent);
            return fingerprint != null && fingerprint.Length == 64 && fingerprint.All(Uri.IsHexDigit)
                && string.Equals(Path.GetDirectoryName(parent), root, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (NotSupportedException) { return false; }
        catch (IOException) { return false; }
    }
}
