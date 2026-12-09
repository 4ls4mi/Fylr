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

enum UpdateNotificationMode { InApp = 0, Desktop = 1, Quiet = 2, Corner = 3, DesktopAndCorner = 4 }

sealed partial class FylrWindow
{
    static readonly (UpdateNotificationMode Mode, string Label)[] UpdateNotificationChoices =
    [
        (UpdateNotificationMode.Quiet, "Show in Fylr only"),
        (UpdateNotificationMode.Corner, "Fylr corner popup"),
        (UpdateNotificationMode.DesktopAndCorner, "Windows notification and Fylr corner popup"),
        (UpdateNotificationMode.InApp, "Open update details immediately"),
        (UpdateNotificationMode.Desktop, "Windows notification only")
    ];

    readonly DispatcherTimer desktopUpdateTimer = new() { Interval = TimeSpan.FromMinutes(2) };
    readonly DispatcherTimer cornerUpdateTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    Window? updateWindow;
    Border? cornerUpdateNotification;
    string? deferredCornerUpdateVersion;
    bool automaticUpdateWindow;
    Action<string, string, bool>? refreshUpdateWindow;
    Forms.NotifyIcon? desktopUpdateIcon;

    bool CanShowUpdateInApp => IsLoaded && IsVisible && WindowState != WindowState.Minimized;
    FylrWindow? UpdateDisplayWindow => browserSession == null ? (CanShowUpdateInApp ? this : null) : browserSession.VisibleWindow;
    FylrWindow? cornerUpdateWindow;

    UpdateNotificationMode NotificationMode => Enum.IsDefined(prefs.UpdateNotifications)
        ? prefs.UpdateNotifications : UpdateNotificationMode.InApp;

    void InitializeUpdateNotifications()
    {
        desktopUpdateTimer.Tick += (_, _) => DisposeDesktopUpdateNotification();
        cornerUpdateTimer.Tick += (_, _) => CloseCornerUpdateNotification();
        Loaded += (_, _) => QueueUpdateNotification();
        StateChanged += (_, _) => QueueUpdateNotification();
        IsVisibleChanged += (_, _) => QueueUpdateNotification();
    }

    void QueueUpdateNotification()
    {
        if (UpdateDisplayWindow == null)
        {
            DismissCornerUpdate();
            return;
        }
        if (availableRelease != null)
            Dispatcher.BeginInvoke(NotifyAvailableUpdate, DispatcherPriority.Loaded);
    }

    Button BuildUpdateNotificationChoice()
    {
        var mode = NotificationMode;
        var label = UpdateNotificationChoices.First(choice => choice.Mode == mode).Label;
        var button = Capsule("\uE7E7", $"Update notifications · {label}", () => { });
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(5, 8, 0, 0);
        AutomationProperties.SetName(button, $"Update notifications: {label}");
        SetDropdown(button, UpdateNotificationChoices.Select(choice => CheckedMenu(choice.Label, choice.Mode == mode, () =>
        {
            SetUpdateNotificationMode(choice.Mode);
            RenderContent();
        })));
        return button;
    }

    void SetUpdateNotificationMode(UpdateNotificationMode mode)
    {
        if (UpdateHost != this) { UpdateHost.SetUpdateNotificationMode(mode); return; }
        if (mode == prefs.UpdateNotifications) return;
        prefs.UpdateNotifications = mode;
        prefs.LastNotifiedUpdate = "";
        deferredCornerUpdateVersion = null;
        if (mode is not (UpdateNotificationMode.Desktop or UpdateNotificationMode.DesktopAndCorner))
            DisposeDesktopUpdateNotification();
        if (mode is not (UpdateNotificationMode.Corner or UpdateNotificationMode.DesktopAndCorner))
            DismissCornerUpdate();
        if (mode != UpdateNotificationMode.InApp && automaticUpdateWindow) updateWindow?.Close();
        Save();
        NotifyAvailableUpdate();
    }

    void NotifyAvailableUpdate()
    {
        var mode = NotificationMode;
        if (silentBackgroundStart || availableRelease is not { } release || updateLifetime.IsCancellationRequested ||
            updateInstalling || mode == UpdateNotificationMode.Quiet || (prefs.AutomaticUpdates && mode == UpdateNotificationMode.InApp))
            return;

        if (release.Version == prefs.LastNotifiedUpdate)
        {
            if (deferredCornerUpdateVersion == release.Version && UpdateDisplayWindow is { } deferredWindow)
            {
                deferredCornerUpdateVersion = null;
                if (updateWindow?.IsVisible != true) ShowCornerUpdate(release.Version, deferredWindow);
            }
            return;
        }

        if (updateWindow?.IsVisible != true)
        {
            var target = UpdateDisplayWindow;
            if (target == null && mode is (UpdateNotificationMode.InApp or UpdateNotificationMode.Corner)) return;
            switch (mode)
            {
                case UpdateNotificationMode.Desktop:
                    ShowDesktopUpdateNotification(release.Version);
                    break;
                case UpdateNotificationMode.DesktopAndCorner:
                    ShowDesktopUpdateNotification(release.Version);
                    if (target != null) ShowCornerUpdate(release.Version, target);
                    else deferredCornerUpdateVersion = release.Version;
                    break;
                case UpdateNotificationMode.Corner:
                    ShowCornerUpdate(release.Version, target!);
                    break;
                case UpdateNotificationMode.InApp:
                    ShowUpdateWindow(activate: false, target);
                    break;
            }
        }
        prefs.LastNotifiedUpdate = release.Version;
        Save();
    }

    void OpenUpdateWindow() => UpdateHost.ShowRequestedUpdate(this);

    void ShowRequestedUpdate(FylrWindow requester)
    {
        DisposeDesktopUpdateNotification();
        DismissCornerUpdate();
        deferredCornerUpdateVersion = null;
        if (!requester.IsVisible) requester.ShowBrowserWindow();
        if (requester.WindowState == WindowState.Minimized) requester.WindowState = WindowState.Normal;
        ShowUpdateWindow(activate: true, requester);
        if (availableRelease != null) NotifyAvailableUpdate();
        else _ = CheckForUpdates(true);
    }

    void ShowCornerUpdate(string version, FylrWindow target)
    {
        DismissCornerUpdate();
        cornerUpdateWindow = target;
        target.ShowCornerUpdateNotification(version);
    }

    void DismissCornerUpdate()
    {
        cornerUpdateWindow?.CloseCornerUpdateNotification();
        cornerUpdateWindow = null;
    }

    void ShowCornerUpdateNotification(string version)
    {
        CloseCornerUpdateNotification();
        var content = new StackPanel();
        var header = Horizontal();
        var close = IconButton("\uE8BB", "Dismiss update notification", CloseCornerUpdateNotification);
        AutomationProperties.SetName(close, "Dismiss update notification");
        Put(header, close, Dock.Right);
        var title = Text($"Fylr {version} is available", 15, Ink, FontWeights.SemiBold);
        title.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);
        Put(header, title);
        content.Children.Add(header);

        var view = ButtonFor("View update", OpenUpdateWindow);
        view.HorizontalAlignment = HorizontalAlignment.Left;
        view.Margin = new Thickness(0, 8, 0, 0);
        view.Padding = Box(12, 6);
        view.Background = ThemeBrush("#493467");
        content.Children.Add(view);

        var card = Pill(content, ThemeBrush("#1F1B32"), 10, new Thickness(14, 8, 10, 12), Violet);
        card.MaxWidth = 340;
        card.HorizontalAlignment = HorizontalAlignment.Right;
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Margin = new Thickness(12, 12, 16, 0);
        card.MouseEnter += (_, _) => PauseCornerUpdateTimer(card);
        card.MouseLeave += (_, _) => PauseCornerUpdateTimer(card);
        card.IsKeyboardFocusWithinChanged += (_, _) => PauseCornerUpdateTimer(card);
        Panel.SetZIndex(card, 2);
        Grid.SetColumnSpan(card, 2);
        cornerUpdateNotification = card;
        At(workspace, card, 2, 0);
        cornerUpdateTimer.Start();
    }

    void PauseCornerUpdateTimer(Border card)
    {
        if (cornerUpdateNotification != card) return;
        cornerUpdateTimer.Stop();
        if (!card.IsMouseOver && !card.IsKeyboardFocusWithin) cornerUpdateTimer.Start();
    }

    void CloseCornerUpdateNotification()
    {
        cornerUpdateTimer.Stop();
        if (cornerUpdateNotification is not { } card) return;
        cornerUpdateNotification = null;
        workspace.Children.Remove(card);
    }

    void ShowUpdateWindow(bool activate, FylrWindow? display = null)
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

        var owner = display ?? this;
        var content = new DockPanel { Margin = new Thickness(20, 16, 20, 18) };
        // Fylr's themed window: rounded, Mica or the theme surface, light and dark, like every other Fylr dialog.
        var dialog = owner.PickerWindow("Fylr Updates", content, 500, 390, owner, resizable: true);
        dialog.MinWidth = 380;
        dialog.MinHeight = 300;
        dialog.ShowActivated = activate;
        var title = Text("Fylr Updates", 20, Ink, FontWeights.SemiBold);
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
        close.SetResourceReference(BackgroundProperty, "FylrPickerActionFill");
        buttons.Children.Add(close);
        var action = ButtonFor("Check for updates", () => _ = RunUpdateAction());
        action.Margin = new Thickness(8, 0, 0, 0);
        action.Padding = Box(12, 6);
        action.SetResourceReference(BackgroundProperty, "FylrPickerPrimaryFill");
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
        dialog.Loaded += (_, _) => owner.PositionUpdateWindow(dialog);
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
            // The window's own title already says "Fylr Updates"; the heading only adds the new version.
            title.Visibility = notesPanel.Visibility;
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
        PlayFeedback(FeedbackCue.Notification);
        var icon = trayIcon;
        if (icon == null)
        {
            if (desktopUpdateIcon == null)
            {
                desktopUpdateIcon = CreateNotificationIcon();
                desktopUpdateIcon.Text = "Fylr Updates";
                desktopUpdateIcon.Icon = System.Drawing.SystemIcons.Application;
                desktopUpdateIcon.Visible = true;
            }
            icon = desktopUpdateIcon;
            desktopUpdateTimer.Stop();
            desktopUpdateTimer.Start();
        }
        icon.ShowBalloonTip(10000, $"Fylr {version} is available", "Open Fylr to read the release notes and update.", Forms.ToolTipIcon.Info);
    }

    void DisposeDesktopUpdateNotification() => TakeDesktopUpdateIcon()?.Dispose();

    Forms.NotifyIcon? TakeDesktopUpdateIcon()
    {
        desktopUpdateTimer.Stop();
        var icon = desktopUpdateIcon;
        desktopUpdateIcon = null;
        return icon;
    }
}
