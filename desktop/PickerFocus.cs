using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Fylr;

// Brings Fylr's picker to the front the moment it appears. The picker is opened on behalf of another program while that
// program's own dialog has just disappeared, so Windows' focus-stealing protection would otherwise let it open behind,
// or hand focus to an unrelated window.
static class PickerFocus
{
    public static void Bring(Window window) => Bring(new WindowInteropHelper(window).Handle, window);

    // Gives focus to another program's window while Fylr still has it, so that closing the picker does not let Windows
    // pick some unrelated window to activate first.
    public static void Return(IntPtr window) => Bring(window, null);

    static void Bring(IntPtr handle, Window? window)
    {
        if (handle == IntPtr.Zero) return;
        var foreground = GetForegroundWindow();
        var foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
        var thisThread = GetCurrentThreadId();
        var attached = foregroundThread != 0 && foregroundThread != thisThread && AttachThreadInput(thisThread, foregroundThread, true);
        try
        {
            SetForegroundWindow(handle);
            BringWindowToTop(handle);
        }
        finally
        {
            if (attached) AttachThreadInput(thisThread, foregroundThread, false);
        }
        window?.Activate();
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool AttachThreadInput(uint from, uint to, [MarshalAs(UnmanagedType.Bool)] bool attach);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool BringWindowToTop(IntPtr window);
}
