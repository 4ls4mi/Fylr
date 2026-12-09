using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Controls;
using Microsoft.CSharp.RuntimeBinder;

namespace Fylr;

sealed partial class FylrWindow
{
    static AppLaunchLocks LaunchLocks => new(Path.Combine(DataDirectory, "app-launch-locks.json"));

    static bool IsExecutable(string path) => Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase);

    static string? AppLaunchTarget(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return null;
        if (IsExecutable(path)) return Path.GetFullPath(path);
        if (!Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
        object? shell = null, shortcut = null;
        try
        {
            if (Type.GetTypeFromProgID("WScript.Shell") is not { } type) return null;
            shell = Activator.CreateInstance(type);
            shortcut = ((dynamic)shell!).CreateShortcut(path);
            var target = Environment.ExpandEnvironmentVariables((string)((dynamic)shortcut!).TargetPath);
            return Path.IsPathFullyQualified(target) && IsExecutable(target) ? Path.GetFullPath(target) : null;
        }
        catch (Exception error) when (error is COMException or RuntimeBinderException or ArgumentException) { return null; }
        finally { Release(shortcut); Release(shell); }
    }

    void AddAppPasswordAction(ItemsControl menu, string path)
    {
        if (AppLaunchTarget(path) is not { } target) return;
        try
        {
            var locked = LaunchLocks.Get(target) != null;
            menu.Items.Add(MenuAction(locked ? "Remove Fylr launch password…" : "Require password to launch in Fylr…",
                () => ChangeAppLaunchPassword(target), null, locked ? "\uE785" : "\uE72E"));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            Notify("Fylr could not read the app password settings.");
        }
    }

    void ChangeAppLaunchPassword(string target)
    {
        try
        {
            var store = LaunchLocks;
            var existing = store.Get(target);
            var name = Path.GetFileName(target);
            if (existing != null)
            {
                var password = AskPassword("Remove launch password for " + name,
                    "Enter the current password to remove the prompt when this app opens from Fylr.", "Remove password", verify: existing.Matches);
                if (password != null)
                    Notify(store.Remove(target, password) ? "Fylr launch password removed." : "The app's password setting changed. Try again.");
                return;
            }
            var chosen = AskPassword("Set launch password for " + name,
                "Fylr will ask for this password each time it launches this app. The app can still be launched directly from Windows.",
                "Require password", confirmPassword: true);
            if (chosen == null) return;
            store.Enable(target, chosen);
            Notify("Fylr launch password set.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Notify("Fylr could not change the app password settings. " + error.Message);
        }
    }

    bool AuthorizeAppLaunch(string path)
    {
        if (AppLaunchTarget(path) is not { } target) return true;
        try
        {
            var current = LaunchLocks.Get(target);
            return current == null || AskPassword("Open " + Path.GetFileName(target),
                "Enter the app's Fylr launch password.", "Open app", verify: current.Matches) != null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            Notify("Fylr could not read the app password settings.");
            return false;
        }
    }
}
