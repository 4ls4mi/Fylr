using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using FormsScreen = System.Windows.Forms.Screen;

namespace Fylr;

sealed record WindowLayoutSnapshot(string? Target, string Monitor, int X, int Y, int Width, int Height,
    int Dpi, bool Maximized, double SidebarWidth, bool PreviewVisible, double PreviewWidth)
{
    const int MaxRememberedTargets = 24;

    internal bool IsUsable => !string.IsNullOrEmpty(Monitor) && Monitor.Length <= 128 &&
        Width is >= 100 and <= 65536 && Height is >= 100 and <= 65536 && Dpi is >= 48 and <= 768 &&
        X is >= -65536 and <= 65536 && Y is >= -65536 and <= 65536 &&
        SidebarWidth is >= 126 and <= 324 && PreviewWidth is >= 180 and <= 560;

    internal static WindowLayoutSnapshot? ForTarget(Preferences settings, string? target) =>
        target == null ? null : settings.WindowLayouts?.Take(MaxRememberedTargets).FirstOrDefault(layout =>
            layout != null && layout.IsUsable && string.Equals(layout.Target, target, StringComparison.OrdinalIgnoreCase));

    internal static void Remember(Preferences settings, WindowLayoutSnapshot layout, bool rememberAsLast)
    {
        if (rememberAsLast || settings.LastWindowLayout is not { IsUsable: true })
            settings.LastWindowLayout = layout with { Target = null };
        if (layout.Target == null) return;
        settings.WindowLayouts = [layout, .. (settings.WindowLayouts ?? []).Where(item => item != null &&
            item.IsUsable && item.Target is { Length: > 0 and <= 2048 } &&
            !string.Equals(item.Target, layout.Target, StringComparison.OrdinalIgnoreCase)).Take(MaxRememberedTargets - 1)];
    }

    internal (int X, int Y, int Width, int Height) Fit(int workWidth, int workHeight, int dpi)
    {
        var scale = (double)dpi / Dpi;
        var width = Math.Clamp((int)Math.Round(Width * scale), Math.Min(workWidth, (int)Math.Ceiling(850 * dpi / 96.0)), workWidth);
        var height = Math.Clamp((int)Math.Round(Height * scale), Math.Min(workHeight, (int)Math.Ceiling(560 * dpi / 96.0)), workHeight);
        return (Math.Clamp((int)Math.Round(X * scale), 0, workWidth - width),
            Math.Clamp((int)Math.Round(Y * scale), 0, workHeight - height), width, height);
    }
}

sealed partial class FylrWindow
{
    const int PreviewMargin = 18;
    const double MinimumPreviewWidth = 180;
    const double MaximumPreviewWidth = 560;
    ColumnDefinition layoutSidebarColumn = null!;
    ColumnDefinition layoutPreviewColumn = null!;
    GridSplitter layoutPreviewDivider = null!;
    string? windowLayoutTarget;
    WindowLayoutSnapshot? observedWindowLayout;
    WindowLayoutSnapshot? updateRestartLayout;
    HwndSourceHook? windowLayoutHook;
    bool previewPaneEnabled;
    bool layoutPreviewDividerDragging;
    bool windowMovingOrResizing;
    bool windowLayoutTracking;
    double preferredPreviewWidth = 266;

    bool IsPreviewPaneEnabled => browserSession == null ? prefs.Preview : previewPaneEnabled;

    static string? WindowLayoutTarget(BrowserActivation activation)
    {
        var target = activation.Archive is { } archive ? WindowsLocationPrefix + archive :
            activation.Location == "--this-pc" ? ThisPc : activation.Location;
        if (target is not { Length: > 0 and <= 2048 }) return null;
        return Path.IsPathFullyQualified(target) ? Path.TrimEndingDirectorySeparator(target) : target;
    }

    void InitializeWindowLayout(string? target, int additionalWindows, bool targetAlreadyOpen)
    {
        windowLayoutTarget = updateRestartLayout?.Target ?? target;
        var locationLayout = targetAlreadyOpen ? null : WindowLayoutSnapshot.ForTarget(prefs, windowLayoutTarget);
        if (updateRestartLayout == null && UseTaskManagerDefaultSize(locationLayout)) locationLayout = null;
        var savedLayout = updateRestartLayout ?? locationLayout ?? (!IsTaskManagerLocation(windowLayoutTarget) && prefs.LastWindowLayout is { IsUsable: true } last ? last : null);
        if (savedLayout != null && additionalWindows > 0 && locationLayout == null && updateRestartLayout == null)
        {
            // Cascade newly opened windows that don't have a placement of their own.
            var step = (1 + (additionalWindows - 1) % 6) * 30 * savedLayout.Dpi / 96;
            savedLayout = savedLayout with { X = savedLayout.X + step, Y = savedLayout.Y + step, Maximized = false };
        }

        previewPaneEnabled = savedLayout?.PreviewVisible ?? prefs.Preview;
        preferredPreviewWidth = savedLayout?.PreviewWidth ?? preferredPreviewWidth;
        if (savedLayout != null) prefs.SidebarWidth = savedLayout.SidebarWidth;
        ApplyNavigationPanelMode();
        if (previewPaneSetting != null) previewPaneSetting.IsChecked = previewPaneEnabled;
        UpdatePreview();

        SourceInitialized += (_, _) =>
        {
            if (savedLayout != null) RestoreWindowPlacement(savedLayout);
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            if (source == null) return;
            windowLayoutHook = TrackWindowSizeMove;
            source.AddHook(windowLayoutHook);
            Closed += (_, _) => windowLayoutHook = null;
        };
        Loaded += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (windowLayoutTracking) return;
            windowLayoutTracking = true;
            RecordWindowLayout(initial: true);
        }, DispatcherPriority.Loaded);
        LocationChanged += (_, _) => QueueWindowLayoutCapture();
        SizeChanged += (_, _) => QueueWindowLayoutCapture();
        StateChanged += (_, _) => QueueWindowLayoutCapture();
        Closing += (_, _) => FlushPendingWindowLayout();
    }

    IntPtr TrackWindowSizeMove(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0231) windowMovingOrResizing = true; // WM_ENTERSIZEMOVE
        if (message == 0x0232) // WM_EXITSIZEMOVE
        {
            windowMovingOrResizing = false;
            QueueWindowLayoutCapture();
        }
        return IntPtr.Zero;
    }

    DispatcherOperation? pendingLayoutCapture;
    long pendingLayoutEdit;

    void QueueWindowLayoutCapture()
    {
        if (browserSession == null || !windowLayoutTracking || windowMovingOrResizing || !IsVisible || explorerFullScreen != null ||
            WindowState == WindowState.Minimized || taskManagerCompactWindow) return;
        pendingLayoutEdit = browserSession.NextWindowLayoutEdit();
        if (pendingLayoutCapture?.Status == DispatcherOperationStatus.Pending) return;
        pendingLayoutCapture = Dispatcher.BeginInvoke(() => RecordWindowLayout(), DispatcherPriority.Background);
    }

    void FlushPendingWindowLayout()
    {
        if (pendingLayoutCapture?.Abort() == true) RecordWindowLayout();
    }

    void RecordWindowLayout(bool initial = false)
    {
        if (browserSession == null || !windowLayoutTracking || windowMovingOrResizing || joinedIntoAnotherWindow || explorerFullScreen != null ||
            taskManagerCompactWindow || ReadWindowLayout() is not { } layout || layout == observedWindowLayout) return;
        if (!initial && observedWindowLayout is { } old && (old.Width != layout.Width || old.Height != layout.Height))
            PlayFeedback(FeedbackCue.Resize);
        observedWindowLayout = layout;
        if (!initial || (prefs.LastWindowLayout is not { IsUsable: true } ||
            (windowLayoutTarget != null && WindowLayoutSnapshot.ForTarget(prefs, windowLayoutTarget) == null)))
            browserSession.RecordWindowLayout(layout, initial ? 0 : pendingLayoutEdit);
    }

    WindowLayoutSnapshot? ReadWindowLayout(bool allowMinimized = false)
    {
        if (!IsVisible || (!allowMinimized && WindowState == WindowState.Minimized)) return null;
        if (explorerFullScreen is { } fullscreen) return fullscreen.Layout;
        var handle = new WindowInteropHelper(this).Handle;
        var placement = new NativeWindowPlacement { Length = Marshal.SizeOf<NativeWindowPlacement>() };
        if (handle == IntPtr.Zero || !GetWindowPlacement(handle, ref placement) ||
            (!allowMinimized && placement.ShowCommand == 2)) return null;
        var monitor = FormsScreen.FromHandle(handle);
        var bounds = placement.NormalPosition;
        var maximized = placement.ShowCommand == 3 || (placement.ShowCommand == 2 && (placement.Flags & 0x0002) != 0);
        var layout = new WindowLayoutSnapshot(windowLayoutTarget, monitor.DeviceName,
            bounds.Left - monitor.Bounds.Left, bounds.Top - monitor.Bounds.Top, bounds.Right - bounds.Left,
            bounds.Bottom - bounds.Top, MonitorDpi(handle), maximized, prefs.NavigationPanelMode == "Full" ? layoutSidebarColumn.Width.Value : prefs.SidebarWidth,
            previewPaneEnabled, preferredPreviewWidth);
        return layout.IsUsable ? layout : null;
    }

    void RestoreWindowPlacement(WindowLayoutSnapshot layout)
    {
        var monitor = FormsScreen.AllScreens.FirstOrDefault(screen => screen.DeviceName == layout.Monitor) ??
            FormsScreen.PrimaryScreen;
        if (monitor == null) return;

        var handle = new WindowInteropHelper(this).Handle;
        var work = monitor.WorkingArea;
        if (work.Width <= 0 || work.Height <= 0) return;
        if (FormsScreen.FromHandle(handle).DeviceName != monitor.DeviceName)
            Native.SetWindowPos(handle, IntPtr.Zero, work.Left, work.Top, 0, 0, 0x0001 | 0x0004 | 0x0010);

        var dpi = MonitorDpi(handle);
        var (x, y, width, height) = layout.Fit(work.Width, work.Height, dpi);
        MinWidth = Math.Min(MinWidth, work.Width * 96.0 / dpi);
        MinHeight = Math.Min(MinHeight, work.Height * 96.0 / dpi);
        // Get/SetWindowPlacement use workspace coordinates for an ordinary window. These
        // offsets are relative to the work area, even with a taskbar on the left or top.
        var left = monitor.Bounds.Left + x;
        var top = monitor.Bounds.Top + y;
        var placement = new NativeWindowPlacement
        {
            Length = Marshal.SizeOf<NativeWindowPlacement>(),
            ShowCommand = layout.Maximized ? 3 : 1,
            NormalPosition = new PlacementRect { Left = left, Top = top, Right = left + width, Bottom = top + height }
        };
        SetWindowPlacement(handle, ref placement);
    }

    GridSplitter BuildPreviewDivider()
    {
        var splitter = new GridSplitter
        {
            Width = 7, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndCurrent,
            Background = Clear, ToolTip = "Drag to resize the preview pane", ShowsPreview = false,
            Margin = new Thickness(-3, 22, 0, 18), Visibility = Visibility.Collapsed,
            Template = (ControlTemplate)FindResource("SidebarDivider")
        };
        System.Windows.Automation.AutomationProperties.SetName(splitter, "Resize preview pane");
        splitter.DragStarted += (_, _) => layoutPreviewDividerDragging = true;
        splitter.DragCompleted += (_, args) =>
        {
            layoutPreviewDividerDragging = false;
            if (!args.Canceled) RememberPreviewWidth();
            else RefreshPreviewWidth();
        };
        splitter.KeyUp += (_, args) => { if (args.Key is Key.Left or Key.Right) RememberPreviewWidth(); };
        return splitter;
    }

    void ShowPreviewPaneColumn(bool visible)
    {
        if (previewBorder == null) return;
        previewBorder.Visibility = layoutPreviewDivider.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        RefreshPreviewWidth();
    }

    void RefreshPreviewWidth()
    {
        if (layoutPreviewDividerDragging) return;
        if (previewBorder?.Visibility != Visibility.Visible)
        {
            layoutPreviewColumn.MinWidth = 0;
            layoutPreviewColumn.Width = new GridLength(0);
            return;
        }

        var available = (layoutPreviewDivider.Parent as Grid)?.ActualWidth ?? 0;
        var max = Math.Clamp((available > 0 ? available - 258 : MaximumPreviewWidth + PreviewMargin),
            MinimumPreviewWidth + PreviewMargin, MaximumPreviewWidth + PreviewMargin);
        layoutPreviewColumn.MaxWidth = max;
        layoutPreviewColumn.MinWidth = MinimumPreviewWidth + PreviewMargin;
        layoutPreviewColumn.Width = new GridLength(Math.Min(preferredPreviewWidth + PreviewMargin, max));
    }

    void RememberPreviewWidth()
    {
        preferredPreviewWidth = Math.Clamp(layoutPreviewColumn.Width.Value - PreviewMargin,
            MinimumPreviewWidth, MaximumPreviewWidth);
        QueueWindowLayoutCapture();
    }

    static int MonitorDpi(IntPtr handle)
    {
        var dpi = GetDpiForWindow(handle);
        return dpi is >= 48 and <= 768 ? dpi : 96;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PlacementRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeWindowPlacement
    {
        public int Length, Flags, ShowCommand, MinX, MinY, MaxX, MaxY;
        public PlacementRect NormalPosition;
    }

    [DllImport("user32")]
    static extern bool GetWindowPlacement(IntPtr window, ref NativeWindowPlacement placement);

    [DllImport("user32")]
    static extern bool SetWindowPlacement(IntPtr window, ref NativeWindowPlacement placement);

    [DllImport("user32")]
    static extern int GetDpiForWindow(IntPtr window);
}
