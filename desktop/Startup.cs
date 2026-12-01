using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

namespace Fylr;

sealed partial class FylrWindow
{
    Forms.NotifyIcon? trayIcon;
    Forms.ContextMenuStrip? trayMenu;
    System.Drawing.Icon? trayImage;
    bool silentBackgroundStart;

    static string LauncherPath => Environment.GetEnvironmentVariable("FYLR_ENGINE") ?? Environment.ProcessPath!;

    StackPanel StartupAndTrayOptions()
    {
        var options = new StackPanel();
        var startWithWindows = Toggle("Start Fylr when I sign in to Windows", !visualTest && StartsWithWindows(), SetWindowsStartup);
        startWithWindows.Click += (_, _) => startWithWindows.IsChecked = !visualTest && StartsWithWindows();
        options.Children.Add(startWithWindows);
        var modes = new[] { "Hidden", "Open a window", "Show a system tray icon" };
        var selected = prefs.StartHidden ? modes[0] : prefs.StartInTray ? modes[2] : modes[1];
        var launch = Capsule("\uE768", $"At sign-in · {selected}", () => { });
        launch.HorizontalAlignment = HorizontalAlignment.Left;
        launch.Margin = new Thickness(5, 6, 0, 8);
        AutomationProperties.SetName(launch, $"At sign-in: {selected}");
        SetDropdown(launch, modes.Select(mode => CheckedMenu(mode, mode == selected, () =>
        {
            prefs.StartHidden = mode == modes[0];
            prefs.StartInTray = mode == modes[2];
            Save();
            ApplyToBrowsers(window => { if (window.Location == Settings) window.RenderContent(); });
        })));
        options.Children.Add(launch);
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
            return WindowsStartupIntegration.IsEnabled(LauncherPath);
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
            WindowsStartupIntegration.SetEnabled(LauncherPath, enabled);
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
        trayMenu.Items.Add("Open Fylr", null, (_, _) => ShowBrowserWindow());
        trayMenu.Items.Add("Settings", null, (_, _) =>
        {
            ShowBrowserWindow();
            OpenSettings();
        });
        if (updateChannel != null && InstalledForUpdates)
        {
            trayMenu.Items.Add(new Forms.ToolStripSeparator());
            trayUpdateStatus = new Forms.ToolStripMenuItem { Enabled = false };
            trayUpdateAction = new Forms.ToolStripMenuItem();
            trayUpdateAction.Click += async (_, _) => await UpdateHost.RunUpdateAction();
            trayMenu.Items.Add(trayUpdateStatus);
            trayMenu.Items.Add(trayUpdateAction);
            trayMenu.Items.Add(new Forms.ToolStripSeparator());
        }
        trayMenu.Items.Add("Exit Fylr", null, (_, _) => ExitFylr());
        trayIcon = TakeDesktopUpdateIcon() ?? CreateNotificationIcon();
        trayIcon.Text = "Fylr";
        trayIcon.Icon = trayImage ?? System.Drawing.SystemIcons.Application;
        trayIcon.ContextMenuStrip = trayMenu;
        trayIcon.DoubleClick += (_, _) => ShowBrowserWindow();
        trayIcon.Visible = true;
        UpdateHost.RefreshUpdateControls();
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

    // A window opened from another program (a browser's "Show in folder") must come to the front even though
    // Windows normally keeps a background app from stealing focus: the Alt key press lifts that restriction.
    internal void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            keybd_event(0x12, 0, 0, UIntPtr.Zero);
            SetForegroundWindow(handle);
            keybd_event(0x12, 0, 2, UIntPtr.Zero);
        }
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);

    void ShowBrowserWindow()
    {
        browserSession?.PrepareParkedWindow(this);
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
