using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Fylr;

// Process facts Windows hands to every user without opening the process. Services, protected and other users'
// processes refuse OpenProcess to a standard account, but the kernel process list and image names stay readable.
internal readonly record struct KernelProcess(int Pid, long Created, long CpuTicks, int Handles, long PrivateWorkingSet,
    long Commit, ulong ReadBytes, ulong WriteBytes, ulong OtherBytes);

internal static class TaskProcessInfo
{
    const int SystemProcessInformation = 5, SystemProcessIdInformation = 88;
    const int InfoLengthMismatch = unchecked((int)0xC0000004);
    static readonly object deviceLock = new();
    static Dictionary<string, string>? devices;
    static long devicesRead;

    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int information, IntPtr buffer, int length, out int returned);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint QueryDosDeviceW(string? device, StringBuilder target, int length);

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessIdInformation
    {
        public IntPtr ProcessId;
        public ushort Length, MaximumLength;
        public IntPtr Buffer;
    }

    // One snapshot of every process (64-bit layout of SYSTEM_PROCESS_INFORMATION).
    public static Dictionary<int, KernelProcess> Read()
    {
        var result = new Dictionary<int, KernelProcess>();
        if (IntPtr.Size != 8) return result;
        var length = 1 << 20;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(length);
            try
            {
                var status = NtQuerySystemInformation(SystemProcessInformation, buffer, length, out var needed);
                if (status == InfoLengthMismatch) { length = Math.Max(length * 2, needed + (64 << 10)); continue; }
                if (status < 0) return result;
                var offset = 0;
                while (true)
                {
                    var entry = buffer + offset;
                    var pid = (int)Marshal.ReadIntPtr(entry, 80);
                    result[pid] = new KernelProcess(pid, Marshal.ReadInt64(entry, 32),
                        Marshal.ReadInt64(entry, 40) + Marshal.ReadInt64(entry, 48), Marshal.ReadInt32(entry, 96),
                        Marshal.ReadInt64(entry, 8), Marshal.ReadInt64(entry, 200),
                        (ulong)Marshal.ReadInt64(entry, 232), (ulong)Marshal.ReadInt64(entry, 240), (ulong)Marshal.ReadInt64(entry, 248));
                    var next = Marshal.ReadInt32(entry);
                    if (next <= 0 || offset + next >= length) break;
                    offset += next;
                }
                return result;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return result;
    }

    // The full program path of any process, as a drive-letter path. Null for kernel processes without a file.
    public static string? ImagePath(int pid)
    {
        if (pid <= 4) return null;
        const int chars = 1024;
        var text = Marshal.AllocHGlobal(chars * 2);
        try
        {
            var info = new ProcessIdInformation { ProcessId = pid, MaximumLength = chars * 2, Buffer = text };
            var size = Marshal.SizeOf<ProcessIdInformation>();
            var block = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, block, false);
                if (NtQuerySystemInformation(SystemProcessIdInformation, block, size, out _) < 0) return null;
                info = Marshal.PtrToStructure<ProcessIdInformation>(block);
            }
            finally { Marshal.FreeHGlobal(block); }
            if (info.Length == 0) return null;
            var path = Marshal.PtrToStringUni(text, info.Length / 2);
            return ToDosPath(path);
        }
        finally { Marshal.FreeHGlobal(text); }
    }

    static string? ToDosPath(string path)
    {
        if (path.Length > 2 && path[1] == ':') return path;
        Dictionary<string, string> map;
        lock (deviceLock)
        {
            if (devices == null || Environment.TickCount64 - devicesRead > 60_000)
            {
                var fresh = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var target = new StringBuilder(1024);
                foreach (var drive in Environment.GetLogicalDrives())
                {
                    var letter = drive.TrimEnd('\\');
                    target.Clear();
                    if (QueryDosDeviceW(letter, target, target.Capacity) != 0) fresh[target.ToString()] = letter;
                }
                devices = fresh;
                devicesRead = Environment.TickCount64;
            }
            map = devices;
        }
        foreach (var (device, letter) in map)
            if (path.StartsWith(device + "\\", StringComparison.OrdinalIgnoreCase)) return letter + path[device.Length..];
        if (path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            return Environment.GetFolderPath(Environment.SpecialFolder.Windows) + path[11..];
        if (path.StartsWith(@"\??\", StringComparison.Ordinal)) return path[4..];
        return null;
    }
}
