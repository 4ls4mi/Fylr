using Microsoft.Win32.SafeHandles;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed record PreviousItemVersion(DateTimeOffset Time, string Path)
    {
        public override string ToString() => Time.ToLocalTime().ToString("f", CultureInfo.CurrentCulture);
    }

    void PopulatePreviousVersions(StackPanel page, TabControl tabs, TabItem tab, Window dialog, ItemPropertyDetails item,
        CancellationToken cancellation)
    {
        var status = Text("Select Previous versions to look for available snapshots.", 12, Muted);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(0, 6, 0, 6);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        page.Children.Add(status);
        var list = ItemPropertiesList("Available versions");
        list.Visibility = Visibility.Collapsed;
        list.MaxHeight = 230;
        AutomationProperties.SetAutomationId(list, "FylrPreviousVersionsList");
        AutomationProperties.SetName(list, "Available versions");
        page.Children.Add(list);
        var actions = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
        var refresh = PickerAction("\uE72C", "Refresh versions", () => { });
        refresh.Click += (_, _) => _ = Refresh();
        var open = PickerAction("\uE838", "Open version", () =>
        {
            if (list.SelectedItem is PreviousItemVersion version) Run(() => OpenPath(version.Path));
        });
        var copy = PickerAction("\uE8C8", "Restore a copy…", () => _ = RestoreCopy());
        open.IsEnabled = copy.IsEnabled = false;
        foreach (var button in new[] { refresh, open, copy })
        {
            button.Margin = new Thickness(0, 0, 6, 4);
            actions.Children.Add(button);
        }
        page.Children.Add(actions);
        list.SelectionChanged += (_, _) => open.IsEnabled = copy.IsEnabled = list.SelectedItem != null;
        var started = false;
        tabs.SelectionChanged += (_, args) =>
        {
            if (args.OriginalSource != tabs || tabs.SelectedItem != tab || started) return;
            _ = Refresh();
        };

        async Task Refresh()
        {
            if (!refresh.IsEnabled) return;
            started = true;
            refresh.IsEnabled = false;
            status.Text = "Looking for available versions…";
            list.ItemsSource = null;
            list.Visibility = Visibility.Collapsed;
            try
            {
                var versions = await Task.Run(() => ReadPreviousVersions(item.Path, cancellation), cancellation).ConfigureAwait(false);
                if (cancellation.IsCancellationRequested) return;
                await page.Dispatcher.InvokeAsync(() =>
                {
                    list.ItemsSource = versions;
                    if (versions.Length != 0)
                    {
                        list.Visibility = Visibility.Visible;
                        list.SelectedIndex = 0;
                    }
                    status.Text = versions.Length == 0 ? "No accessible snapshots contain this item." : "Choose the version to open or save as a copy.";
                });
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                if (!cancellation.IsCancellationRequested)
                    await page.Dispatcher.InvokeAsync(() => status.Text = error.Message);
            }
            finally
            {
                if (!cancellation.IsCancellationRequested)
                    await page.Dispatcher.InvokeAsync(() => refresh.IsEnabled = true);
            }
        }

        async Task RestoreCopy()
        {
            if (list.SelectedItem is not PreviousItemVersion version) return;
            var target = ChoosePickerPath("Choose where to restore this copy", Path.GetDirectoryName(item.Path), [], owner: dialog);
            if (target == null) return;
            var filename = item.Drive != null ? "Drive " + item.Path[0] + " snapshot" : item.Name;
            var name = ShellFileOperations.CopyName(target, filename, item.Folder);
            actions.IsEnabled = false;
            status.Text = "Restoring the copy…";
            try
            {
                var owner = new WindowInteropHelper(dialog).Handle;
                if (item.Folder)
                {
                    var result = await ShellFileOperations.TransferAsync(owner, [new TransferRequest(version.Path, name)], target, TransferKind.Copy);
                    status.Text = result.Completed ? $"Restored {name}." : "The copy was interrupted.";
                }
                else
                {
                    await Task.Run(() => File.Copy(version.Path, Path.Combine(target, name), overwrite: false), cancellation);
                    status.Text = $"Restored {name}.";
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException or COMException)
            {
                if (!cancellation.IsCancellationRequested) status.Text = error.Message;
            }
            finally { if (!cancellation.IsCancellationRequested) actions.IsEnabled = true; }
        }

        void Run(Action action)
        {
            try { action(); }
            catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException or InvalidOperationException)
            { status.Text = error.Message; }
        }
    }

    static async Task<PreviousItemVersion[]> ReadPreviousVersions(string path, CancellationToken cancellation)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
        if (path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return ReadShareVersions(path);
        var root = Path.GetPathRoot(path);
        if (root?.Length == 3 && new DriveInfo(root).DriveType == DriveType.Network)
        {
            if (SharePath(path) is { } unc) return ReadShareVersions(unc);
            throw new IOException("The mapped network location could not be opened.");
        }
        var mount = new StringBuilder(32768);
        var volume = new StringBuilder(128);
        if (!PropertyVolumePath(path, mount, mount.Capacity) ||
            !PropertyVolumeName(mount.ToString(), volume, volume.Capacity))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var relative = Path.GetRelativePath(mount.ToString(), path);
        const string script = """
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            $versions = @(Get-CimInstance -ClassName Win32_ShadowCopy -Property VolumeName,DeviceObject,InstallDate |
                ForEach-Object { [PSCustomObject]@{ Volume = $_.VolumeName; Device = $_.DeviceObject; Date = $_.InstallDate.ToString('o') } })
            ConvertTo-Json -InputObject $versions -Compress
            """;
        var (code, text) = await RunPropertyCommand(@"WindowsPowerShell\v1.0\powershell.exe",
            ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script], cancellation).ConfigureAwait(false);
        if (code != 0) throw new IOException("Windows could not read local snapshots. A backup provider and sufficient permissions are required.");
        var prefix = @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy";
        using var json = JsonDocument.Parse(text);
        List<PreviousItemVersion> versions = [];
        foreach (var snapshot in json.RootElement.EnumerateArray())
        {
            cancellation.ThrowIfCancellationRequested();
            if (!string.Equals(snapshot.GetProperty("Volume").GetString(), volume.ToString(), StringComparison.OrdinalIgnoreCase) ||
                snapshot.GetProperty("Device").GetString() is not { } device || !device.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !uint.TryParse(device.AsSpan(prefix.Length).TrimEnd('\\'), NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
                !snapshot.GetProperty("Date").TryGetDateTimeOffset(out var date)) continue;
            var candidate = Path.Combine(device.TrimEnd('\\') + "\\", relative == "." ? "" : relative);
            if (File.Exists(candidate) || Directory.Exists(candidate)) versions.Add(new(date, candidate));
        }
        return versions.OrderByDescending(version => version.Time).ToArray();
    }

    static PreviousItemVersion[] ReadShareVersions(string path)
    {
        var root = Path.GetPathRoot(path) ?? throw new IOException("The network share root is unavailable.");
        using var handle = OpenSnapshotItem(path, 0x80000000, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var response = new byte[128 * 1024];
        if (!ReadSnapshotTimes(handle, 0x00144064, IntPtr.Zero, 0, response, response.Length, out var read, IntPtr.Zero))
        {
            var code = Marshal.GetLastWin32Error();
            if (code is 1 or 50) throw new NotSupportedException("This server does not expose previous versions over SMB.");
            throw new Win32Exception(code);
        }
        var relative = Path.GetRelativePath(root, path);
        return ReadSmbSnapshotTimes(response.AsSpan(0, read)).Select(version =>
            new PreviousItemVersion(version.Time, Path.Combine(root, version.Token, relative == "." ? "" : relative)))
            .OrderByDescending(version => version.Time).ToArray();
    }

    static (DateTimeOffset Time, string Token)[] ReadSmbSnapshotTimes(ReadOnlySpan<byte> response)
    {
        const int header = 12;
        if (response.Length < header) throw new IOException("The server returned an incomplete snapshot list.");
        var total = BinaryPrimitives.ReadUInt32LittleEndian(response);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(response[4..]);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(response[8..]);
        if (total == 0) return [];
        if (count == 0 || count != total || length > response.Length - header || length % 2 != 0)
            throw new IOException("The server returned an incomplete snapshot list.");
        var stamps = Encoding.Unicode.GetString(response.Slice(header, (int)length)).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (stamps.Length != count) throw new IOException("The server returned an invalid snapshot list.");
        List<(DateTimeOffset, string)> versions = [];
        foreach (var stamp in stamps)
            if (DateTimeOffset.TryParseExact(stamp, "'@GMT-'yyyy.MM.dd-HH.mm.ss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time))
                versions.Add((time, stamp));
        return versions.ToArray();
    }

    static string? SharePath(string path)
    {
        int bytes = 0;
        if (UniversalShareName(path, 1, IntPtr.Zero, ref bytes) != 234 || bytes <= 0 || bytes > 128 * 1024) return null;
        var buffer = Marshal.AllocHGlobal(bytes);
        try { return UniversalShareName(path, 1, buffer, ref bytes) == 0 ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer)) : null; }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool PropertyVolumePath(string path, StringBuilder volume, int length);
    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool PropertyVolumeName(string path, StringBuilder volume, int length);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle OpenSnapshotItem(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    static extern bool ReadSnapshotTimes(SafeFileHandle handle, uint control, IntPtr input, int inputBytes, [Out] byte[] output,
        int outputBytes, out int bytesReturned, IntPtr overlapped);
    [DllImport("mpr.dll", EntryPoint = "WNetGetUniversalNameW", CharSet = CharSet.Unicode)]
    static extern int UniversalShareName(string path, int level, IntPtr buffer, ref int bytes);
}
