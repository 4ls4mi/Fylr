using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Fylr;

// Moves a recognized native file dialog off-screen the moment it appears, so the Windows picker is not on
// screen while Fylr inspects it and prepares its own. The move is posted to the dialog's thread
// (SWP_ASYNCWINDOWPOS), so a busy application can never block Fylr. The dialog keeps its visible/foreground
// state, so inspection works exactly as before. Every concealment is released: by Fylr as soon as it has hidden
// the dialog or decided to leave it alone, and by a short timer if neither happens.
static class DialogConcealment
{
    const int Hidden = -32000;
    const int ReleaseAfterMilliseconds = 4000;
    const uint NoSize = 0x0001, NoZOrder = 0x0004, NoActivate = 0x0010, AsyncPosition = 0x4000;
    static readonly object gate = new();
    static readonly Dictionary<IntPtr, Concealed> active = [];

    sealed record Concealed(Rect Original, Timer Failsafe);

    public static bool Conceal(IntPtr window)
    {
        lock (gate)
        {
            if (active.ContainsKey(window)) return true;
            if (IsIconic(window) || IsZoomed(window) || !GetWindowRect(window, out var rect) ||
                rect.Left <= Hidden / 2 || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return false;
            var failsafe = new Timer(_ => Release(window), null, ReleaseAfterMilliseconds, Timeout.Infinite);
            if (!SetWindowPos(window, IntPtr.Zero, Hidden, Hidden, 0, 0, NoSize | NoZOrder | NoActivate | AsyncPosition))
            {
                failsafe.Dispose();
                return false;
            }
            active[window] = new Concealed(rect, failsafe);
            return true;
        }
    }

    public static void Release(IntPtr window)
    {
        Concealed? state;
        lock (gate)
        {
            if (!active.Remove(window, out state)) return;
            state.Failsafe.Dispose();
        }
        // Posted after the concealing move, so the two run in order on the dialog's own thread.
        SetWindowPos(window, IntPtr.Zero, state.Original.Left, state.Original.Top, 0, 0,
            NoSize | NoZOrder | NoActivate | AsyncPosition);
    }

    public static void ReleaseAll()
    {
        IntPtr[] windows;
        lock (gate) windows = [.. active.Keys];
        foreach (var window in windows) Release(window);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
