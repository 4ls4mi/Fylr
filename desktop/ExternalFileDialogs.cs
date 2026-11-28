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
    static readonly int[] ReadinessRetryMilliseconds = [16, 32, 64, 96];
    readonly Dispatcher dispatcher;
    readonly Func<WindowsOpenDialog, string[]?> chooseFiles;
    readonly WinEventProc onForegroundChanged;
    readonly HashSet<(IntPtr Window, uint Thread)> handled = [];
    IntPtr hook;
    IntPtr showHook;
    IntPtr pendingWindow;
    bool inspectionQueued;
    bool processing;
    int generation;

    public bool IsRunning => hook != IntPtr.Zero;
    public bool IsBusy => processing;

    public ExternalFileDialogs(Dispatcher dispatcher, Func<WindowsOpenDialog, string[]?> chooseFiles)
    {
        this.dispatcher = dispatcher;
        this.chooseFiles = chooseFiles;
        onForegroundChanged = OnForegroundChanged;
    }

    public bool Start()
    {
        if (!IsRunning)
        {
            hook = SetWinEventHook(ForegroundEvent, ForegroundEvent, IntPtr.Zero, onForegroundChanged, 0, 0, SkipOwnProcess);
            if (IsRunning)
            {
                showHook = SetWinEventHook(ObjectShowEvent, ObjectShowEvent, IntPtr.Zero, onForegroundChanged, 0, 0, SkipOwnProcess);
                HiddenOpenDialog.SetGuardPrewarmingEnabled(true);
                _ = Task.Run(WindowsOpenDialog.PrepareAutomation);
            }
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
        handled.Clear();
        HiddenOpenDialog.SetGuardPrewarmingEnabled(false);
    }

    void OnForegroundChanged(IntPtr eventHook, uint eventType, IntPtr window, int objectId, int childId, uint threadId, uint time)
    {
        if ((eventHook != hook && eventHook != showHook) || objectId != 0 || childId != 0 || window == IntPtr.Zero ||
            (eventType == ObjectShowEvent && !WindowsOpenDialog.IsForegroundWindow(window))) return;
        pendingWindow = window;
        QueueInspection();
    }

    void QueueInspection()
    {
        if (!IsRunning || processing || inspectionQueued || pendingWindow == IntPtr.Zero) return;
        inspectionQueued = true;
        dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(InspectForeground));
    }

    async void InspectForeground()
    {
        inspectionQueued = false;
        if (!IsRunning || processing) return;
        var window = pendingWindow;
        pendingWindow = IntPtr.Zero;
        var thread = WindowsOpenDialog.GetDialogCandidateThread(window);
        if (thread == 0 || handled.Contains((window, thread))) return;
        var currentGeneration = generation;
        processing = true;
        try
        {
            var dialog = await Task.Run(() => WindowsOpenDialog.Inspect(window, thread));
            for (var retry = 0; dialog == null && retry < ReadinessRetryMilliseconds.Length; retry++)
            {
                await Task.Delay(ReadinessRetryMilliseconds[retry]);
                if (currentGeneration != generation || !WindowsOpenDialog.IsForegroundWindow(window) ||
                    WindowsOpenDialog.GetDialogCandidateThread(window) != thread) return;
                dialog = await Task.Run(() => WindowsOpenDialog.Inspect(window, thread));
            }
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
            QueueInspection();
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
