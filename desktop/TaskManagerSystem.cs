using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Fylr;

internal sealed record StartupItem(string Name, string Command, string Location, string Publisher, bool Enabled, string Kind, string Hive, string ApprovalKey, string ApprovalName, string? FilePath);
internal sealed record ServiceItem(string Name, string Display, string State, string StartType, int Pid, string Description, string? ImagePath);
internal sealed record SessionItem(int Id, string User, string State, string Station);

// Startup items, services and sessions for the Task Manager page.
internal static class TaskManagerSystem
{
    // ---- Startup apps ----

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    public static List<StartupItem> ReadStartup()
    {
        var items = new List<StartupItem>();
        void Registry(RegistryKey hive, string hiveName, string path, string approvedName, string location)
        {
            try
            {
                using var key = hive.OpenSubKey(path);
                if (key == null) return;
                foreach (var name in key.GetValueNames())
                {
                    var command = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
                    if (command.Length == 0) continue;
                    var file = ExecutableOf(command);
                    items.Add(new StartupItem(name, command, location, PublisherOf(file), IsApproved(hive, approvedName, name), "Registry", hiveName, approvedName, name, file));
                }
            }
            catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        Registry(Microsoft.Win32.Registry.CurrentUser, "HKCU", RunKey, "Run", "Registry · current user");
        Registry(Microsoft.Win32.Registry.LocalMachine, "HKLM", RunKey, "Run", "Registry · all users");
        Registry(Microsoft.Win32.Registry.LocalMachine, "HKLM", RunWow, "Run32", "Registry · all users (32-bit)");
        void Folder(string folder, RegistryKey hive, string hiveName, string location)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                foreach (var file in Directory.EnumerateFiles(folder).Where(path => !path.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                {
                    var name = Path.GetFileName(file);
                    items.Add(new StartupItem(Path.GetFileNameWithoutExtension(file), file, location, "", IsApproved(hive, "StartupFolder", name), "Folder", hiveName, "StartupFolder", name, file));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        Folder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Microsoft.Win32.Registry.CurrentUser, "HKCU", "Startup folder · current user");
        Folder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Microsoft.Win32.Registry.LocalMachine, "HKLM", "Startup folder · all users");
        return items.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static bool IsApproved(RegistryKey hive, string area, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(ApprovedRoot + "\\" + area);
            if (key?.GetValue(name) is byte[] data && data.Length > 0) return (data[0] & 1) == 0;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return true;
    }

    public static bool SetStartupEnabled(StartupItem item, bool enabled)
    {
        if (item.Hive != "HKCU") return false;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(ApprovedRoot + "\\" + item.ApprovalKey);
            var data = new byte[12];
            data[0] = enabled ? (byte)2 : (byte)3;
            if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
            key.SetValue(item.ApprovalName, data, RegistryValueKind.Binary);
            return true;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    internal static string? StartupRegistryPath(StartupItem item) => (item.Kind, item.Hive, item.ApprovalKey) switch
    {
        ("Registry", "HKCU" or "HKLM", "Run") => RunKey,
        ("Registry", "HKLM", "Run32") => RunWow,
        _ => null
    };

    internal static bool RemoveStartupValue(RegistryKey hive, string path, string name, string expectedCommand)
    {
        try
        {
            using var key = hive.OpenSubKey(path, writable: true);
            if (key == null || !string.Equals(key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string,
                    expectedCommand, StringComparison.Ordinal)) return false;
            key.DeleteValue(name);
            return true;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { return false; }
    }

    internal static string? ExecutableOf(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        string path;
        if (command.StartsWith('"')) { var end = command.IndexOf('"', 1); path = end > 1 ? command[1..end] : command.Trim('"'); }
        else
        {
            path = command;
            var exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe > 0) path = command[..(exe + 4)];
        }
        return File.Exists(path) ? path : null;
    }

    static string PublisherOf(string? file)
    {
        if (file == null) return "";
        try { return FileVersionInfo.GetVersionInfo(file).CompanyName?.Trim() ?? ""; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ""; }
    }

    // ---- Services ----

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr OpenSCManagerW(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool CloseServiceHandle(IntPtr handle);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool EnumServicesStatusExW(IntPtr manager, int level, uint type, uint state, IntPtr buffer, uint size, out uint needed, out uint returned, ref uint resume, string? group);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int SHLoadIndirectString(string source, StringBuilder output, uint size, IntPtr reserved);

    public static List<ServiceItem> ReadServices()
    {
        var list = new List<ServiceItem>();
        var manager = OpenSCManagerW(null, null, 0x0004);
        if (manager == IntPtr.Zero) return list;
        var buffer = IntPtr.Zero;
        try
        {
            uint resume = 0, needed = 0, returned = 0;
            EnumServicesStatusExW(manager, 0, 0x30, 3, IntPtr.Zero, 0, out needed, out returned, ref resume, null);
            if (needed == 0) return list;
            buffer = Marshal.AllocHGlobal((int)needed + 4096);
            resume = 0;
            if (!EnumServicesStatusExW(manager, 0, 0x30, 3, buffer, needed + 4096, out _, out returned, ref resume, null)) return list;
            var stride = IntPtr.Size * 2 + 9 * 4 + (IntPtr.Size == 8 ? 4 : 0);
            for (var index = 0; index < returned; index++)
            {
                var at = IntPtr.Add(buffer, index * stride);
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(at)) ?? "";
                var display = Marshal.PtrToStringUni(Marshal.ReadIntPtr(at, IntPtr.Size)) ?? name;
                var statusAt = IntPtr.Add(at, IntPtr.Size * 2);
                var state = Marshal.ReadInt32(statusAt, 4);
                var pid = Marshal.ReadInt32(statusAt, 28);
                string description = "", startType = "Manual";
                string? image = null;
                try
                {
                    using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
                    description = Indirect(key?.GetValue("Description")?.ToString());
                    image = key?.GetValue("ImagePath")?.ToString();
                    var start = key?.GetValue("Start") is int value ? value : 3;
                    var delayed = key?.GetValue("DelayedAutostart") is int d && d == 1;
                    startType = start switch { 2 => delayed ? "Automatic (delayed)" : "Automatic", 3 => "Manual", 4 => "Disabled", _ => "Boot or system" };
                }
                catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
                list.Add(new ServiceItem(name, display, state switch { 4 => "Running", 1 => "Stopped", 2 => "Starting", 3 => "Stopping", 7 => "Paused", _ => "Pending" }, startType, pid, description, image));
            }
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            CloseServiceHandle(manager);
        }
        return list.OrderBy(item => item.Display, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static string Indirect(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        if (value[0] != '@') return value;
        var text = new StringBuilder(512);
        return SHLoadIndirectString(Environment.ExpandEnvironmentVariables(value), text, (uint)text.Capacity, IntPtr.Zero) == 0 ? text.ToString() : "";
    }

    // ---- Sessions ----

    [DllImport("wtsapi32.dll", SetLastError = true)] static extern bool WTSEnumerateSessionsW(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr memory);
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int info, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll", SetLastError = true)] public static extern bool WTSLogoffSession(IntPtr server, int session, bool wait);
    [DllImport("wtsapi32.dll", SetLastError = true)] public static extern bool WTSDisconnectSession(IntPtr server, int session, bool wait);

    public static List<SessionItem> ReadSessions()
    {
        var list = new List<SessionItem>();
        if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out var sessions, out var count)) return list;
        try
        {
            var size = IntPtr.Size == 8 ? 24 : 12;
            for (var index = 0; index < count; index++)
            {
                var at = IntPtr.Add(sessions, index * size);
                var id = Marshal.ReadInt32(at);
                var station = Marshal.PtrToStringUni(Marshal.ReadIntPtr(at, IntPtr.Size)) ?? "";
                var state = Marshal.ReadInt32(at, IntPtr.Size * 2);
                var user = Query(id, 5);
                if (string.IsNullOrEmpty(user)) continue;
                var domain = Query(id, 7);
                list.Add(new SessionItem(id, string.IsNullOrEmpty(domain) ? user : domain + "\\" + user,
                    state switch { 0 => "Active", 1 => "Connected", 4 => "Disconnected", 5 => "Shadowing", 7 => "Idle", 8 => "Listening", _ => "Other" }, station));
            }
        }
        finally { WTSFreeMemory(sessions); }
        return list;

        static string Query(int id, int info)
        {
            if (!WTSQuerySessionInformationW(IntPtr.Zero, id, info, out var buffer, out _)) return "";
            try { return Marshal.PtrToStringUni(buffer) ?? ""; }
            finally { WTSFreeMemory(buffer); }
        }
    }

    public static string ProcessorName()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return (key?.GetValue("ProcessorNameString")?.ToString() ?? "Processor").Trim();
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return "Processor"; }
    }
}
