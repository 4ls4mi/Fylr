using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    const int CaptionButtonDown = 0x00A1, MovingWindow = 0x0216, ExitWindowMove = 0x0232;
    const int CaptionHit = 2, EscapeKey = 0x1B, LeftButtonKey = 0x01, RightButtonKey = 0x02, SwapMouseButtons = 23;
    const int DragWidth = 68, DragHeight = 69;
    const int WindowCloaked = 14;
    const string WindowDockHelp = "Drag the Fylr title onto another Fylr window’s tabs to join the windows.";
    DockPoint? windowDockStart;
    bool windowDockMoved;
    bool joinedIntoAnotherWindow;
    HwndSourceHook? windowDockHook;
    FylrWindow? windowDockTarget;
    Popup? windowDockCue;

    void InitializeWindowDocking()
    {
        AutomationProperties.SetHelpText(this, WindowDockHelp);
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source)
            {
                // HwndSource keeps only a weak reference to this delegate.
                windowDockHook = WindowDockingMessage;
                source.AddHook(windowDockHook);
            }
        };
        Closed += (_, _) =>
        {
            windowDockHook = null;
            ShowWindowDockCue(null);
        };
    }

    void AttachWindowDockingHandle(Panel handle)
    {
        handle.Background = Brushes.Transparent;
        handle.Cursor = Cursors.SizeAll;
        handle.ToolTip = WindowDockHelp;
        AutomationProperties.SetHelpText(handle, WindowDockHelp);
        WindowChrome.SetIsHitTestVisibleInChrome(handle, true);
        handle.PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (args.ClickCount == 2)
            {
                args.Handled = true;
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                return;
            }
            if (PresentationSource.FromVisual(this) is not HwndSource source || !GetCursorPos(out var cursor))
                return;

            args.Handled = true;
            windowDockStart = cursor;
            try
            {
                // Hand the gesture back to the caption so Windows retains its normal move,
                // restore-from-maximized and snap behavior.
                var packedPoint = (IntPtr)unchecked((int)((uint)(ushort)cursor.X | ((uint)(ushort)cursor.Y << 16)));
                SendMessage(source.Handle, CaptionButtonDown, (IntPtr)CaptionHit, packedPoint);
            }
            finally
            {
                windowDockStart = null;
                windowDockMoved = false;
                ShowWindowDockCue(null);
            }
        };
    }

    IntPtr WindowDockingMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (windowDockStart is not { } start) return IntPtr.Zero;
        if (message == MovingWindow && GetCursorPos(out var cursor))
        {
            windowDockMoved |= Math.Abs(cursor.X - start.X) >= GetSystemMetrics(DragWidth) ||
                Math.Abs(cursor.Y - start.Y) >= GetSystemMetrics(DragHeight);
            if (windowDockMoved) ShowWindowDockCue(WindowDockTargetAtPoint(hwnd, cursor));
        }
        if (message == ExitWindowMove)
        {
            var primaryKey = GetSystemMetrics(SwapMouseButtons) == 0 ? LeftButtonKey : RightButtonKey;
            var released = GetAsyncKeyState(primaryKey) >= 0 && GetAsyncKeyState(EscapeKey) >= 0;
            var target = released && windowDockTarget != null && GetCursorPos(out var end)
                ? WindowDockTargetAtPoint(hwnd, end)
                : null;
            ShowWindowDockCue(null);
            if (target != null) Dispatcher.BeginInvoke(() => JoinWindow(target), DispatcherPriority.Input);
        }
        return IntPtr.Zero;
    }

    FylrWindow? WindowDockTargetAtPoint(IntPtr movingHandle, DockPoint cursor)
    {
        var screenPoint = new Point(cursor.X, cursor.Y);
        var candidateWindows = new Dictionary<IntPtr, FylrWindow>();
        foreach (Window window in Application.Current.Windows)
        {
            if (window is not FylrWindow candidate || candidate == this || !candidate.IsVisible ||
                !candidate.IsEnabled || candidate.WindowState == WindowState.Minimized || candidate.tabHost is not { IsLoaded: true } strip)
                continue;

            var handle = new WindowInteropHelper(candidate).Handle;
            if (IsWindowEnabled(handle) && new Rect(strip.RenderSize).Contains(strip.PointFromScreen(screenPoint)))
                candidateWindows.Add(handle, candidate);
        }
        if (candidateWindows.Count == 0) return null;

        // Find the visible target under the moving window without docking through another app.
        var cueHandle = windowDockCue?.Child is { } cue && PresentationSource.FromVisual(cue) is HwndSource cueSource
            ? cueSource.Handle
            : IntPtr.Zero;
        FylrWindow? target = null;
        EnumWindows((window, _) =>
        {
            if (window == movingHandle || window == cueHandle || !IsWindowVisible(window) || IsIconic(window))
                return true;
            if (!GetWindowRect(window, out var rect) || !rect.Contains(cursor))
                return true;
            if (DwmGetWindowAttribute(window, WindowCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            candidateWindows.TryGetValue(window, out target);
            return false;
        }, IntPtr.Zero);
        return target;
    }

    void ShowWindowDockCue(FylrWindow? target)
    {
        if (target == windowDockTarget) return;
        if (windowDockCue is { } previous)
        {
            previous.IsOpen = false;
            previous.PlacementTarget = null;
            windowDockCue = null;
        }
        windowDockTarget = target;
        if (target?.tabHost is not { } strip) return;

        windowDockCue = new Popup
        {
            AllowsTransparency = true,
            Placement = PlacementMode.Center,
            PlacementTarget = strip,
            IsHitTestVisible = false,
            Child = new Border
            {
                Width = strip.ActualWidth,
                Height = Math.Max(strip.ActualHeight, 36),
                BorderBrush = Violet,
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(8),
                Background = ThemeBrush(FoundryTheme.CopperWash),
                Child = new TextBlock
                {
                    Text = "Drop to join windows",
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Ink,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        };
        windowDockCue.IsOpen = true;
    }

    void JoinWindow(FylrWindow target)
    {
        if (target == this || !target.IsVisible || target.WindowState == WindowState.Minimized || !IsVisible ||
            joinedIntoAnotherWindow) return;
        CaptureBrowserScroll();
        var active = target.tabs.Count + currentTab;
        target.tabs.AddRange(tabs);
        target.SwitchTab(active);
        joinedIntoAnotherWindow = true;
        Close();
        target.Activate();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DockPoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DockRect
    {
        public int Left, Top, Right, Bottom;
        public readonly bool Contains(DockPoint point) =>
            point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;
    }

    delegate bool EnumDockWindow(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumDockWindow callback, IntPtr data);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out DockPoint point);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out DockRect rect);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
