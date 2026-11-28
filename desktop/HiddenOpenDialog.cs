using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Fylr;

sealed class HiddenOpenDialog : IDisposable
{
    const string GuardArgument = "--restore-hidden-open-dialog";
    const int Hide = 0, ShowWithoutActivation = 8, Root = 2;
    const int GuardStartupTimeout = 1800, GuardArmTimeout = 350;
    const int VisibilityTimeout = 300, GuardExitTimeout = 250;

    readonly object state = new();
    readonly DialogIdentity target;
    readonly Process guard;
    readonly string session;
    bool hidePosted;
    bool guardExited;
    bool disposed;

    HiddenOpenDialog(DialogIdentity target, Process guard, string session)
    {
        this.target = target;
        this.guard = guard;
        this.session = session;
    }

    public bool IsActive
    {
        get
        {
            lock (state)
                return hidePosted && !guardExited && !disposed && target.IsCurrent && !IsWindowVisible(target.Window);
        }
    }

    public static HiddenOpenDialog? TryHide(IntPtr hwnd)
    {
        var thread = WindowsOpenDialog.GetDialogThread(hwnd);
        if (thread == 0 || GetWindowThreadProcessId(hwnd, out var process) != thread || process == 0)
            return null;
        var identity = new DialogIdentity(hwnd, thread, process);
        if (!identity.IsVisible || Environment.ProcessPath is not { } executable) return null;

        HiddenOpenDialog? pending = null;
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
            start.ArgumentList.Add(hwnd.ToInt64().ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add(thread.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add(process.ToString(CultureInfo.InvariantCulture));
            if (Process.Start(start) is not { } guard) return null;
            pending = new HiddenOpenDialog(identity, guard, session);
            guard.Exited += pending.OnGuardExited;
            guard.EnableRaisingEvents = true;
            if (!pending.ReadSignal("ready", GuardStartupTimeout) || !identity.IsVisible) return null;
            pending.WriteSignal("arm");
            if (!pending.ReadSignal("armed", GuardArmTimeout) || !pending.HideDialog()) return null;
            var hidden = pending;
            pending = null;
            return hidden;
        }
        catch (Exception error) when (GuardFailure(error)) { return null; }
        finally { pending?.Dispose(); }
    }

    bool HideDialog()
    {
        lock (state)
        {
            if (guardExited || guard.HasExited || !target.IsVisible ||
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

    bool ReadSignal(string signal, int timeout) => guard.StandardOutput.ReadLineAsync()
        .WaitAsync(TimeSpan.FromMilliseconds(timeout)).GetAwaiter().GetResult() == Signal(session, signal);

    void WriteSignal(string signal)
    {
        guard.StandardInput.WriteLine(Signal(session, signal));
        guard.StandardInput.Flush();
    }

    public void Dispose()
    {
        bool needsRestore;
        lock (state)
        {
            if (disposed) return;
            disposed = true;
            needsRestore = hidePosted;
        }

        try
        {
            if (!needsRestore)
            {
                try { WriteSignal("cancel"); }
                catch (Exception error) when (GuardFailure(error)) { }
            }
            guard.StandardInput.Dispose();
        }
        catch (Exception error) when (GuardFailure(error)) { }

        try
        {
            if (needsRestore)
            {
                var restored = false;
                try { restored = guard.WaitForExit(GuardExitTimeout) && guard.ExitCode == 0; }
                catch (Exception error) when (GuardFailure(error)) { }
                if (!restored) target.QueueRestore();
                target.WaitForVisibility(visible: true, VisibilityTimeout);
                target.ReturnFocusFrom(Environment.ProcessId);
            }
        }
        finally
        {
            guard.Exited -= OnGuardExited;
            guard.Dispose();
        }
    }

    public static int RunRestoreGuard(string[] args)
    {
        if (args.Length != 6 || args[0] != GuardArgument || !Guid.TryParseExact(args[1], "N", out _) ||
            !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var parentId) || parentId <= 0 ||
            !long.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hwnd) || hwnd == 0 ||
            !uint.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out var thread) || thread == 0 ||
            !uint.TryParse(args[5], NumberStyles.None, CultureInfo.InvariantCulture, out var process) ||
            process == 0 || process == (uint)parentId || !HasExpectedParent(parentId)) return 2;

        var identity = new DialogIdentity(new IntPtr(hwnd), thread, process);
        if (!identity.IsVisible) return 2;
        var session = args[1];
        try
        {
            Report("ready");
            if (Console.ReadLine() != Signal(session, "arm") || !identity.IsVisible) return 2;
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
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool SetForegroundWindow(IntPtr window);
}
