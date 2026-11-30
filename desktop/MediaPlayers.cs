using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
namespace Fylr;
sealed record MediaPlayerChoice(string Id, string Name, string? Executable = null, string? AppId = null)
{
    public override string ToString() => Name;
}
static class MediaPlayers
{
    internal static List<MediaPlayerChoice> Installed(IEnumerable<MediaPlayerChoice> custom)
    {
        var result = new List<MediaPlayerChoice> { new("default", "Windows default player") };
        var executables = new[] { ("wmplayer.exe", "Windows Media Player Legacy"), ("vlc.exe", "VLC"), ("mpc-hc64.exe", "MPC-HC"), ("mpc-hc.exe", "MPC-HC"), ("PotPlayerMini64.exe", "PotPlayer"), ("mpv.exe", "mpv") };
        foreach (var (exe, name) in executables)
        {
            string? path = null;
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
                if (key?.GetValue(null) is string value && File.Exists(value.Trim('"'))) { path = value.Trim('"'); break; }
            }
            path ??= new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Media Player", exe), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VideoLAN", "VLC", exe), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Windows Media Player", exe), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DAUM", "PotPlayer", exe) }.FirstOrDefault(File.Exists);
            if (path != null) result.Add(new(exe, name, path));
        }
        try
        {
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach(var arg in new[] { "-NoProfile", "-NonInteractive", "-Command", "Get-StartApps | Where-Object { $_.AppID -match 'ZuneMusic|WindowsMediaPlayer|VideoLAN' -or $_.Name -match 'Media Player|VLC|PotPlayer|MPC-HC' } | Select-Object Name,AppID | ConvertTo-Json -Compress" }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process != null)
            {
                var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(5000)) process.Kill();
                else if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output.Result))
                {
                    using var json = JsonDocument.Parse(output.Result);
                    var apps = json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement.EnumerateArray().ToArray() : new[] { json.RootElement };
                    foreach (var app in apps)
                    {
                        var id = app.GetProperty("AppID").GetString(); var name = app.GetProperty("Name").GetString();
                        if (id != null && id.Contains('!') && name != null) result.Add(new("app:" + id, name, AppId: id));
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or JsonException) { }
        result.AddRange(custom.Where(player => player.Executable != null && File.Exists(player.Executable)));
        return result.DistinctBy(player => player.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }
    internal static void Open(MediaPlayerChoice player, string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The media file is no longer available.", path);
        if (player.AppId != null) { ActivatePackaged(player.AppId, path); return; }
        Process.Start(StartInfo(player, path));
    }
    internal static ProcessStartInfo StartInfo(MediaPlayerChoice player, string path)
    {
        if (player.Executable == null) return new ProcessStartInfo(path) { UseShellExecute = true };
        var start = new ProcessStartInfo(player.Executable) { UseShellExecute = true };
        start.ArgumentList.Add(Path.GetFullPath(path)); return start;
    }
    static void ActivatePackaged(string id, string path)
    {
        var itemId = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref itemId, out var item));
        try
        {
            var arrayId = new Guid("B63EA76D-1F85-456F-A19C-48159EFA858B");
            Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromShellItem(item, ref arrayId, out var array));
            try
            {
                var manager = (IActivationManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"),true)!)!;
                try { Marshal.ThrowExceptionForHR(manager.ActivateForFile(id, array, "open", out _)); }
                finally { Marshal.ReleaseComObject(manager); }
            }
            finally { Marshal.ReleaseComObject(array); }
        }
        finally { Marshal.ReleaseComObject(item); }
    }
    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IShellItemArray { }
    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] string args, uint options, out uint process);
        [PreserveSig] int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string id, IShellItemArray items, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint process);
        [PreserveSig] int ActivateForProtocol([MarshalAs(UnmanagedType.LPWStr)] string id, IShellItemArray items, out uint process);
    }
    [DllImport("shell32.dll", CharSet=CharSet.Unicode)] static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object item);
    [DllImport("shell32.dll")] static extern int SHCreateShellItemArrayFromShellItem([MarshalAs(UnmanagedType.Interface)] object item, ref Guid iid, out IShellItemArray array);
}
