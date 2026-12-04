using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Fylr;

sealed class ExternalFileDialogs
{
    const uint ForegroundEvent = 0x0003;
    const uint ObjectDestroyEvent = 0x8001;
    const uint ObjectShowEvent = 0x8002;
    const uint SkipOwnProcess = 0x0002;
    static readonly int[] ReadinessRetryMilliseconds = [40, 80, 120, 180, 250, 350, 500];
    readonly Dispatcher dispatcher;
    readonly Func<WindowsOpenDialog, string[]?> chooseFiles;
    readonly WinEventProc onForegroundChanged;
    readonly HashSet<(IntPtr Window, uint Thread)> handled = [];
    readonly Dictionary<(IntPtr Window, uint Thread), long> lastInspected = [];
    readonly HashSet<(IntPtr Window, uint Thread)> deferredInspection = [];
    readonly HashSet<(IntPtr Window, uint Thread)> concealAttempted = [];
    CancellationTokenSource? pendingSubmission;
    readonly DispatcherTimer foregroundCheck;
    Task<FileDialogInspection>? inspectionTask;
    (IntPtr Window, uint Thread, int Generation) inspectionIdentity;
    IntPtr hook;
    IntPtr showHook;
    IntPtr pendingWindow;
    IntPtr observedWindow;
    bool inspectionQueued;
    bool processing;
    int generation;

    public bool IsRunning => hook != IntPtr.Zero;
    public bool IsBusy => processing;
    public string Status { get; private set; } = "File-picker replacement is off.";

    public ExternalFileDialogs(Dispatcher dispatcher, Func<WindowsOpenDialog, string[]?> chooseFiles)
    {
        this.dispatcher = dispatcher;
        this.chooseFiles = chooseFiles;
        onForegroundChanged = OnForegroundChanged;
        // The cheap foreground check catches dialogs whose providers omit a show event.
        // Full UI Automation inspection runs only when a candidate changes or emits an event.
        foregroundCheck = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(750)
        };
        foregroundCheck.Tick += (_, _) => CheckForeground();
    }

    public bool Start()
    {
        if (!IsRunning)
        {
            hook = SetWinEventHook(ForegroundEvent, ForegroundEvent, IntPtr.Zero, onForegroundChanged, 0, 0, SkipOwnProcess);
            if (!IsRunning)
            {
                Status = "Windows could not start file-picker detection. Turn the option off and on to retry.";
                return false;
            }
            showHook = SetWinEventHook(ObjectDestroyEvent, ObjectShowEvent, IntPtr.Zero, onForegroundChanged, 0, 0, SkipOwnProcess);
            DialogConcealment.Prewarm();
            HiddenOpenDialog.SetGuardPrewarmingEnabled(true);
            _ = Task.Run(WindowsOpenDialog.PrepareAutomation);
            Status = "Watching for supported Windows file dialogs.";
            foregroundCheck.Start();
            CheckForeground();
        }
        return IsRunning;
    }

    public void Stop()
    {
        foregroundCheck.Stop();
        if (hook != IntPtr.Zero) UnhookWinEvent(hook);
        if (showHook != IntPtr.Zero) UnhookWinEvent(showHook);
        hook = IntPtr.Zero;
        showHook = IntPtr.Zero;
        generation++;
        pendingSubmission?.Cancel();
        pendingWindow = IntPtr.Zero;
        observedWindow = IntPtr.Zero;
        handled.Clear();
        lastInspected.Clear();
        deferredInspection.Clear();
        concealAttempted.Clear();
        DialogConcealment.ReleaseAll();
        HiddenOpenDialog.SetGuardPrewarmingEnabled(false);
        Status = "File-picker replacement is off.";
    }

    void CheckForeground()
    {
        if (!IsRunning || processing) return;
        var window = WindowsOpenDialog.ForegroundWindow;
        if (window == observedWindow) return;
        observedWindow = window;
        Consider(window);
    }

    void OnForegroundChanged(IntPtr eventHook, uint eventType, IntPtr window, int objectId, int childId, uint threadId, uint time)
    {
        if ((eventHook != hook && eventHook != showHook) || window == IntPtr.Zero) return;
        if (eventType == ObjectDestroyEvent)
        {
            if (objectId != 0 || childId != 0) return;
            handled.RemoveWhere(item => item.Window == window);
            concealAttempted.RemoveWhere(item => item.Window == window);
            DialogConcealment.Release(window);
            foreach (var key in new List<(IntPtr Window, uint Thread)>(lastInspected.Keys))
                if (key.Window == window) lastInspected.Remove(key);
            if (observedWindow == window) observedWindow = IntPtr.Zero;
            return;
        }
        // Native controls often appear after the top-level dialog's foreground event.
        // Resolve their show events back to that dialog instead of discarding them.
        var root = WindowsOpenDialog.RootWindow(window);
        if (root == IntPtr.Zero) return;
        // Do not wait for the dialog to become the foreground window: that comes later than its first appearance.
        TryConceal(root);
        if (!WindowsOpenDialog.IsForegroundWindow(root)) return;
        observedWindow = root;
        Consider(root);
    }

    void Consider(IntPtr window)
    {
        var thread = WindowsOpenDialog.GetDialogCandidateThread(window);
        if (!IsRunning || thread == 0) return;
        pendingWindow = window;
        // Get a recognizable file dialog out of sight right away, once per dialog, instead of leaving the Windows
        // picker on screen while the slower inspection runs. It is always released again (see InspectForeground).
        TryConceal(window);
        QueueInspection();
    }

    void TryConceal(IntPtr window)
    {
        if (!IsRunning || processing) return;
        var thread = WindowsOpenDialog.GetDialogCandidateThread(window);
        if (thread == 0) return;
        var identity = (window, thread);
        if (!handled.Contains(identity) && !lastInspected.ContainsKey(identity) &&
            !concealAttempted.Contains(identity) && WindowsOpenDialog.LooksLikeFileDialogEarly(window) &&
            concealAttempted.Add(identity))
            DialogConcealment.Conceal(window);
    }

    void QueueInspection()
    {
        if (!IsRunning || processing || inspectionQueued || pendingWindow == IntPtr.Zero) return;
        inspectionQueued = true;
        dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(InspectForeground));
    }

    async void InspectAfterCooldown(IntPtr window, uint thread, int delay)
    {
        var identity = (window, thread);
        if (!deferredInspection.Add(identity)) return;
        var currentGeneration = generation;
        await Task.Delay(delay);
        if (currentGeneration != generation) return;
        deferredInspection.Remove(identity);
        if (IsRunning && WindowsOpenDialog.IsForegroundWindow(window) &&
            WindowsOpenDialog.GetDialogCandidateThread(window) == thread) Consider(window);
    }

    async Task<FileDialogInspection> Inspect(IntPtr window, uint thread)
    {
        // Do not accumulate worker threads if a third-party Automation provider stalls.
        if (inspectionTask is { IsCompleted: false }) return new(null, "Windows file-dialog automation is still responding.");
        WindowsOpenDialog? delayed = null;
        if (inspectionTask is { } completed && inspectionIdentity == (window, thread, generation))
        {
            inspectionTask = null;
            if (WindowsOpenDialog.IsForegroundWindow(window) && WindowsOpenDialog.GetDialogThread(window) == thread)
            {
                var result = await completed;
                if (result.Dialog == null) return result;
                delayed = result.Dialog;
            }
        }
        // A reused HWND on the same UI thread is not the same dialog. Validate the cached
        // runtime/control identity on the bounded worker before the UI can hide anything.
        var task = Task.Run(() => delayed?.Revalidate() ?? WindowsOpenDialog.InspectWithStatus(window, thread));
        inspectionIdentity = (window, thread, generation);
        inspectionTask = task;
        try
        {
            var result = await task.WaitAsync(TimeSpan.FromSeconds(2));
            if (ReferenceEquals(inspectionTask, task)) inspectionTask = null;
            return result;
        }
        catch (TimeoutException)
        {
            ResumeAfterInspection(task);
            return new(null, "Windows file-dialog automation did not respond in time.");
        }
    }

    async void ResumeAfterInspection(Task<FileDialogInspection> task)
    {
        try { await task; }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException) { }
        // Keep a late result for the same dialog; inspect the current foreground candidate
        // if the user moved on. Never hide a window just because an old worker finished.
        if (IsRunning && ReferenceEquals(inspectionTask, task)) Consider(WindowsOpenDialog.ForegroundWindow);
    }

    async void InspectForeground()
    {
        inspectionQueued = false;
        if (!IsRunning || processing) return;
        var window = pendingWindow;
        pendingWindow = IntPtr.Zero;
        var thread = WindowsOpenDialog.GetDialogCandidateThread(window);
        var identity = (window, thread);
        if (thread == 0 || handled.Contains(identity)) return;
        // Coalesce bursts of child-control events without polling every native dialog repeatedly.
        if (lastInspected.TryGetValue(identity, out var previous) && Environment.TickCount64 - previous < 2000)
        {
            // Preserve a late control-ready event instead of losing it in the coalescing window.
            InspectAfterCooldown(window, thread, (int)Math.Max(1, 2000 - (Environment.TickCount64 - previous)));
            return;
        }
        var currentGeneration = generation;
        var applicationName = WindowsOpenDialog.ApplicationName(window);
        processing = true;
        try
        {
            var inspection = await Inspect(window, thread);
            var dialog = inspection.Dialog;
            for (var retry = 0; dialog == null && retry < ReadinessRetryMilliseconds.Length; retry++)
            {
                await Task.Delay(ReadinessRetryMilliseconds[retry]);
                if (currentGeneration != generation || !WindowsOpenDialog.IsForegroundWindow(window) ||
                    WindowsOpenDialog.GetDialogCandidateThread(window) != thread) return;
                inspection = await Inspect(window, thread);
                dialog = inspection.Dialog;
            }
            if (currentGeneration != generation) return;
            if (dialog == null || !dialog.IsForeground)
            {
                Status = applicationName + ": " + inspection.Reason + " The original dialog remains available.";
                return;
            }
            handled.RemoveWhere(item => !WindowsOpenDialog.HasThread(item.Window, item.Thread));
            handled.Add(identity);
            Status = applicationName + ": choosing files in Fylr.";
            var files = chooseFiles(dialog);
            if (files is not { Length: > 0 })
            {
                if (currentGeneration == generation)
                    Status = dialog.FailureReason is { } failure ? applicationName + ": " + failure :
                        "Watching for supported Windows file dialogs.";
                return;
            }
            // Return to the confirmed owner as soon as Windows re-enables it.
            for (var attempt = 0; attempt < 10 && !dialog.IsAvailable && currentGeneration == generation; attempt++)
                await Task.Delay(50);
            if (currentGeneration == generation)
            {
                using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                pendingSubmission = cancellation;
                var token = cancellation.Token;
                try
                {
                    var submitted = await Task.Run(() => dialog.Submit(files, token)).WaitAsync(token);
                    if (currentGeneration == generation)
                        Status = submitted ? "Selection sent to the original app for validation." :
                            "Windows kept the original dialog open. Complete the request there.";
                }
                catch (OperationCanceledException)
                {
                    // A delayed provider must never confirm a selection after we return control to the user.
                    cancellation.Cancel();
                    if (currentGeneration == generation)
                        Status = "Windows did not respond in time. Complete the request in its original dialog.";
                }
                finally { pendingSubmission = null; }
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            if (currentGeneration == generation)
                Status = "The original Windows dialog is available. Fylr could not complete this request.";
        }
        finally
        {
            // Never leave the dialog parked off-screen once Fylr has hidden it or decided not to take it over.
            DialogConcealment.Release(window);
            if (currentGeneration == generation)
            {
                foreach (var key in new List<(IntPtr Window, uint Thread)>(lastInspected.Keys))
                    if (!WindowsOpenDialog.HasThread(key.Window, key.Thread)) lastInspected.Remove(key);
                lastInspected[identity] = Environment.TickCount64;
            }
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
