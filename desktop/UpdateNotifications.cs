using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Fylr;

enum UpdateNotificationMode { InApp, Desktop, Quiet }

sealed partial class FylrWindow
{
    static readonly (UpdateNotificationMode Mode, string Label)[] UpdateNotificationChoices =
    [
        (UpdateNotificationMode.InApp, "Fylr update window"),
        (UpdateNotificationMode.Desktop, "Windows desktop notification"),
        (UpdateNotificationMode.Quiet, "Quiet")
    ];

    readonly DispatcherTimer desktopUpdateTimer = new() { Interval = TimeSpan.FromMinutes(2) };
    Window? updateWindow;
    bool automaticUpdateWindow;
    Action<string, string, bool>? refreshUpdateWindow;
    Forms.NotifyIcon? desktopUpdateIcon;

    void InitializeUpdateNotifications()
    {
        desktopUpdateTimer.Tick += (_, _) => DisposeDesktopUpdateNotification();
        Loaded += (_, _) => QueueUpdateNotification();
        StateChanged += (_, _) => QueueUpdateNotification();
        IsVisibleChanged += (_, _) => QueueUpdateNotification();
    }

    void QueueUpdateNotification()
    {
        if (IsLoaded && IsVisible && WindowState != WindowState.Minimized && availableRelease != null)
            Dispatcher.BeginInvoke(NotifyAvailableUpdate, DispatcherPriority.Loaded);
    }

    Button BuildUpdateNotificationChoice()
    {
        var label = UpdateNotificationChoices.FirstOrDefault(choice => choice.Mode == prefs.UpdateNotifications).Label
            ?? UpdateNotificationChoices[0].Label;
        var button = Capsule("\uE7E7", $"Update notifications · {label}", () => { });
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(5, 8, 0, 0);
        AutomationProperties.SetName(button, $"Update notifications: {label}");
        SetDropdown(button, UpdateNotificationChoices.Select(choice => CheckedMenu(choice.Label, choice.Label == label, () =>
        {
            SetUpdateNotificationMode(choice.Mode);
            RenderContent();
        })));
        return button;
    }

    void SetUpdateNotificationMode(UpdateNotificationMode mode)
    {
        if (mode == prefs.UpdateNotifications) return;
        prefs.UpdateNotifications = mode;
        prefs.LastNotifiedUpdate = "";
        if (mode != UpdateNotificationMode.Desktop) DisposeDesktopUpdateNotification();
        if (mode != UpdateNotificationMode.InApp && automaticUpdateWindow) updateWindow?.Close();
        Save();
        NotifyAvailableUpdate();
    }

    void NotifyAvailableUpdate()
    {
        if (availableRelease is not { } release || release.Version == prefs.LastNotifiedUpdate ||
            updateLifetime.IsCancellationRequested || updateInstalling ||
            prefs.UpdateNotifications == UpdateNotificationMode.Quiet)
            return;

        if (updateWindow?.IsVisible != true)
        {
            if (prefs.UpdateNotifications == UpdateNotificationMode.Desktop)
                ShowDesktopUpdateNotification(release.Version);
            else
            {
                if (!IsLoaded || !IsVisible || WindowState == WindowState.Minimized) return;
                ShowUpdateWindow(activate: false);
            }
        }
        prefs.LastNotifiedUpdate = release.Version;
        Save();
    }

    void OpenUpdateWindow()
    {
        DisposeDesktopUpdateNotification();
        if (!IsVisible) ShowFromTray();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ShowUpdateWindow(activate: true);
        if (availableRelease != null) NotifyAvailableUpdate();
        else _ = CheckForUpdates(true);
    }

    void ShowUpdateWindow(bool activate)
    {
        if (updateWindow != null)
        {
            if (activate)
            {
                automaticUpdateWindow = false;
                updateWindow.Activate();
            }
            return;
        }

        var dialog = new Window
        {
            Owner = this, Title = "Fylr Updates", Icon = Icon, FontFamily = FontFamily, Foreground = Ink,
            Background = ThemeBrush("#1F1B32"), Width = 500, Height = 370, MinWidth = 380, MinHeight = 285,
            ShowActivated = activate, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var content = new DockPanel { Margin = new Thickness(20) };
        var title = Text("Fylr Updates", 24, Ink, FontWeights.SemiBold);
        title.Margin = new Thickness(0, 0, 0, 12);
        Put(content, title, Dock.Top);

        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var status = Text("", 13, Muted);
        status.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        footer.Children.Add(status);
        var progress = new ProgressBar
        {
            Minimum = 0, Maximum = 100, Height = 7, Margin = new Thickness(0, 8, 0, 0),
            Style = (Style)FindResource("FylrUpdateProgress")
        };
        AutomationProperties.SetName(progress, "Update download progress");
        footer.Children.Add(progress);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        var close = ButtonFor("Close", dialog.Close);
        close.Padding = Box(12, 6);
        buttons.Children.Add(close);
        var action = ButtonFor("Check for updates", () => _ = RunUpdateAction());
        action.Margin = new Thickness(8, 0, 0, 0);
        action.Padding = Box(12, 6);
        action.Background = ThemeBrush("#493467");
        buttons.Children.Add(action);
        footer.Children.Add(buttons);
        Put(content, footer, Dock.Bottom);

        var notes = Text("", 13);
        notes.TextWrapping = TextWrapping.Wrap;
        notes.TextTrimming = TextTrimming.None;
        notes.VerticalAlignment = VerticalAlignment.Top;
        AutomationProperties.SetName(notes, "Release notes");
        var notesPanel = new DockPanel();
        var heading = Text("What’s new", 14, Ink, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 0, 0, 6);
        Put(notesPanel, heading, Dock.Top);
        Put(notesPanel, new ScrollViewer
        {
            Content = notes, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        Put(content, notesPanel);
        dialog.Content = content;
        dialog.Loaded += (_, _) => PositionUpdateWindow(dialog);
        dialog.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            dialog.Close();
        };
        dialog.Closed += (_, _) =>
        {
            updateWindow = null;
            automaticUpdateWindow = false;
            refreshUpdateWindow = null;
        };
        refreshUpdateWindow = (message, nextAction, enabled) =>
        {
            title.Text = availableRelease is { } release ? $"Fylr {release.Version}" : "Fylr Updates";
            notesPanel.Visibility = availableRelease == null ? Visibility.Collapsed : Visibility.Visible;
            var releaseNotes = availableRelease?.Notes;
            notes.Text = string.IsNullOrWhiteSpace(releaseNotes) ? "No release notes were provided." : releaseNotes;
            status.Text = message;
            progress.Visibility = updatePercent.HasValue ? Visibility.Visible : Visibility.Collapsed;
            progress.Value = updatePercent.GetValueOrDefault();
            action.Content = nextAction;
            action.IsEnabled = enabled && !updateBusy && !updateInstalling;
        };
        updateWindow = dialog;
        automaticUpdateWindow = !activate;
        RefreshUpdateControls();
        dialog.Show();
    }

    void PositionUpdateWindow(Window dialog)
    {
        var workArea = Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(dialog);
        var width = (int)Math.Ceiling(dialog.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(dialog.ActualHeight * dpi.DpiScaleY);
        var left = workArea.Left + Math.Max(0, (workArea.Width - width) / 2);
        var top = workArea.Top + Math.Min((int)Math.Round(64 * dpi.DpiScaleY), Math.Max(0, workArea.Height - height));
        SetWindowPos(new WindowInteropHelper(dialog).Handle, IntPtr.Zero, left, top, 0, 0, 0x0001 | 0x0004 | 0x0010);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    void ShowDesktopUpdateNotification(string version)
    {
        var icon = trayIcon;
        if (icon == null)
        {
            if (desktopUpdateIcon == null)
            {
                desktopUpdateIcon = new Forms.NotifyIcon
                {
                    Text = "Fylr Updates", Icon = System.Drawing.SystemIcons.Application, Visible = true
                };
                desktopUpdateIcon.BalloonTipClicked += (_, _) => Dispatcher.BeginInvoke(OpenUpdateWindow);
                desktopUpdateIcon.BalloonTipClosed += (_, _) => Dispatcher.BeginInvoke(DisposeDesktopUpdateNotification, DispatcherPriority.ApplicationIdle);
            }
            icon = desktopUpdateIcon;
            desktopUpdateTimer.Stop();
            desktopUpdateTimer.Start();
        }
        icon.ShowBalloonTip(10000, $"Fylr {version} is available", "Open Fylr to read the release notes and update.", Forms.ToolTipIcon.Info);
    }

    void DisposeDesktopUpdateNotification()
    {
        desktopUpdateTimer.Stop();
        desktopUpdateIcon?.Dispose();
        desktopUpdateIcon = null;
    }
}
