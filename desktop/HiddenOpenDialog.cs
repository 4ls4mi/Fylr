using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Fylr;

sealed class HiddenOpenDialog : IDisposable
{
    const string GuardArgument = "--restore-hidden-open-dialog";
    const int Hide = 0, ShowWithoutActivation = 8, Root = 2;
    const uint CommandMessage = 0x0111;
    const int CancelControlId = 2;
    const int GuardStartupTimeout = 1800, GuardArmTimeout = 350;
    const int VisibilityTimeout = 300, GuardExitTimeout = 250;
    static readonly ConcurrentDictionary<int, byte> recoveryProcesses = new();
    static readonly object standbyGate = new();
    static bool prewarmingEnabled, standbyStarting;
    static GuardChannel? standby;

    readonly object state = new();
    readonly DialogIdentity target;
    readonly GuardChannel guard;
    bool hidePosted;
    bool guardExited;
    bool disposed;

    HiddenOpenDialog(DialogIdentity target, GuardChannel guard)
    {
        this.target = target;
        this.guard = guard;
    }

    public bool IsActive
    {
        get
        {
            lock (state)
                return hidePosted && !guardExited && !disposed && target.IsCurrent && !IsWindowVisible(target.Window);
        }
    }

    public static bool IsRecoveryProcess(int processId) => recoveryProcesses.ContainsKey(processId);

    // Some applications re-show their dialog when they are activated. Hide it again instead of abandoning Fylr's
    // picker; the request is posted to the dialog's thread, so it never blocks.
    public bool RequestRehide()
    {
        lock (state)
        {
            if (!hidePosted || guardExited || disposed || !target.IsVisible) return false;
            return ShowWindowAsync(target.Window, Hide);
        }
    }

    public void CancelOriginal()
    {
        if (!IsActive) return;
        var cancelButton = WindowsOpenDialog.FindDialogButton(target.Window, CancelControlId);
        if (cancelButton == IntPtr.Zero || !IsWindowEnabled(cancelButton) ||
            !PostMessageW(target.Window, CommandMessage, (IntPtr)CancelControlId, cancelButton)) return;

        // Let the native dialog close before the recovery guard is released.
        var elapsed = Stopwatch.StartNew();
        while (target.IsCurrent && elapsed.ElapsedMilliseconds < VisibilityTimeout) Thread.Sleep(10);
    }

    public static void SetGuardPrewarmingEnabled(bool enabled)
    {
        lock (standbyGate)
        {
            prewarmingEnabled = enabled;
            if (!enabled)
            {
                standby?.Dispose();
                standby = null;
            }
        }
        if (enabled) QueueStandby();
    }

    static void QueueStandby()
    {
        lock (standbyGate)
        {
            if (!prewarmingEnabled || standbyStarting || standby != null) return;
            standbyStarting = true;
        }
        _ = Task.Run(() =>
        {
            lock (standbyGate)
            {
                if (!prewarmingEnabled)
                {
                    standbyStarting = false;
                    return;
                }
            }
            var channel = GuardChannel.Start();
            lock (standbyGate)
            {
                standbyStarting = false;
                if (prewarmingEnabled) standby = channel;
                else channel?.Dispose();
            }
        });
    }

    static GuardChannel? TakeStandby()
    {
        lock (standbyGate)
        {
            var channel = standby;
            standby = null;
            return channel;
        }
    }

    public static HiddenOpenDialog? TryHide(IntPtr hwnd)
    {
        var thread = WindowsOpenDialog.GetDialogThread(hwnd);
        if (thread == 0 || GetWindowThreadProcessId(hwnd, out var process) != thread || process == 0)
            return null;
        var identity = new DialogIdentity(hwnd, thread, process);
        if (!identity.IsVisible) return null;

        var channel = TakeStandby();
        HiddenOpenDialog? pending = null;
        bool hidden = false;
        try
        {
            if (channel == null || channel.Process.HasExited)
            {
                channel?.Dispose();
                channel = GuardChannel.Start();
            }
            if (channel == null || !channel.WaitForReady() || !identity.IsVisible) return null;
            pending = new HiddenOpenDialog(identity, channel);
            channel.Process.Exited += pending.OnGuardExited;
            channel.Process.EnableRaisingEvents = true;
            channel.WriteSignal(identity.ArmMessage);
            if (!channel.ReadSignal("armed", GuardArmTimeout) || !pending.HideDialog()) return null;
            var result = pending;
            pending = null;
            hidden = true;
            return result;
        }
        catch (Exception error) when (GuardFailure(error)) { return null; }
        finally
        {
            if (pending != null) pending.Dispose();
            else if (!hidden)
            {
                channel?.Dispose();
                QueueStandby();
            }
        }
    }

    bool HideDialog()
    {
        lock (state)
        {
            if (guardExited || guard.Process.HasExited || !target.IsVisible ||
                !ShowWindowAsync(target.Window, Hide)) return false;
            // The exit callback takes the same lock before queuing a restore.
            hidePosted = true;
        }
        target.WaitForVisibility(visible: false, VisibilityTimeout);
        return IsActive;
    }

    void OnGuardExited(object? sender, EventArgs args)
    {
        lock (state)
        {
            guardExited = true;
            if (hidePosted && !disposed) target.QueueRestore();
        }
    }

    public void Dispose()
    {
        bool needsRestore;
        lock (state)
        {
            if (disposed) return;
            disposed = true;
            needsRestore = hidePosted && target.IsCurrent;
        }

        try
        {
            if (!needsRestore)
            {
                try { guard.WriteSignal("cancel"); }
                catch (Exception error) when (GuardFailure(error)) { }
            }
            guard.CloseInput();
        }
        catch (Exception error) when (GuardFailure(error)) { }

        try
        {
            if (needsRestore)
            {
                var restored = false;
                try { restored = guard.Process.WaitForExit(GuardExitTimeout) && guard.Process.ExitCode == 0; }
                catch (Exception error) when (GuardFailure(error)) { }
                if (!restored) target.QueueRestore();
                target.WaitForVisibility(visible: true, VisibilityTimeout);
                target.ReturnFocusFrom(Environment.ProcessId);
            }
        }
        finally
        {
            guard.Process.Exited -= OnGuardExited;
            guard.Dispose();
            QueueStandby();
        }
    }

    public static int RunRestoreGuard(string[] args)
    {
        if (args.Length != 3 || args[0] != GuardArgument || !Guid.TryParseExact(args[1], "N", out _) ||
            !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var parentId) ||
            parentId <= 0 || !HasExpectedParent(parentId)) return 2;

        var session = args[1];
        DialogIdentity identity;
        try
        {
            Report("ready");
            var message = Console.ReadLine();
            if (message == null) return 0;
            var prefix = Signal(session, "arm ");
            if (!message.StartsWith(prefix, StringComparison.Ordinal) ||
                !DialogIdentity.TryParse(message[prefix.Length..], parentId, out identity) || !identity.IsVisible) return 2;
        }
        catch (Exception error) when (GuardFailure(error)) { return 2; }

        // EOF also happens if the launcher dies. Once armed, post the restore even if a queued hide has
        // not become visible yet. Windows processes the two requests in order on the target window's thread.
        try
        {
            Report("armed");
            if (Console.ReadLine() == Signal(session, "cancel")) return 0;
        }
        catch (Exception error) when (GuardFailure(error)) { }
        return identity.QueueRestore() ? 0 : 1;

        void Report(string signal)
        {
            Console.WriteLine(Signal(session, signal));
            Console.Out.Flush();
        }
    }

    static string Signal(string session, string value) => session + ":" + value;

    sealed class GuardChannel : IDisposable
    {
        readonly string session;
        readonly StreamReader output;
        readonly Task<string?> ready;
        readonly int processId;
        public Process Process { get; }

        GuardChannel(Process process, string session)
        {
            Process = process;
            this.session = session;
            output = process.StandardOutput;
            ready = output.ReadLineAsync();
            processId = process.Id;
            recoveryProcesses.TryAdd(processId, 0);
        }

        public static GuardChannel? Start()
        {
            if (Environment.ProcessPath is not { } executable) return null;
            Process? process = null;
            try
            {
                var start = new ProcessStartInfo(executable)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true
                };
                if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                {
                    if (Assembly.GetEntryAssembly()?.Location is not { Length: > 0 } entryAssembly) return null;
                    start.ArgumentList.Add(entryAssembly);
                }
                var session = Guid.NewGuid().ToString("N");
                start.ArgumentList.Add(GuardArgument);
                start.ArgumentList.Add(session);
                start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                process = Process.Start(start);
                return process == null ? null : new GuardChannel(process, session);
            }
            catch (Exception error) when (GuardFailure(error))
            {
                process?.Dispose();
                return null;
            }
        }

        public bool WaitForReady() => WaitForSignal(ready, "ready", GuardStartupTimeout);

        public bool ReadSignal(string signal, int timeout) => WaitForSignal(output.ReadLineAsync(), signal, timeout);

        bool WaitForSignal(Task<string?> response, string signal, int timeout) =>
            response.WaitAsync(TimeSpan.FromMilliseconds(timeout)).GetAwaiter().GetResult() == Signal(session, signal);

        public void WriteSignal(string signal)
        {
            Process.StandardInput.WriteLine(Signal(session, signal));
            Process.StandardInput.Flush();
        }

        public void CloseInput()
        {
            try { Process.StandardInput.Dispose(); }
            catch (Exception error) when (GuardFailure(error)) { }
        }

        public void Dispose()
        {
            try
            {
                CloseInput();
                output.Dispose();
                Process.Dispose();
            }
            finally { recoveryProcesses.TryRemove(processId, out _); }
        }
    }

    static bool HasExpectedParent(int parentId)
    {
        const uint snapshotProcesses = 0x00000002;
        try
        {
            using var snapshot = CreateToolhelp32Snapshot(snapshotProcesses, 0);
            if (snapshot.IsInvalid) return false;
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>(), Executable = "" };
            if (!Process32FirstW(snapshot, ref entry)) return false;
            do
            {
                if (entry.ProcessId != (uint)Environment.ProcessId) continue;
                if (entry.ParentProcessId != (uint)parentId) return false;
                using var parent = Process.GetProcessById(parentId);
                return string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
            }
            while (Process32NextW(snapshot, ref entry));
            return false;
        }
        catch (Exception error) when (GuardFailure(error)) { return false; }
    }

    static bool GuardFailure(Exception error) => error is IOException or UnauthorizedAccessException or
        InvalidOperationException or ArgumentException or TimeoutException or OperationCanceledException or System.ComponentModel.Win32Exception;

    readonly record struct DialogIdentity(IntPtr Window, uint ThreadId, uint ProcessId)
    {
        public string ArmMessage => string.Create(CultureInfo.InvariantCulture,
            $"arm {Window.ToInt64()} {ThreadId} {ProcessId}");

        public static bool TryParse(string text, int parentId, out DialogIdentity identity)
        {
            identity = default;
            if (text.Split(' ') is not [var hwnd, var thread, var process] ||
                !long.TryParse(hwnd, NumberStyles.Integer, CultureInfo.InvariantCulture, out var handle) || handle == 0 ||
                !uint.TryParse(thread, NumberStyles.None, CultureInfo.InvariantCulture, out var threadId) || threadId == 0 ||
                !uint.TryParse(process, NumberStyles.None, CultureInfo.InvariantCulture, out var processId) ||
                processId == 0 || processId == (uint)parentId) return false;
            identity = new DialogIdentity(new IntPtr(handle), threadId, processId);
            return true;
        }

        public bool IsCurrent
        {
            get
            {
                if (GetAncestor(Window, Root) != Window ||
                    GetWindowThreadProcessId(Window, out var process) != ThreadId || process != ProcessId) return false;
                var name = new StringBuilder(16);
                return GetClassNameW(Window, name, name.Capacity) != 0 && name.ToString() == "#32770";
            }
        }

        public bool IsVisible => IsCurrent && IsWindowVisible(Window);

        public bool QueueRestore() => IsCurrent && ShowWindowAsync(Window, ShowWithoutActivation);

        public void WaitForVisibility(bool visible, int duration)
        {
            var elapsed = Stopwatch.StartNew();
            while (IsCurrent && IsWindowVisible(Window) != visible && elapsed.ElapsedMilliseconds < duration) Thread.Sleep(10);
        }

        public void ReturnFocusFrom(int parent)
        {
            if (!IsVisible) return;
            var foreground = GetForegroundWindow();
            if (foreground != Window &&
                (foreground == IntPtr.Zero || GetWindowThreadProcessId(foreground, out var process) != 0 && process == (uint)parent))
                SetForegroundWindow(Window);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public UIntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Executable;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)] static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, int flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetClassNameW(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool SetForegroundWindow(IntPtr window);
}
