using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Fylr;

// What the Task Manager page reads from Windows: processes, system totals, disks, network, GPU, startup items and services.
internal sealed class TaskProcess
{
    public int Pid, ParentPid, Threads, Handles;
    public string Name = "";
    public string? Path, Description, User, Title;
    public bool HasWindow, NotResponding, Elevated, Efficient;
    public IntPtr Window;
    public uint MemoryPriority;
    public double Cpu;          // percent of the whole machine
    public long PrivateBytes;   // private working set
    public long CommitBytes;
    public double IoBytesPerSecond;
    public double? ReadBytesPerSecond, WriteBytesPerSecond;
    public double? DownloadBytesPerSecond, UploadBytesPerSecond;
    public double Gpu;          // percent
    public DateTime Started;
    public string Priority = "Normal";
    public long ReadBytes, WriteBytes;
    public bool Suspended;
    public string Group = "Background processes";
    public string GroupKey = "";
}

internal sealed record TaskSystem(
    double Cpu, double[] Cores, double CpuMhz, double BaseMhz, int LogicalProcessors,
    long MemoryTotal, long MemoryAvailable, long MemoryCached, long CommitUsed, long CommitLimit, long PagedPool, long NonPagedPool,
    int ProcessCount, int ThreadCount, int HandleCount, TimeSpan Uptime)
{
    internal double[] LogicalMhz { get; init; } = [];
}

internal sealed record TaskDisk(string Instance, string Label, double ActivePercent, double ReadBytesPerSecond, double WriteBytesPerSecond, double ResponseMs);
internal sealed record TaskNetwork(string Id, string Name, string Kind, double SendBitsPerSecond, double ReceiveBitsPerSecond, long SpeedBits, string Address);
internal sealed record TaskGpu(string Id, double Utilization, double Engine3D, double MemoryBytes, string Name = "", long TotalMemory = 0);

internal enum TaskWindowAction { Activate, Restore, Minimize, Maximize, Close }
internal enum TaskProcessChange { Changed, Exited, Denied }

internal static class TaskManagerData
{
    // ---- Native ----

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")] static extern bool GetProcessMemoryInfo(IntPtr process, ref ProcessMemory counters, uint size);
    [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);
    [DllImport("kernel32.dll")] static extern uint GetPriorityClass(IntPtr process);
    [DllImport("kernel32.dll")] static extern bool SetPriorityClass(IntPtr process, uint priority);
    [DllImport("kernel32.dll")] static extern bool GetProcessHandleCount(IntPtr process, out uint count);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint exitCode);
    [DllImport("kernel32.dll")] static extern bool GetProcessAffinityMask(IntPtr process, out UIntPtr process_, out UIntPtr system);
    [DllImport("kernel32.dll")] static extern bool SetProcessAffinityMask(IntPtr process, UIntPtr mask);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetProcessInformation(IntPtr process, int information, ref PowerThrottling state, uint size);
    [DllImport("kernel32.dll")] static extern bool GetProcessInformation(IntPtr process, int information, ref PowerThrottling state, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetProcessInformation")] static extern bool GetMemoryPriorityInformation(IntPtr process, int information, out uint priority, uint size);
    [DllImport("kernel32.dll", EntryPoint = "SetProcessInformation")] static extern bool SetMemoryPriorityInformation(IntPtr process, int information, ref uint priority, uint size);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int information, IntPtr buffer, int length, out int needed);
    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int information, IntPtr buffer, int length, out int returned);
    [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr process);
    [DllImport("powrprof.dll")] static extern int CallNtPowerInformation(int level, IntPtr input, uint inputLength, [Out] ProcessorPower[] output, uint outputLength);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll", EntryPoint = "K32GetPerformanceInfo")] static extern bool GetPerformanceInfo(out PerformanceInfo info, uint size);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out ScreenPoint location);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(ScreenPoint location);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll")] static extern int GetWindowTextLengthW(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("dbghelp.dll", SetLastError = true)] static extern bool MiniDumpWriteDump(IntPtr process, uint processId, IntPtr file, int type, IntPtr exception, IntPtr user, IntPtr callback);

    delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public UIntPtr DefaultHeap;
        public uint ModuleId, Threads, ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessMemory
    {
        public uint Size, PageFaultCount;
        public UIntPtr PeakWorkingSet, WorkingSet, QuotaPeakPagedPool, QuotaPagedPool, QuotaPeakNonPagedPool, QuotaNonPagedPool,
            Pagefile, PeakPagefile, PrivateUsage, PrivateWorkingSet, SharedCommit;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IoCounters { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }

    [StructLayout(LayoutKind.Sequential)]
    struct PowerThrottling { public uint Version, ControlMask, StateMask; }

    [StructLayout(LayoutKind.Sequential)]
    struct ScreenPoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PerformanceInfo
    {
        public uint Size;
        public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonPaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessorPower { public uint Number, MaxMhz, CurrentMhz, MhzLimit, MaxIdleState, CurrentIdleState; }

    // ---- State carried between samples ----

    sealed class Previous { public long Created, Cpu; public IoCounters? Io; public DateTime At; }
    static readonly object processSamplesLock = new();
    static readonly Dictionary<int, Previous> previous = new();
    static readonly Dictionary<string, (string? Description, string? Product)> descriptions = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<int, (DateTime Started, string? User, bool Elevated, string? Path)> identities = new();
    static long[]? lastIdle, lastBusy;
    static long lastWallTicks;
    public static int LogicalProcessors => Environment.ProcessorCount;

    static readonly string WindowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    // ---- Processes ----

    // quick: list every process now without the slow per-program lookups (publisher descriptions, account names);
    // anything already known is still filled in, and the next full sample completes the rest.
    public static List<TaskProcess> ReadProcesses(Dictionary<int, GpuShare>? gpuByProcess, bool quick = false)
    {
        lock (processSamplesLock) return ReadProcessSnapshot(gpuByProcess, quick);
    }

    static List<TaskProcess> ReadProcessSnapshot(Dictionary<int, GpuShare>? gpuByProcess, bool quick)
    {
        var now = DateTime.UtcNow;
        var windows = ReadWindows();
        var result = new List<TaskProcess>();
        var snapshot = CreateToolhelp32Snapshot(0x2, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return result;
        var seen = new HashSet<int>();
        Dictionary<int, KernelProcess>? kernel = null;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
            {
                var pid = (int)entry.ProcessId;
                seen.Add(pid);
                var item = new TaskProcess { Pid = pid, ParentPid = (int)entry.ParentProcessId, Threads = (int)entry.Threads, Name = entry.ExeFile };
                var handle = pid == 0 ? IntPtr.Zero : OpenProcess(0x1000, false, entry.ProcessId);
                if (handle != IntPtr.Zero)
                {
                    try { Fill(item, handle, now, quick); }
                    finally { CloseHandle(handle); }
                }
                else
                {
                    if (pid == 0) item.Name = "System Idle Process";
                    else if (pid == 4) item.Name = "System";
                    // Services, protected and other users' processes refuse OpenProcess without elevation; the kernel list still has them.
                    kernel ??= TaskProcessInfo.Read();
                    if (pid != 0 && kernel.TryGetValue(pid, out var facts)) FillFromKernel(item, facts, now, quick);
                }
                if (windows.TryGetValue(pid, out var window))
                {
                    item.HasWindow = true;
                    item.Title = window.Title;
                    item.NotResponding = window.Hung;
                    item.Window = window.Handle;
                }
                if (gpuByProcess != null && gpuByProcess.TryGetValue(pid, out var gpu)) item.Gpu = gpu.Utilization;
                result.Add(item);
            }
        }
        finally { CloseHandle(snapshot); }
        foreach (var gone in previous.Keys.Where(key => !seen.Contains(key)).ToList()) { previous.Remove(gone); identities.Remove(gone); }
        Classify(result);
        return result;
    }

    static void SampleRates(TaskProcess item, DateTime now, long created, bool haveTimes, long cpuTicks, IoCounters? counters)
    {
        if (previous.TryGetValue(item.Pid, out var last) && last.Created == created)
        {
            var seconds = (now - last.At).TotalSeconds;
            if (seconds > 0.05)
            {
                if (haveTimes) item.Cpu = Math.Clamp((cpuTicks - last.Cpu) / 1e7 / seconds / LogicalProcessors * 100, 0, 100);
                if (haveTimes && created != 0 && counters is { } io && last.Io is { } old &&
                    io.ReadBytes >= old.ReadBytes && io.WriteBytes >= old.WriteBytes && io.OtherBytes >= old.OtherBytes)
                {
                    item.ReadBytesPerSecond = (io.ReadBytes - old.ReadBytes) / seconds;
                    item.WriteBytesPerSecond = (io.WriteBytes - old.WriteBytes) / seconds;
                    item.IoBytesPerSecond = item.ReadBytesPerSecond.Value + item.WriteBytesPerSecond.Value + (io.OtherBytes - old.OtherBytes) / seconds;
                }
                last.Cpu = cpuTicks; last.Io = counters; last.At = now;
            }
        }
        else previous[item.Pid] = new Previous { Created = created, Cpu = cpuTicks, Io = counters, At = now };
    }

    static void FillFromKernel(TaskProcess item, KernelProcess facts, DateTime now, bool quick)
    {
        if (facts.Created > 0)
            try { item.Started = DateTime.FromFileTimeUtc(facts.Created).ToLocalTime(); } catch (ArgumentOutOfRangeException) { }
        item.Handles = facts.Handles;
        item.PrivateBytes = facts.PrivateWorkingSet;
        item.CommitBytes = facts.Commit;
        item.ReadBytes = (long)facts.ReadBytes;
        item.WriteBytes = (long)facts.WriteBytes;
        SampleRates(item, now, facts.Created, true, facts.CpuTicks,
            new IoCounters { ReadBytes = facts.ReadBytes, WriteBytes = facts.WriteBytes, OtherBytes = facts.OtherBytes });
        if (identities.TryGetValue(item.Pid, out var known) && known.Started == item.Started) item.Path = known.Path;
        else
        {
            item.Path = TaskProcessInfo.ImagePath(item.Pid);
            identities[item.Pid] = (item.Started, null, false, item.Path);
        }
        Describe(item, quick);
    }

    static void Fill(TaskProcess item, IntPtr handle, DateTime now, bool quick)
    {
        var name = new StringBuilder(1024);
        var size = (uint)name.Capacity;
        if (QueryFullProcessImageNameW(handle, 0, name, ref size)) item.Path = name.ToString();
        long cpuTicks = 0;
        var haveTimes = GetProcessTimes(handle, out var created, out _, out var kernel, out var user);
        if (haveTimes)
        {
            try { item.Started = DateTime.FromFileTimeUtc(created).ToLocalTime(); } catch (ArgumentOutOfRangeException) { }
            cpuTicks = kernel + user;
        }
        var memory = new ProcessMemory { Size = (uint)Marshal.SizeOf<ProcessMemory>() };
        if (GetProcessMemoryInfo(handle, ref memory, memory.Size))
        {
            item.PrivateBytes = (long)(ulong)memory.PrivateWorkingSet;
            item.CommitBytes = (long)(ulong)memory.PrivateUsage;
            if (item.PrivateBytes == 0) item.PrivateBytes = (long)(ulong)memory.WorkingSet;
        }
        var haveIo = GetProcessIoCounters(handle, out var io);
        if (haveIo)
        {
            item.ReadBytes = (long)io.ReadBytes;
            item.WriteBytes = (long)io.WriteBytes;
        }
        SampleRates(item, now, created, haveTimes, cpuTicks, haveIo ? io : null);
        item.Priority = GetPriorityClass(handle) switch
        {
            0x100 => "Realtime", 0x80 => "High", 0x8000 => "Above normal", 0x20 => "Normal", 0x4000 => "Below normal", 0x40 => "Low", _ => "Normal"
        };
        var throttling = new PowerThrottling { Version = 1 };
        item.Efficient = GetProcessInformation(handle, 4, ref throttling, (uint)Marshal.SizeOf<PowerThrottling>()) &&
            (throttling.ControlMask & throttling.StateMask & 1) != 0;
        if (GetMemoryPriorityInformation(handle, 0, out var memoryPriority, sizeof(uint))) item.MemoryPriority = memoryPriority;
        if (GetProcessHandleCount(handle, out var handles)) item.Handles = (int)handles;
        if (identities.TryGetValue(item.Pid, out var identity) && identity.Started == item.Started)
        {
            item.User = identity.User;
            item.Elevated = identity.Elevated;
        }
        else if (!quick)
        {
            identities[item.Pid] = identity = (item.Started, ReadUser(handle, out var elevated), elevated, item.Path);
            item.User = identity.User;
            item.Elevated = elevated;
        }
        Describe(item, quick);
    }

    static void Describe(TaskProcess item, bool quick)
    {
        if (item.Path != null)
        {
            (string? Description, string? Product) text = (null, null);
            if (!descriptions.TryGetValue(item.Path, out text) && !quick)
            {
                try
                {
                    var info = FileVersionInfo.GetVersionInfo(item.Path);
                    text = (string.IsNullOrWhiteSpace(info.FileDescription) ? null : info.FileDescription.Trim(), string.IsNullOrWhiteSpace(info.ProductName) ? null : info.ProductName.Trim());
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { text = (null, null); }
                descriptions[item.Path] = text;
            }
            item.Description = text.Description;
            if (item.Name.Length == 0) item.Name = System.IO.Path.GetFileName(item.Path);
        }
    }

    static string? ReadUser(IntPtr process, out bool elevated)
    {
        elevated = false;
        if (!OpenProcessToken(process, 0x0008, out var token)) return null;
        var buffer = IntPtr.Zero;
        try
        {
            GetTokenInformation(token, 20, IntPtr.Zero, 0, out var elevationSize);
            var elevation = Marshal.AllocHGlobal(8);
            try { if (GetTokenInformation(token, 20, elevation, 4, out _)) elevated = Marshal.ReadInt32(elevation) != 0; }
            finally { Marshal.FreeHGlobal(elevation); }
            GetTokenInformation(token, 1, IntPtr.Zero, 0, out var needed);
            if (needed <= 0) return null;
            buffer = Marshal.AllocHGlobal(needed);
            if (!GetTokenInformation(token, 1, buffer, needed, out _)) return null;
            var sid = new SecurityIdentifier(Marshal.ReadIntPtr(buffer));
            try { return ((NTAccount)sid.Translate(typeof(NTAccount))).Value; }
            catch (IdentityNotMappedException) { return sid.Value; }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return null; }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            CloseHandle(token);
        }
    }

    sealed record WindowInfo(IntPtr Handle, string Title, bool Hung);

    static Dictionary<int, WindowInfo> ReadWindows()
    {
        var found = new Dictionary<int, WindowInfo>();
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindow(window, 4) != IntPtr.Zero) return true; // owned windows belong to their owner
            if ((GetWindowLong(window, -20) & 0x80) != 0) return true; // tool windows
            if (DwmGetWindowAttribute(window, 14, out var cloaked, 4) == 0 && cloaked != 0) return true;
            var length = GetWindowTextLengthW(window);
            if (length == 0) return true;
            var text = new StringBuilder(length + 1);
            GetWindowTextW(window, text, text.Capacity);
            GetWindowThreadProcessId(window, out var pid);
            if (!found.ContainsKey((int)pid)) found[(int)pid] = new WindowInfo(window, text.ToString(), IsHungAppWindow(window));
            return true;
        }, IntPtr.Zero);
        return found;
    }

    // Apps are what you can see, Windows processes belong to the system, everything else runs in the background.
    // Several processes of one app (a browser's helpers) share a group so they can be shown as one row.
    static void Classify(List<TaskProcess> all)
    {
        var apps = all.Where(item => item.HasWindow && item.Pid > 4).ToList();
        var appKeys = new HashSet<string>(apps.Select(item => (item.Path ?? item.Name).ToLowerInvariant()));
        foreach (var item in all)
        {
            var key = (item.Path ?? item.Name).ToLowerInvariant();
            item.GroupKey = key;
            if (item.HasWindow && item.Pid > 4) item.Group = "Apps";
            else if (appKeys.Contains(key)) item.Group = "Apps";
            else if (item.Pid <= 4 || (item.Path != null && item.Path.StartsWith(WindowsDirectory, StringComparison.OrdinalIgnoreCase) &&
                     !item.Path.Contains("\\SystemApps\\", StringComparison.OrdinalIgnoreCase) && !item.Path.Contains("\\WinSxS\\", StringComparison.OrdinalIgnoreCase)))
                item.Group = "Windows processes";
            else item.Group = "Background processes";
        }
    }

    // ---- Process actions ----

    static TaskProcessChange ChangeCurrentProcess(int pid, long created, uint access, Func<IntPtr, bool> change)
    {
        if (pid <= 4 || created <= 0) return TaskProcessChange.Denied;
        const uint queryLimitedInformation = 0x1000, synchronize = 0x00100000;
        var handle = OpenProcess(access | queryLimitedInformation | synchronize, false, (uint)pid);
        if (handle == IntPtr.Zero) return Marshal.GetLastWin32Error() == 87 ? TaskProcessChange.Exited : TaskProcessChange.Denied;
        try
        {
            if (!GetProcessTimes(handle, out var actual, out _, out _, out _)) return TaskProcessChange.Denied;
            if (actual != created || WaitForSingleObject(handle, 0) == 0) return TaskProcessChange.Exited;
            return change(handle) ? TaskProcessChange.Changed : TaskProcessChange.Denied;
        }
        finally { CloseHandle(handle); }
    }

    internal static long StartIdentity(TaskProcess item) => item.Started == default ? 0 : item.Started.ToFileTimeUtc();

    internal static TaskProcessChange EndCurrentProcess(int pid, long created) =>
        ChangeCurrentProcess(pid, created, 0x0001, handle => TerminateProcess(handle, 1));

    internal static bool SetCurrentPriority(TaskProcess item, string priority) =>
        ChangeCurrentProcess(item.Pid, StartIdentity(item), 0x0200, handle => ApplyPriority(handle, priority)) == TaskProcessChange.Changed;

    internal static bool SetCurrentEfficiency(TaskProcess item, bool on, bool changePriority = true) =>
        ChangeCurrentProcess(item.Pid, StartIdentity(item), 0x0200, handle => ApplyEfficiency(handle, on, changePriority)) == TaskProcessChange.Changed;

    internal static bool SuspendCurrent(TaskProcess item, bool suspend) =>
        !(suspend && item.Pid == Environment.ProcessId) && ChangeCurrentProcess(item.Pid, StartIdentity(item), 0x0800,
        handle => (suspend ? NtSuspendProcess(handle) : NtResumeProcess(handle)) >= 0) ==
        TaskProcessChange.Changed;

    internal static bool SetCurrentMemoryPriority(TaskProcess item, uint priority) => priority is >= 1 and <= 5 &&
        ChangeCurrentProcess(item.Pid, StartIdentity(item), 0x0200, handle => SetMemoryPriorityInformation(handle, 0, ref priority, sizeof(uint))) ==
        TaskProcessChange.Changed;

    internal static int WindowProcessAtCursor()
    {
        if (!GetCursorPos(out var location)) return 0;
        var window = WindowFromPoint(location);
        if (window == IntPtr.Zero) return 0;
        var top = GetAncestor(window, 2);
        GetWindowThreadProcessId(top == IntPtr.Zero ? window : top, out var pid);
        return (int)pid;
    }

    internal static bool ChangeWindow(TaskProcess item, TaskWindowAction action)
    {
        if (item.Window == IntPtr.Zero) return false;
        return ChangeCurrentProcess(item.Pid, StartIdentity(item), 0, _ =>
        {
            if (GetWindowThreadProcessId(item.Window, out var owner) == 0 || owner != item.Pid) return false;
            switch (action)
            {
                case TaskWindowAction.Activate:
                    ShowWindowAsync(item.Window, 9);
                    return SetForegroundWindow(item.Window);
                case TaskWindowAction.Restore: return ShowWindowAsync(item.Window, 9);
                case TaskWindowAction.Minimize: return ShowWindowAsync(item.Window, 6);
                case TaskWindowAction.Maximize: return ShowWindowAsync(item.Window, 3);
                case TaskWindowAction.Close: return PostMessage(item.Window, 0x10, IntPtr.Zero, IntPtr.Zero);
                default: return false;
            }
        }) == TaskProcessChange.Changed;
    }

    internal static int EndApprovedProcesses(string[] args)
    {
        if (args.Length < 3 || args.Length % 2 == 0) return 2;
        var targets = new List<(int Pid, long Started)>();
        for (var index = 1; index < args.Length; index += 2)
        {
            if (!int.TryParse(args[index], out var pid) || pid <= 4 ||
                !long.TryParse(args[index + 1], out var started) || started <= 0) return 2;
            targets.Add((pid, started));
        }
        return targets.Count(target => EndCurrentProcess(target.Pid, target.Started) == TaskProcessChange.Denied) > 0 ? 1 : 0;
    }

    public static bool Terminate(int pid)
    {
        var handle = OpenProcess(0x0001, false, (uint)pid);
        if (handle == IntPtr.Zero) return false;
        try { return TerminateProcess(handle, 1); }
        finally { CloseHandle(handle); }
    }

    public static bool SetPriority(int pid, string priority)
    {
        var handle = OpenProcess(0x0200, false, (uint)pid);
        if (handle == IntPtr.Zero) return false;
        try { return ApplyPriority(handle, priority); }
        finally { CloseHandle(handle); }
    }

    static bool ApplyPriority(IntPtr process, string priority) => SetPriorityClass(process, priority switch
    {
        "Realtime" => 0x100u, "High" => 0x80u, "Above normal" => 0x8000u, "Below normal" => 0x4000u, "Low" => 0x40u, _ => 0x20u
    });

    public static (ulong Process, ulong System)? ReadAffinity(int pid)
    {
        var handle = OpenProcess(0x1000, false, (uint)pid);
        if (handle == IntPtr.Zero) return null;
        try { return GetProcessAffinityMask(handle, out var process, out var system) ? ((ulong)process, (ulong)system) : null; }
        finally { CloseHandle(handle); }
    }

    public static bool SetAffinity(int pid, ulong mask)
    {
        var handle = OpenProcess(0x0200, false, (uint)pid);
        if (handle == IntPtr.Zero) return false;
        try { return SetProcessAffinityMask(handle, new UIntPtr(mask)); }
        finally { CloseHandle(handle); }
    }

    // Efficiency mode: lowest priority and EcoQoS, the way Windows' own Task Manager does it.
    public static bool SetEfficiency(int pid, bool on)
    {
        var handle = OpenProcess(0x0200, false, (uint)pid);
        if (handle == IntPtr.Zero) return false;
        try { return ApplyEfficiency(handle, on, changePriority: true); }
        finally { CloseHandle(handle); }
    }

    static bool ApplyEfficiency(IntPtr process, bool on, bool changePriority)
    {
        var state = new PowerThrottling { Version = 1, ControlMask = 1, StateMask = on ? 1u : 0u };
        var throttled = SetProcessInformation(process, 4, ref state, (uint)Marshal.SizeOf<PowerThrottling>());
        var priority = changePriority && SetPriorityClass(process, on ? 0x40u : 0x20u);
        return throttled || priority;
    }

    public static bool Suspend(int pid, bool suspend)
    {
        var handle = OpenProcess(0x0800, false, (uint)pid);
        if (handle == IntPtr.Zero) return false;
        try { return (suspend ? NtSuspendProcess(handle) : NtResumeProcess(handle)) >= 0; }
        finally { CloseHandle(handle); }
    }

    public static bool WriteDump(int pid, string file)
    {
        var handle = OpenProcess(0x0410 | 0x0040, false, (uint)pid);
        if (handle == IntPtr.Zero) return false;
        try
        {
            using var stream = new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            return MiniDumpWriteDump(handle, (uint)pid, stream.SafeFileHandle.DangerousGetHandle(), 0x00000002, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        finally { CloseHandle(handle); }
    }

    // ---- System totals ----

    public static TaskSystem ReadSystem()
    {
        var count = Environment.ProcessorCount;
        var cores = new double[count];
        double total = 0;
        var size = Marshal.SizeOf<long>() * 6;
        var buffer = Marshal.AllocHGlobal(size * count);
        try
        {
            if (NtQuerySystemInformation(8, buffer, size * count, out _) == 0)
            {
                var idle = new long[count];
                var busy = new long[count];
                for (var index = 0; index < count; index++)
                {
                    var baseOffset = index * size;
                    var idleTime = Marshal.ReadInt64(buffer, baseOffset);
                    var kernel = Marshal.ReadInt64(buffer, baseOffset + 8);
                    var user = Marshal.ReadInt64(buffer, baseOffset + 16);
                    idle[index] = idleTime;
                    busy[index] = kernel + user - idleTime;
                }
                if (lastIdle != null && lastBusy != null && lastIdle.Length == count)
                {
                    double usedSum = 0, allSum = 0;
                    for (var index = 0; index < count; index++)
                    {
                        var di = idle[index] - lastIdle[index];
                        var db = busy[index] - lastBusy[index];
                        var all = di + db;
                        cores[index] = all > 0 ? Math.Clamp(db * 100d / all, 0, 100) : 0;
                        usedSum += db;
                        allSum += all;
                    }
                    total = allSum > 0 ? Math.Clamp(usedSum * 100d / allSum, 0, 100) : 0;
                }
                lastIdle = idle;
                lastBusy = busy;
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }

        double current = 0, maximum = 0;
        var logicalMhz = new double[count];
        var power = new ProcessorPower[count];
        if (CallNtPowerInformation(11, IntPtr.Zero, 0, power, (uint)(Marshal.SizeOf<ProcessorPower>() * count)) == 0)
        {
            foreach (var processor in power)
            {
                if (processor.Number < count && processor.CurrentMhz > 0) logicalMhz[processor.Number] = processor.CurrentMhz;
                maximum = Math.Max(maximum, processor.MaxMhz);
            }
            var reported = logicalMhz.Count(clock => clock > 0);
            current = reported > 0 ? logicalMhz.Sum() / reported : 0;
        }

        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref status);
        PerformanceInfo info = default;
        var gotInfo = GetPerformanceInfo(out info, (uint)Marshal.SizeOf<PerformanceInfo>());
        long page = gotInfo ? (long)(ulong)info.PageSize : 4096;
        return new TaskSystem(total, cores, current, maximum, count,
            (long)status.TotalPhysical, (long)status.AvailablePhysical,
            gotInfo ? (long)(ulong)info.SystemCache * page : 0,
            gotInfo ? (long)(ulong)info.CommitTotal * page : (long)(status.TotalPageFile - status.AvailablePageFile),
            gotInfo ? (long)(ulong)info.CommitLimit * page : (long)status.TotalPageFile,
            gotInfo ? (long)(ulong)info.KernelPaged * page : 0, gotInfo ? (long)(ulong)info.KernelNonPaged * page : 0,
            gotInfo ? (int)info.ProcessCount : 0, gotInfo ? (int)info.ThreadCount : 0, gotInfo ? (int)info.HandleCount : 0,
            TimeSpan.FromMilliseconds(Environment.TickCount64)) { LogicalMhz = logicalMhz };
    }

    // ---- Disks, GPU: Windows performance counters ----

    public sealed record GpuShare(double Utilization);

    static readonly Dictionary<string, CounterSample> lastDisk = new();
    static readonly Dictionary<string, CounterSample> lastGpu = new();

    static double Rate(Dictionary<string, CounterSample> store, string key, CounterSample now)
    {
        var value = 0d;
        if (store.TryGetValue(key, out var before)) value = CounterSampleCalculator.ComputeCounterValue(before, now);
        store[key] = now;
        return double.IsNaN(value) || double.IsInfinity(value) ? 0 : value;
    }

    public static List<TaskDisk> ReadDisks()
    {
        var list = new List<TaskDisk>();
        try
        {
            if (!PerformanceCounterCategory.Exists("PhysicalDisk")) return list;
            var data = new PerformanceCounterCategory("PhysicalDisk").ReadCategory();
            if (!data.Contains("% Disk Time")) return list;
            foreach (InstanceData instance in data["% Disk Time"].Values)
            {
                if (instance.InstanceName == "_Total") continue;
                var key = instance.InstanceName;
                var active = Rate(lastDisk, "t" + key, instance.Sample);
                double read = 0, write = 0, response = 0;
                if (data.Contains("Disk Read Bytes/sec") && data["Disk Read Bytes/sec"].Contains(key)) read = Rate(lastDisk, "r" + key, data["Disk Read Bytes/sec"][key].Sample);
                if (data.Contains("Disk Write Bytes/sec") && data["Disk Write Bytes/sec"].Contains(key)) write = Rate(lastDisk, "w" + key, data["Disk Write Bytes/sec"][key].Sample);
                if (data.Contains("Avg. Disk sec/Transfer") && data["Avg. Disk sec/Transfer"].Contains(key)) response = Rate(lastDisk, "a" + key, data["Avg. Disk sec/Transfer"][key].Sample) * 1000;
                var label = key.Split(' ', 2);
                list.Add(new TaskDisk(key, label.Length > 1 ? label[1] : key, Math.Clamp(active, 0, 100), read, write, response));
            }
        }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or Win32Exception) { }
        return list.OrderBy(disk => disk.Instance, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---- Real graphics adapters (DXGI), so software and remote adapters do not show up as extra GPUs ----

    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);

    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDxgiFactory1
    {
        [PreserveSig] int SetPrivateData(IntPtr a, uint b, IntPtr c);
        [PreserveSig] int SetPrivateDataInterface(IntPtr a, IntPtr b);
        [PreserveSig] int GetPrivateData(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetParent(IntPtr a, out IntPtr b);
        [PreserveSig] int EnumAdapters(uint index, out IntPtr adapter);
        [PreserveSig] int MakeWindowAssociation(IntPtr window, uint flags);
        [PreserveSig] int GetWindowAssociation(out IntPtr window);
        [PreserveSig] int CreateSwapChain(IntPtr device, IntPtr description, out IntPtr chain);
        [PreserveSig] int CreateSoftwareAdapter(IntPtr module, out IntPtr adapter);
        [PreserveSig] int EnumAdapters1(uint index, [MarshalAs(UnmanagedType.IUnknown)] out object adapter);
        [PreserveSig] int IsCurrent();
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDxgiAdapter1
    {
        [PreserveSig] int SetPrivateData(IntPtr a, uint b, IntPtr c);
        [PreserveSig] int SetPrivateDataInterface(IntPtr a, IntPtr b);
        [PreserveSig] int GetPrivateData(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetParent(IntPtr a, out IntPtr b);
        [PreserveSig] int EnumOutputs(uint index, out IntPtr output);
        [PreserveSig] int GetDesc(IntPtr description);
        [PreserveSig] int CheckInterfaceSupport(IntPtr guid, out long version);
        [PreserveSig] int GetDesc1(out AdapterDescription description);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct AdapterDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSystemId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    public sealed record DxgiAdapter(string Key, string Name, long DedicatedBytes);
    static List<DxgiAdapter>? dxgi;

    public static List<DxgiAdapter> ReadAdapters()
    {
        if (dxgi != null) return dxgi;
        var list = new List<DxgiAdapter>();
        try
        {
            var iid = typeof(IDxgiFactory1).GUID;
            if (CreateDXGIFactory1(ref iid, out var pointer) >= 0 && pointer != IntPtr.Zero)
            {
                var factory = (IDxgiFactory1)Marshal.GetObjectForIUnknown(pointer);
                Marshal.Release(pointer);
                try
                {
                    for (uint index = 0; factory.EnumAdapters1(index, out var raw) >= 0; index++)
                    {
                        var adapter = (IDxgiAdapter1)raw;
                        try
                        {
                            if (adapter.GetDesc1(out var desc) < 0) continue;
                            // Flag 2 is the software adapter; vendor 0x1414 is Microsoft's own (Basic Render, remote display).
                            if ((desc.Flags & 2) != 0 || desc.VendorId == 0x1414) continue;
                            list.Add(new DxgiAdapter($"0x{desc.LuidHigh:X8}0x{desc.LuidLow:X8}", desc.Description.Trim(), (long)(ulong)desc.DedicatedVideoMemory));
                        }
                        finally { Marshal.ReleaseComObject(adapter); }
                    }
                }
                finally { Marshal.ReleaseComObject(factory); }
            }
        }
        catch (Exception error) when (error is COMException or InvalidCastException or DllNotFoundException or EntryPointNotFoundException) { }
        return dxgi = list;
    }

    public static (List<TaskGpu> Adapters, Dictionary<int, GpuShare> ByProcess) ReadGpu()
    {
        var byProcess = new Dictionary<int, double>();
        var engines = new Dictionary<(string Luid, string Type), double>();
        var memory = new Dictionary<string, double>();
        try
        {
            if (PerformanceCounterCategory.Exists("GPU Engine"))
            {
                var data = new PerformanceCounterCategory("GPU Engine").ReadCategory();
                if (data.Contains("Utilization Percentage"))
                    foreach (InstanceData instance in data["Utilization Percentage"].Values)
                    {
                        var value = Rate(lastGpu, instance.InstanceName, instance.Sample);
                        var parts = instance.InstanceName.Split('_');
                        // pid_1234_luid_0x00000000_0x0000F123_phys_0_eng_0_engtype_3D
                        var pidIndex = Array.IndexOf(parts, "pid");
                        var luidIndex = Array.IndexOf(parts, "luid");
                        var typeIndex = Array.IndexOf(parts, "engtype");
                        if (pidIndex >= 0 && int.TryParse(parts[pidIndex + 1], out var pid))
                            byProcess[pid] = byProcess.GetValueOrDefault(pid) + value;
                        if (luidIndex >= 0 && typeIndex >= 0)
                        {
                            var key = (parts[luidIndex + 1] + parts[luidIndex + 2], string.Join("_", parts.Skip(typeIndex + 1)));
                            engines[key] = engines.GetValueOrDefault(key) + value;
                        }
                    }
            }
            if (PerformanceCounterCategory.Exists("GPU Adapter Memory"))
            {
                var data = new PerformanceCounterCategory("GPU Adapter Memory").ReadCategory();
                if (data.Contains("Dedicated Usage"))
                    foreach (InstanceData instance in data["Dedicated Usage"].Values)
                        memory[instance.InstanceName] = instance.RawValue;
            }
        }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or Win32Exception) { }
        var real = ReadAdapters();
        double Used(string key)
        {
            var part = "luid_" + key.Insert(10, "_");
            return memory.Where(pair => pair.Key.Contains(part, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Value).DefaultIfEmpty(0).Max();
        }
        List<TaskGpu> adapters;
        if (real.Count > 0)
        {
            // One entry per physical graphics card, even while it is idle.
            adapters = real.Select(card =>
            {
                var mine = engines.Where(pair => pair.Key.Luid == card.Key).ToList();
                var utilization = mine.Select(pair => pair.Value).DefaultIfEmpty(0).Max();
                var threeD = mine.Where(pair => pair.Key.Type.StartsWith("3D", StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Value).DefaultIfEmpty(0).Max();
                return new TaskGpu(card.Key, Math.Clamp(utilization, 0, 100), Math.Clamp(threeD, 0, 100), Used(card.Key), card.Name, card.DedicatedBytes);
            }).ToList();
        }
        else
        {
            adapters = engines.GroupBy(pair => pair.Key.Luid).Select(group =>
            {
                var utilization = group.Max(pair => pair.Value);
                var threeD = group.Where(pair => pair.Key.Type.StartsWith("3D", StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Value).DefaultIfEmpty(0).Max();
                return new TaskGpu(group.Key, Math.Clamp(utilization, 0, 100), Math.Clamp(threeD, 0, 100), Used(group.Key));
            }).OrderByDescending(adapter => adapter.Utilization).ToList();
        }
        return (adapters, byProcess.ToDictionary(pair => pair.Key, pair => new GpuShare(Math.Clamp(pair.Value, 0, 100))));
    }

    // ---- Network ----

    static readonly Dictionary<string, (long Sent, long Received, DateTime At)> lastNetwork = new();

    static readonly string[] VirtualMarkers = ["Hyper-V", "vEthernet", "Virtual", "VMware", "VirtualBox", "TAP-", "WireGuard", "VPN", "Bluetooth", "Npcap", "Loopback", "Teredo", "isatap", "Wi-Fi Direct", "Miniport", "Pseudo", "WSL", "Docker", "TUN"];

    public static List<TaskNetwork> ReadNetwork(bool includeVirtual = false)
    {
        var list = new List<TaskNetwork>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel || adapter.OperationalStatus != OperationalStatus.Up) continue;
                // Windows lists every driver bound to a network card (firewall, QoS, MAC-layer filters) as its own "adapter". They are not.
                if (new[] { "LightWeight Filter", "Light-Weight Filter", "Packet Scheduler", "WFP", "MAC Layer", "QoS", "-0000", "Native MAC" }.Any(marker => adapter.Name.Contains(marker, StringComparison.OrdinalIgnoreCase) || adapter.Description.Contains(marker, StringComparison.OrdinalIgnoreCase))) continue;
                if (!includeVirtual && (adapter.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx) ||
                    VirtualMarkers.Any(marker => adapter.Description.Contains(marker, StringComparison.OrdinalIgnoreCase) || adapter.Name.Contains(marker, StringComparison.OrdinalIgnoreCase)))) continue;
                var stats = adapter.GetIPv4Statistics();
                var now = DateTime.UtcNow;
                double send = 0, receive = 0;
                if (lastNetwork.TryGetValue(adapter.Id, out var before))
                {
                    var seconds = Math.Max(0.2, (now - before.At).TotalSeconds);
                    send = Math.Max(0, (stats.BytesSent - before.Sent) * 8 / seconds);
                    receive = Math.Max(0, (stats.BytesReceived - before.Received) * 8 / seconds);
                }
                lastNetwork[adapter.Id] = (stats.BytesSent, stats.BytesReceived, now);
                string address = "";
                try { address = adapter.GetIPProperties().UnicastAddresses.FirstOrDefault(item => item.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.Address.ToString() ?? ""; }
                catch (NetworkInformationException) { }
                list.Add(new TaskNetwork(adapter.Id, adapter.Name, adapter.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Ethernet", send, receive, adapter.Speed, address));
            }
        }
        catch (NetworkInformationException) { }
        return list;
    }
}
