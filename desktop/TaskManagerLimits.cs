using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace Fylr;

internal sealed record NetConnection(int Pid, string Protocol, string Local, string Remote, string State);
internal sealed record LimitRecord(int Pid, string Exe, int CpuPercent, int MemoryMegabytes, DateTime Started);

// Things Windows can do for one app but only through firewall rules, QoS policies, job objects or registry keys:
// who it is talking to, blocking its internet, capping its upload speed, CPU or memory, and keeping its priority.
internal static class TaskManagerLimits
{
    // ---- Network connections per process ----

    // TCP and UDP, IPv4 and IPv6, with the owning process: read by the Rust engine.
    public static List<NetConnection> ReadConnections()
    {
        using var document = TaskManagerNative.Query(TaskManagerNative.Connections);
        var list = new List<NetConnection>(1024);
        foreach (var row in document.Items("c"))
            if (row.GetArrayLength() == 5)
                list.Add(new NetConnection(row[0].GetInt32(), row[1].GetString() ?? "", row[2].GetString() ?? "", row[3].GetString() ?? "", row[4].GetString() ?? ""));
        return list;
    }

    // ---- CPU and memory caps through job objects ----

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr OpenJobObjectW(uint access, bool inherit, string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int klass, IntPtr information, int length);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    struct CpuRate { public uint Flags, Rate; }

    [StructLayout(LayoutKind.Sequential)]
    struct JobBasic
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JobExtended
    {
        public JobBasic Basic;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemory, PeakJobMemory;
    }

    static string JobName(int pid) => "FylrLimit_" + pid;

    static IntPtr JobFor(int pid, out string? error)
    {
        error = null;
        var process = OpenProcess(0x0100 | 0x0001, false, (uint)pid);
        if (process == IntPtr.Zero) { error = "Windows would not give Fylr access to this process. It may need administrator rights."; return IntPtr.Zero; }
        try
        {
            var job = OpenJobObjectW(0x0002 | 0x0004 | 0x0008, false, JobName(pid));
            if (job == IntPtr.Zero)
            {
                job = CreateJobObjectW(IntPtr.Zero, JobName(pid));
                if (job == IntPtr.Zero) { error = "Windows could not create a limit for this process."; return IntPtr.Zero; }
                if (!AssignProcessToJobObject(job, process))
                {
                    CloseHandle(job);
                    error = "This process is already managed by another job that does not allow limits.";
                    return IntPtr.Zero;
                }
            }
            return job;
        }
        finally { CloseHandle(process); }
    }

    // percent 0 removes the cap.
    public static string? SetCpuCap(int pid, int percent)
    {
        var job = JobFor(pid, out var error);
        if (job == IntPtr.Zero) return error;
        var info = new CpuRate { Flags = percent > 0 ? 1u | 4u : 0u, Rate = (uint)Math.Clamp(percent, 0, 100) * 100 };
        var buffer = Marshal.AllocHGlobal(Marshal.SizeOf<CpuRate>());
        try
        {
            Marshal.StructureToPtr(info, buffer, false);
            return SetInformationJobObject(job, 15, buffer, Marshal.SizeOf<CpuRate>()) ? null : "Windows would not apply the CPU limit to this process.";
        }
        finally { Marshal.FreeHGlobal(buffer); CloseHandle(job); }
    }

    // megabytes 0 removes the cap.
    public static string? SetMemoryCap(int pid, int megabytes)
    {
        var job = JobFor(pid, out var error);
        if (job == IntPtr.Zero) return error;
        var info = new JobExtended();
        info.Basic.LimitFlags = megabytes > 0 ? 0x100u : 0u;
        info.ProcessMemoryLimit = megabytes > 0 ? new UIntPtr((ulong)megabytes * 1048576UL) : UIntPtr.Zero;
        var buffer = Marshal.AllocHGlobal(Marshal.SizeOf<JobExtended>());
        try
        {
            Marshal.StructureToPtr(info, buffer, false);
            return SetInformationJobObject(job, 9, buffer, Marshal.SizeOf<JobExtended>()) ? null : "Windows would not apply the memory limit to this process.";
        }
        finally { Marshal.FreeHGlobal(buffer); CloseHandle(job); }
    }

    // ---- Limits Fylr keeps a record of (job caps), plus rules Windows stores itself ----

    static string RecordFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fylr", "task-limits.json");

    public static List<LimitRecord> ReadRecords()
    {
        try
        {
            if (!File.Exists(RecordFile)) return [];
            return JsonSerializer.Deserialize<List<LimitRecord>>(File.ReadAllText(RecordFile)) ?? [];
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    public static void WriteRecords(List<LimitRecord> records)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecordFile)!);
            File.WriteAllText(RecordFile, JsonSerializer.Serialize(records));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // ---- Permanent priority (Image File Execution Options\PerfOptions) ----

    const string OptionsRoot = @"SOFTWARE\Microsoft\Windows NT\Current";
    const string Ifeo = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";

    public static Dictionary<string, string> ReadPermanentPriorities()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(Ifeo);
            if (root == null) return result;
            foreach (var name in root.GetSubKeyNames())
            {
                using var perf = root.OpenSubKey(name + "\\PerfOptions");
                if (perf?.GetValue("CpuPriorityClass") is int value)
                    result[name] = value switch { 1 => "Low", 2 => "Normal", 3 => "High", 4 => "Realtime", 5 => "Below normal", 6 => "Above normal", _ => "Normal" };
            }
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return result;
    }

    public static int PriorityCode(string level) => level switch { "Low" => 1, "Normal" => 2, "High" => 3, "Realtime" => 4, "Below normal" => 5, _ => 6 };

    public static string PermanentPriorityScript(string exe, string? level)
    {
        var key = "HKLM:\\" + Ifeo + "\\" + exe + "\\PerfOptions";
        return level == null
            ? $"if (Test-Path '{key}') {{ Remove-Item '{key}' -Recurse -Force }}"
            : $"if (-not (Test-Path '{key}')) {{ New-Item '{key}' -Force | Out-Null }}; Set-ItemProperty '{key}' -Name CpuPriorityClass -Type DWord -Value {PriorityCode(level)}";
    }
}
