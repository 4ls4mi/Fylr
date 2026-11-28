using Microsoft.Win32;
using System;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

namespace Fylr;

sealed partial class FylrWindow
{
    const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    Forms.NotifyIcon? trayIcon;
    Forms.ContextMenuStrip? trayMenu;
    System.Drawing.Icon? trayImage;

    static string LauncherPath => Environment.GetEnvironmentVariable("FYLR_ENGINE") ?? Environment.ProcessPath!;

    StackPanel StartupAndTrayOptions()
    {
        var options = new StackPanel();
        var startWithWindows = Toggle("Start Fylr when I sign in to Windows", !visualTest && StartsWithWindows(), SetWindowsStartup);
        startWithWindows.Click += (_, _) => startWithWindows.IsChecked = !visualTest && StartsWithWindows();
        options.Children.Add(startWithWindows);
        options.Children.Add(Toggle("Start minimized in the system tray", prefs.StartInTray, value => prefs.StartInTray = value));
        options.Children.Add(Toggle("Keep Fylr in the system tray on close", prefs.KeepInTray, value => prefs.KeepInTray = value));
        var hide = Capsule("\uE73F", "Send to system tray", MoveToTray);
        hide.HorizontalAlignment = HorizontalAlignment.Left;
        hide.Margin = new Thickness(0, 3, 0, 0);
        options.Children.Add(hide);
        return options;
    }

    static bool StartsWithWindows()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupKey);
            return string.Equals(key?.GetValue("Fylr") as string, $"\"{LauncherPath}\"", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    void SetWindowsStartup(bool enabled)
    {
        if (visualTest) return;
        try
        {
            using var key = enabled ? Registry.CurrentUser.CreateSubKey(StartupKey) : Registry.CurrentUser.OpenSubKey(StartupKey, true);
            if (enabled) key!.SetValue("Fylr", $"\"{LauncherPath}\"");
            else if (key?.GetValue("Fylr") is string command && string.Equals(command, $"\"{LauncherPath}\"", StringComparison.OrdinalIgnoreCase))
                key.DeleteValue("Fylr", false);
        }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException)
        {
            Notify("Windows could not update Fylr’s startup setting.");
        }
    }

    void SendToTray()
    {
        if (trayIcon != null) return;
        try { trayImage = System.Drawing.Icon.ExtractAssociatedIcon(LauncherPath); }
        catch (ArgumentException) { trayImage = null; }
        trayMenu = new Forms.ContextMenuStrip();
        trayMenu.Items.Add("Open Fylr", null, (_, _) => ShowFromTray());
        trayMenu.Items.Add("Settings", null, (_, _) =>
        {
            ShowFromTray();
            OpenSettings();
        });
        if (updateChannel != null && InstalledForUpdates)
        {
            trayMenu.Items.Add(new Forms.ToolStripSeparator());
            trayUpdateStatus = new Forms.ToolStripMenuItem { Enabled = false };
            trayUpdateAction = new Forms.ToolStripMenuItem();
            trayUpdateAction.Click += async (_, _) => await RunUpdateAction();
            trayMenu.Items.Add(trayUpdateStatus);
            trayMenu.Items.Add(trayUpdateAction);
            trayMenu.Items.Add(new Forms.ToolStripSeparator());
            RefreshUpdateControls();
        }
        trayMenu.Items.Add("Exit Fylr", null, (_, _) => ExitFromTray());
        trayIcon = TakeDesktopUpdateIcon() ?? CreateNotificationIcon();
        trayIcon.Text = "Fylr";
        trayIcon.Icon = trayImage ?? System.Drawing.SystemIcons.Application;
        trayIcon.ContextMenuStrip = trayMenu;
        trayIcon.DoubleClick += (_, _) => ShowFromTray();
        trayIcon.Visible = true;
    }

    Forms.NotifyIcon CreateNotificationIcon()
    {
        var icon = new Forms.NotifyIcon();
        icon.BalloonTipClicked += (_, _) => Dispatcher.BeginInvoke(OpenUpdateWindow);
        icon.BalloonTipClosed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(desktopUpdateIcon, icon)) DisposeDesktopUpdateNotification();
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        return icon;
    }

    void ShowFromTray()
    {
        Show();
        Activate();
        DisposeTray();
    }

    void DisposeTray()
    {
        trayIcon?.Dispose();
        trayMenu?.Dispose();
        trayImage?.Dispose();
        trayIcon = null;
        trayMenu = null;
        trayImage = null;
        trayUpdateStatus = null;
        trayUpdateAction = null;
    }
}
