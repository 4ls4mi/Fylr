using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Fylr;

sealed class ExternalFileDialogs
{
    const uint ForegroundEvent = 0x0003;
    const uint ObjectShowEvent = 0x8002;
    const uint SkipOwnProcess = 0x0002;
    readonly DispatcherTimer foregroundReady;
    readonly Func<WindowsOpenDialog, string[]?> chooseFiles;
    readonly WinEventProc onForegroundChanged;
    readonly HashSet<(IntPtr Window, uint Thread)> handled = [];
    IntPtr hook;
    IntPtr showHook;
    IntPtr pendingWindow;
    bool processing;
    int generation;

    public bool IsRunning => hook != IntPtr.Zero;
    public bool IsBusy => processing;

    public ExternalFileDialogs(Dispatcher dispatcher, Func<WindowsOpenDialog, string[]?> chooseFiles)
    {
        this.chooseFiles = chooseFiles;
        onForegroundChanged = OnForegroundChanged;
        foregroundReady = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        foregroundReady.Tick += (_, _) => InspectForeground();
    }

    public bool Start()
    {
        if (!IsRunning)
        {
            hook = SetWinEventHook(ForegroundEvent, ForegroundEvent, IntPtr.Zero, onForegroundChanged, 0, 0, SkipOwnProcess);
            if (IsRunning)
                showHook = SetWinEventHook(ObjectShowEvent, ObjectShowEvent, IntPtr.Zero, onForegroundChanged, 0, 0, SkipOwnProcess);
        }
        return IsRunning;
    }

    public void Stop()
    {
        if (!IsRunning) return;
        UnhookWinEvent(hook);
        if (showHook != IntPtr.Zero) UnhookWinEvent(showHook);
        hook = IntPtr.Zero;
        showHook = IntPtr.Zero;
        generation++;
        pendingWindow = IntPtr.Zero;
        foregroundReady.Stop();
        handled.Clear();
    }

    void OnForegroundChanged(IntPtr eventHook, uint eventType, IntPtr window, int objectId, int childId, uint threadId, uint time)
    {
        if ((eventHook != hook && eventHook != showHook) || objectId != 0 || childId != 0 || window == IntPtr.Zero ||
            (eventType == ObjectShowEvent && !WindowsOpenDialog.IsForegroundWindow(window))) return;
        pendingWindow = window;
        foregroundReady.Stop();
        foregroundReady.Start();
    }

    async void InspectForeground()
    {
        foregroundReady.Stop();
        if (!IsRunning || processing) return;
        var window = pendingWindow;
        pendingWindow = IntPtr.Zero;
        var thread = WindowsOpenDialog.GetDialogThread(window);
        if (thread == 0 || handled.Contains((window, thread))) return;
        var currentGeneration = generation;
        processing = true;
        try
        {
            var dialog = await Task.Run(() => WindowsOpenDialog.Inspect(window, thread));
            if (currentGeneration != generation || dialog == null || !dialog.IsForeground) return;
            handled.RemoveWhere(item => !WindowsOpenDialog.HasThread(item.Window, item.Thread));
            handled.Add((window, thread));
            var files = chooseFiles(dialog);
            if (files is not { Length: > 0 }) return;
            // Return to the confirmed owner as soon as Windows re-enables it.
            for (var attempt = 0; attempt < 5 && !dialog.IsAvailable && currentGeneration == generation; attempt++)
                await Task.Delay(50);
            if (currentGeneration == generation) await Task.Run(() => dialog.Submit(files));
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally
        {
            processing = false;
            if (IsRunning && pendingWindow != IntPtr.Zero) foregroundReady.Start();
        }
    }

    delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint threadId, uint time);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc callback,
        uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool UnhookWinEvent(IntPtr hook);
}
