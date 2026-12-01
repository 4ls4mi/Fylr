using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Fylr;

// Windows starts taskmgr.exe from the taskbar menu, Ctrl+Shift+Esc, Ctrl+Alt+Del and Win+X. Pointing the Debugger value of
// taskmgr.exe's Image File Execution Options at Fylr sends all of them to Fylr's Task Manager. Turning it off removes the value.
internal static class TaskManagerReplacement
{
    const string Key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(Key);
            return key?.GetValue("Debugger")?.ToString() is { } value && value.Contains("--taskmgr", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    internal static string Command(string launcher) => "\"" + launcher + "\" --taskmgr";

    internal static string Script(bool enable, string launcher)
    {
        var path = "HKLM:\\" + Key;
        return enable
            ? $"if (-not (Test-Path '{path}')) {{ New-Item '{path}' -Force | Out-Null }}; Set-ItemProperty '{path}' -Name Debugger -Value '{Command(launcher).Replace("'", "''")}'"
            : $"if (Test-Path '{path}') {{ Remove-ItemProperty '{path}' -Name Debugger -ErrorAction SilentlyContinue }}";
    }

    public static bool CanManage(FylrWindow window) => FylrWindow.CanUseTaskManagerReplacement;
}

sealed partial class FylrWindow
{
    internal static bool CanUseTaskManagerReplacement => File.Exists(FolderLauncher);

    internal async Task<bool> SetTaskManagerReplacement(bool enable)
    {
        if (enable && !File.Exists(FolderLauncher)) return false;
        if (!ConfirmWindowsChange("Fylr.TaskManager", enable ? "Use Fylr as the Task Manager" : "Bring back the Windows Task Manager", "Task Manager",
            enable ? "Windows opens Fylr's Task Manager instead of its own from the taskbar menu, Ctrl+Shift+Esc and Ctrl+Alt+Del." : "Windows opens its own Task Manager again.", enable ? "Use Fylr" : "Restore")) return false;
        try
        {
            var exit = await RunNetworkPowerShell(TaskManagerReplacement.Script(enable, FolderLauncher));
            return exit == 0 && TaskManagerReplacement.IsEnabled() == enable;
        }
        catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { return false; }
    }
}
