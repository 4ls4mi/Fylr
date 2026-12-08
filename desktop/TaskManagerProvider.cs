using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Fylr;

internal static class TaskManagerProvider
{
    internal const bool DefaultPreferArgus = true;
    internal const string ArgusReleases = "https://github.com/Ray-lea/Argus/releases/latest";
    const string ArgusUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Argus";

    internal static (bool PreferArgus, string? Executable) ReadSelection(string preferencesFile)
    {
        try
        {
            using var stream = new FileStream(preferencesFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            using var document = JsonDocument.Parse(reader.ReadToEnd());
            var settings = document.RootElement;
            if (settings.ValueKind != JsonValueKind.Object) return (DefaultPreferArgus, null);
            var preferArgus = settings.TryGetProperty(nameof(Preferences.PreferArgusTaskManager), out var provider) &&
                provider.ValueKind is JsonValueKind.True or JsonValueKind.False ? provider.GetBoolean() : DefaultPreferArgus;
            var executable = settings.TryGetProperty(nameof(Preferences.ArgusExecutable), out var path) &&
                path.ValueKind == JsonValueKind.String ? path.GetString() : null;
            return (preferArgus, executable);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or JsonException)
        {
            return (DefaultPreferArgus, null);
        }
    }

    internal static string? FindArgus(string? selectedExecutable)
    {
        if (IsArgusExecutable(selectedExecutable)) return selectedExecutable;

        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(ArgusUninstallKey);
                if (key?.GetValue("InstallLocation") is string folder && ArgusIn(folder.Trim().Trim('"')) is { } installed)
                    return installed;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return programFiles.Length == 0 ? null : ArgusIn(Path.Combine(programFiles, "Argus"));

        static string? ArgusIn(string folder)
        {
            if (!Path.IsPathFullyQualified(folder)) return null;
            var executable = Path.Combine(folder, "argus.exe");
            return IsArgusExecutable(executable) ? executable : null;
        }
    }

    internal static bool IsArgusExecutable(string? path)
    {
        if (path == null || !Path.IsPathFullyQualified(path) ||
            !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileNameWithoutExtension(path).EndsWith("-setup", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            return false;
        try
        {
            var version = FileVersionInfo.GetVersionInfo(path);
            return string.Equals(version.ProductName, "Argus", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(version.CompanyName, "Argus contributors", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
        {
            return false;
        }
    }

    internal static bool TryOpenArgus(string? selectedExecutable)
    {
        try
        {
            // The Windows Task Manager hook can inherit an elevated token. Keep user-selected executables at standard rights.
            if (IsInteractiveProcessElevated() != false) return false;
            if (FindArgus(selectedExecutable) is not { } executable) return false;
            using var process = Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(executable)!
            });
            return process != null;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            return false;
        }
    }

    internal static bool? IsInteractiveProcessElevated()
    {
        const int tokenElevation = 20;
        try
        {
            using var user = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
            if (!Environment.UserInteractive || user.IsSystem ||
                !GetTokenInformation(user.AccessToken, tokenElevation, out var elevated, sizeof(int), out _))
                return null;
            return elevated != 0;
        }
        catch (Exception error) when (error is Win32Exception or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, out int information,
        int length, out int returnedLength);
}

sealed partial class FylrWindow
{
    const string FylrTaskManager = "Fylr.TaskManager";
    const string DesktopTaskManagerArgument = "--taskmgr-desktop";

    static bool TryOpenTaskManagerFromDesktop()
    {
        if (TaskManagerProvider.IsInteractiveProcessElevated() != true) return false;
        var launcher = Path.Combine(AppContext.BaseDirectory, "Fylr.exe");
        if (!string.Equals(Environment.ProcessPath, launcher, StringComparison.OrdinalIgnoreCase) || !File.Exists(launcher)) return false;

        // Ask Explorer's desktop view to run the installed launcher as the signed-in user.
        // The second launch reads that user's preferences and never attempts another handoff.
        object? windows = null, browser = null, view = null, shell = null;
        try
        {
            var shellWindowsClass = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
            const int desktopWindow = 8, needDispatch = 1, showNormal = 1;
            windows = Activator.CreateInstance(Type.GetTypeFromCLSID(shellWindowsClass, throwOnError: true)!);
            if (windows == null) return false;
            object desktop = 0, root = 0;
            browser = ((dynamic)windows).FindWindowSW(ref desktop, ref root, desktopWindow, out int window, needDispatch);
            if (browser == null || window == 0) return false;
            view = ((dynamic)browser).Document;
            if (view == null) return false;
            shell = ((dynamic)view).Application;
            if (shell == null) return false;
            ((dynamic)shell).ShellExecute(launcher, DesktopTaskManagerArgument, Path.GetDirectoryName(launcher)!, "open", showNormal);
            return true;
        }
        catch (Exception error) when (error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or UnauthorizedAccessException)
        {
            return false;
        }
        finally { Release(shell); Release(view); Release(browser); Release(windows); }
    }

    void OpenTaskManager(bool newWindow = false)
    {
        if (!visualTest && prefs.PreferArgusTaskManager &&
            (TryOpenTaskManagerFromDesktop() || TaskManagerProvider.TryOpenArgus(prefs.ArgusExecutable))) return;
        OpenFylrTaskManager(newWindow);
    }

    void OpenFylrTaskManager(bool newWindow = false)
    {
        if (newWindow) OpenBrowserWindow(AppletLocation(FylrTaskManager));
        else Navigate(AppletLocation(FylrTaskManager));
    }

    FrameworkElement TaskManagerProviderOptions()
    {
        var panel = new StackPanel();
        var provider = new ComboBox
        {
            ItemsSource = new[] { "Argus when available", "Fylr Task Manager" },
            SelectedIndex = prefs.PreferArgusTaskManager ? 0 : 1,
            Style = (Style)FindResource("FylrSettingsComboBox"),
            HorizontalAlignment = HorizontalAlignment.Left,
            MinWidth = 230,
            Margin = new Thickness(0, 0, 0, 8)
        };
        AutomationProperties.SetName(provider, "Task Manager provider");
        panel.Children.Add(provider);
        var status = Text("", 12, Muted);
        status.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        panel.Children.Add(status);

        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(actions);
        actions.Children.Add(Capsule("\uE896", "Get Argus", () => ShellExecute(TaskManagerProvider.ArgusReleases)));
        actions.Children.Add(Capsule("\uE838", "Choose Argus executable…", () =>
        {
            var path = ChoosePath("Choose the installed or portable Argus application", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                ("Applications", new[] { ".exe" }));
            if (path == null) return;
            if (!TaskManagerProvider.IsArgusExecutable(path))
            {
                Notify("Choose the Argus application executable. For the setup file, install Argus first.");
                return;
            }
            prefs.ArgusExecutable = path;
            prefs.PreferArgusTaskManager = true;
            provider.SelectedIndex = 0;
            Save();
            Refresh();
        }));
        actions.Children.Add(Capsule("\uE72C", "Use installed Argus", () =>
        {
            if (TaskManagerProvider.FindArgus(null) == null)
            {
                Notify("Argus is not installed. You can choose the portable application instead.");
                return;
            }
            prefs.ArgusExecutable = "";
            prefs.PreferArgusTaskManager = true;
            provider.SelectedIndex = 0;
            Save();
            Refresh();
        }));
        actions.Children.Add(Capsule("\uE9D9", "Open Fylr Task Manager", () => OpenFylrTaskManager(newWindow: true)));
        provider.SelectionChanged += (_, _) =>
        {
            var preferArgus = provider.SelectedIndex == 0;
            if (prefs.PreferArgusTaskManager == preferArgus) return;
            prefs.PreferArgusTaskManager = preferArgus;
            Save();
            Refresh();
        };
        panel.Loaded += (_, _) => Refresh();
        Refresh();
        return panel;

        void Refresh()
        {
            var executable = TaskManagerProvider.FindArgus(prefs.ArgusExecutable);
            status.Text = executable == null
                ? "Install Argus separately or choose its portable executable. Fylr Task Manager includes App limits and the download limiter."
                : $"Argus is available at {executable}. To manage App limits and download caps, open Fylr Task Manager.";
        }
    }
}
