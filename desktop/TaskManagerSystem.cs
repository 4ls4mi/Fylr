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

// Startup items, services and sessions for the Task Manager page. Lists come from the Rust engine; the few registry
// changes the page makes (enable/disable, remove) stay here.
internal static class TaskManagerSystem
{
    // ---- Startup apps ----

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    // Read by the Rust engine (registry Run keys, startup folders, StartupApproved state, publishers).
    public static List<StartupItem> ReadStartup()
    {
        using var document = TaskManagerNative.Query(TaskManagerNative.Startup);
        return document.Items("st").Select(item => new StartupItem(item.Text("n"), item.Text("c"), item.Text("l"), item.Text("p"), item.Flag("e"),
            item.Text("k"), item.Text("h"), item.Text("ak"), item.Text("an"), item.OptionalText("f"))).ToList();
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

    // ---- Services ----

    // Read by the Rust engine (Service Control Manager plus each service's registry configuration).
    public static List<ServiceItem> ReadServices()
    {
        using var document = TaskManagerNative.Query(TaskManagerNative.Services);
        return document.Items("sv").Select(item => new ServiceItem(item.Text("n"), item.Text("d"), item.Text("s"), item.Text("t"), (int)item.Long("pid"),
            item.Text("desc"), item.OptionalText("img"))).ToList();
    }

    // Starts or stops a service directly; 0 on success, otherwise the Windows error (5: it needs an elevated sc.exe).
    public static int ControlService(string name, bool start)
    {
        var result = TaskManagerNative.fylrtm_service(name, start ? 1 : 0);
        if (result == 5 && TaskManagerService.Available && TaskManagerService.Send(start ? "service-start" : "service-stop", name).Code is var code and >= 0) return code;
        return result;
    }

    // ---- Sessions ----

    public static bool WTSLogoffSession(IntPtr server, int session, bool wait) => TaskManagerNative.fylrtm_session((uint)session, 0) != 0;
    public static bool WTSDisconnectSession(IntPtr server, int session, bool wait) => TaskManagerNative.fylrtm_session((uint)session, 1) != 0;

    public static List<SessionItem> ReadSessions()
    {
        using var document = TaskManagerNative.Query(TaskManagerNative.Sessions);
        return document.Items("u").Select(item => new SessionItem((int)item.Long("id"), item.Text("u"), item.Text("s"), item.Text("w"))).ToList();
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
