using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Fylr;

// Covers a recognized native file dialog with a plain Fylr-owned window the moment it appears, so the Windows picker is
// not seen while Fylr inspects it and builds its own. Nothing is asked of the other application (an earlier approach moved
// its window, which only happens once that application answers), so the cover goes up as fast as Windows tells Fylr about
// the dialog. The cover never takes focus or clicks. If Fylr stops for any reason the cover disappears with it and the
// dialog is simply there, and a timer removes it if Fylr neither takes the dialog over nor releases it.
static class DialogConcealment
{
    const int ReleaseAfterMilliseconds = 6000;
    const int OffScreen = -32000;
    const uint NoSize = 0x0001, NoZOrder = 0x0004, NoActivate = 0x0010, ShowWindowFlag = 0x0040;
    const int ExStyle = -20, ExTransparent = 0x20, ExToolWindow = 0x80, ExNoActivate = 0x08000000;
    static readonly IntPtr TopMost = new(-1);
    static readonly object gate = new();
    static Window? cover;
    static IntPtr coverHandle;
    static IntPtr covered;
    static Timer? failsafe;

    // Creates the (offscreen, idle) cover ahead of time so the first dialog does not wait for window creation.
    public static void Prewarm() => Application.Current?.Dispatcher.BeginInvoke(new Action(EnsureCover),
        System.Windows.Threading.DispatcherPriority.ApplicationIdle);

    public static bool Conceal(IntPtr window)
    {
        var covering = false;
        Run(() =>
        {
            if (IsIconic(window) || IsZoomed(window) || !VisibleBounds(window, out var rect) ||
                rect.Right <= rect.Left || rect.Bottom <= rect.Top) return;
            EnsureCover();
            if (coverHandle == IntPtr.Zero) return;
            lock (gate)
            {
                covered = window;
                failsafe?.Dispose();
                failsafe = new Timer(_ => Release(window), null, ReleaseAfterMilliseconds, Timeout.Infinite);
            }
            SetWindowPos(coverHandle, TopMost, rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top,
                NoActivate | ShowWindowFlag);
            covering = true;
        });
        return covering;
    }

    public static void Release(IntPtr window)
    {
        lock (gate)
        {
            if (covered != window) return;
            covered = IntPtr.Zero;
            failsafe?.Dispose();
            failsafe = null;
        }
        Run(() =>
        {
            if (coverHandle != IntPtr.Zero)
                SetWindowPos(coverHandle, IntPtr.Zero, OffScreen, OffScreen, 100, 100, NoActivate | NoZOrder);
        });
    }

    public static void ReleaseAll()
    {
        IntPtr window;
        lock (gate) window = covered;
        if (window != IntPtr.Zero) Release(window);
    }

    static void Run(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null) return;
        if (dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    static void EnsureCover()
    {
        if (cover != null) return;
        var window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
            Topmost = true, Focusable = false, Width = 100, Height = 100, Left = OffScreen, Top = OffScreen,
            WindowStartupLocation = WindowStartupLocation.Manual, Background = new SolidColorBrush(Color.FromRgb(0x16, 0x14, 0x22))
        };
        window.Show();
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) { window.Close(); return; }
        SetWindowLong(handle, ExStyle, GetWindowLong(handle, ExStyle) | ExTransparent | ExToolWindow | ExNoActivate);
        cover = window;
        coverHandle = handle;
    }

    // The visible frame, without the invisible resize margins Windows adds around a window.
    static bool VisibleBounds(IntPtr window, out Rect rect)
    {
        if (DwmGetWindowAttribute(window, 9, out rect, Marshal.SizeOf<Rect>()) == 0) return true;
        return GetWindowRect(window, out rect);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect value, int size);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
