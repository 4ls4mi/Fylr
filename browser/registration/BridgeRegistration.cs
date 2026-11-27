using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using Microsoft.Win32;

namespace FylrBrowserBridge
{
    internal static class BridgeRegistration
    {
        internal const string HostName = "com.fylr.downloads";
        internal const string ManifestName = HostName + ".json";
        internal const string ExtensionOrigin = "chrome-extension://deadhcoidnihbdnjippakdnbebbjfdap/";
        internal static readonly string HostRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fylr", "BrowserBridge");

        static readonly string[] RegistryPaths = {
            @"Software\Google\Chrome\NativeMessagingHosts\" + HostName,
            @"Software\Chromium\NativeMessagingHosts\" + HostName
        };
        static readonly RegistryView[] RegistryViews = { RegistryView.Registry64, RegistryView.Registry32 };
        static readonly object Missing = new object();

        internal static bool HasRegistration()
        {
            return ReadRegistrations().Any(entry => OwnManifest(entry.Manifest, HostRoot));
        }

        internal static void Configure(Func<string> prepareManifest, bool onlyIfRegistered)
        {
            WithSetupLock(() =>
            {
                var entries = ReadRegistrations();
                if (onlyIfRegistered && !entries.Any(entry => OwnManifest(entry.Manifest, HostRoot))) return;
                if (entries.Any(entry => entry.Previous != Missing && !OwnManifest(entry.Manifest, HostRoot)))
                    throw new IOException("Another program is using the Fylr browser bridge registration.");

                var manifest = prepareManifest();
                if (!OwnManifest(manifest, HostRoot)) throw new IOException("The browser bridge manifest is outside Fylr’s data folder.");
                var written = new List<Registration>();
                try
                {
                    foreach (var entry in entries)
                    {
                        if (string.Equals(entry.Manifest, manifest, StringComparison.OrdinalIgnoreCase)) continue;
                        ChangeRegistration(entry, manifest);
                        written.Add(entry);
                    }
                }
                catch
                {
                    for (var index = written.Count - 1; index >= 0; index--)
                    {
                        var entry = written[index];
                        try
                        {
                            if (Equals(ReadRegistration(entry.View, entry.Path), manifest))
                                ChangeRegistration(entry, entry.Manifest);
                        }
                        catch (Exception error)
                        {
                            if (!(error is SecurityException || error is IOException || error is UnauthorizedAccessException)) throw;
                        }
                    }
                    throw;
                }
            });
        }

        internal static void Unregister()
        {
            WithSetupLock(() =>
            {
                foreach (var entry in ReadRegistrations())
                    ChangeRegistration(entry, "");
            });
        }

        static void WithSetupLock(Action action)
        {
            using (var gate = new Mutex(false, @"Local\FylrBrowserBridgeSetup"))
            {
                bool entered;
                try { entered = gate.WaitOne(TimeSpan.FromSeconds(5)); }
                catch (AbandonedMutexException) { entered = true; }
                if (!entered) throw new IOException("Another Fylr browser bridge setup is running.");
                try { action(); }
                finally { gate.ReleaseMutex(); }
            }
        }

        static Registration[] ReadRegistrations()
        {
            return (from view in RegistryViews from path in RegistryPaths select new Registration(view, path, ReadRegistration(view, path))).ToArray();
        }

        static object ReadRegistration(RegistryView view, string path)
        {
            using (var current = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view))
            using (var key = current.OpenSubKey(path))
                return key == null ? Missing : key.GetValue("", Missing, RegistryValueOptions.DoNotExpandEnvironmentNames) ?? Missing;
        }

        static void ChangeRegistration(Registration entry, string manifest)
        {
            using (var current = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, entry.View))
            using (var key = manifest.Length == 0 ? current.OpenSubKey(entry.Path, true) : current.CreateSubKey(entry.Path))
            {
                if (key == null) return;
                var existing = key.GetValue("", Missing, RegistryValueOptions.DoNotExpandEnvironmentNames) ?? Missing;
                if (existing != Missing && !OwnManifest(existing as string ?? "", HostRoot))
                {
                    if (manifest.Length == 0) return;
                    throw new IOException("The browser bridge registration changed during setup.");
                }
                if (manifest.Length == 0) key.DeleteValue("", false);
                else key.SetValue("", manifest, RegistryValueKind.String);
            }
        }

        internal static bool OwnManifest(string path, string root)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                if (!Path.IsPathRooted(path) || !string.Equals(Path.GetFileName(path), ManifestName, StringComparison.OrdinalIgnoreCase)) return false;
                var parent = Path.GetDirectoryName(Path.GetFullPath(path));
                if (parent == null) return false;
                var name = Path.GetFileName(parent);
                return name != null && name.Length == 64 && name.All(Uri.IsHexDigit) &&
                    string.Equals(Path.GetDirectoryName(parent), root, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception error)
            {
                if (error is ArgumentException || error is NotSupportedException || error is IOException) return false;
                throw;
            }
        }

        sealed class Registration
        {
            internal readonly RegistryView View;
            internal readonly string Path;
            internal readonly object Previous;
            internal string Manifest { get { return Previous as string ?? ""; } }

            internal Registration(RegistryView view, string path, object previous)
            {
                View = view;
                Path = path;
                Previous = previous;
            }
        }
    }
}
