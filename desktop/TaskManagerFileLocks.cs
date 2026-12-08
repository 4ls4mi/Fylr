using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Fylr;

internal static class TaskManagerFileLocks
{
    const int FileLimit = 4096, DirectoryLimit = 4096, MoreData = 234;

    internal sealed record Holder(int Pid, DateTime Started, string Name, string Service, bool Restartable);
    internal sealed record Report(IReadOnlyList<Holder> Holders, int FilesChecked, bool Partial);

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessIdentity
    {
        public int Pid;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessInfo
    {
        public ProcessIdentity Identity;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
        public int Type, Status, Session;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmStartSession(out uint session, int flags, StringBuilder key);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmRegisterResources(uint session, uint count, [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] files,
        uint processes, IntPtr processInfo, uint services, IntPtr serviceInfo);
    [DllImport("rstrtmgr.dll")]
    static extern int RmGetList(uint session, out uint required, ref uint count, [In, Out] ProcessInfo[]? processes, ref uint reason);
    [DllImport("rstrtmgr.dll")]
    static extern int RmEndSession(uint session);

    internal static Report Read(string path, CancellationToken cancellationToken)
    {
        var (files, partial) = CandidateFiles(path, cancellationToken);
        if (files.Count == 0) return new([], 0, partial);
        Check(RmStartSession(out var session, 0, new StringBuilder(33)));
        try
        {
            foreach (var batch in files.Chunk(256))
            {
                cancellationToken.ThrowIfCancellationRequested();
                Check(RmRegisterResources(session, (uint)batch.Length, batch, 0, IntPtr.Zero, 0, IntPtr.Zero));
            }
            uint count = 0, reason = 0;
            ProcessInfo[]? buffer = null;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = RmGetList(session, out var required, ref count, buffer, ref reason);
                if (result == 0)
                {
                    var holders = (buffer ?? []).Take((int)count).Select(Identify)
                        .DistinctBy(item => (item.Pid, item.Started)).OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                    return new(holders, files.Count, partial);
                }
                if (result != MoreData || required > 16384) Check(result);
                count = required;
                buffer = new ProcessInfo[count];
            }
            throw new IOException("The list of processes using these files kept changing.");
        }
        finally { RmEndSession(session); }
    }

    static Holder Identify(ProcessInfo info)
    {
        var timestamp = ((long)info.Identity.Creation.dwHighDateTime << 32) | (uint)info.Identity.Creation.dwLowDateTime;
        var start = timestamp > 0 ? DateTime.FromFileTimeUtc(timestamp) : default;
        return new(info.Identity.Pid, start, info.AppName, info.Service, info.Restartable);
    }

    static (List<string> Files, bool Partial) CandidateFiles(string path, CancellationToken cancellationToken)
    {
        path = Path.GetFullPath(path);
        if (File.Exists(path)) return ([path], false);
        if (!Directory.Exists(path)) throw new FileNotFoundException("Windows could not find the file or folder.");
        var pending = new Stack<string>();
        pending.Push(path);
        List<string> files = [];
        var walked = 0;
        var partial = false;
        while (pending.TryPop(out var folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++walked > DirectoryLimit) return (files, true);
            try
            {
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) { partial = true; continue; }
                    if (entry is DirectoryInfo)
                    {
                        if (pending.Count >= DirectoryLimit) partial = true;
                        else pending.Push(entry.FullName);
                    }
                    else
                    {
                        if (files.Count >= FileLimit) return (files, true);
                        files.Add(entry.FullName);
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { partial = true; }
        }
        return (files, partial);
    }

    static void Check(int result)
    {
        if (result != 0) throw new Win32Exception(result);
    }
}

sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        TmTable? fileLockTable;
        TextBlock? fileLockStatus;
        string? fileLockPath;
        CancellationTokenSource? fileLockScan;

        FrameworkElement BuildFileLocksTab()
        {
            var pane = new DockPanel();
            var buttons = new WrapPanel();
            DockPanel.SetDock(buttons, Dock.Top);
            pane.Children.Add(buttons);
            buttons.Children.Add(w.Capsule("\uE8E5", "Choose file", () =>
            {
                if (w.ChoosePath("Check which apps are using a file", null, ("All files", [])) is { } path) _ = ScanFileLocks(path);
            }));
            buttons.Children.Add(w.Capsule("\uE8B7", "Choose folder", () =>
            {
                if (w.ChoosePath("Check which apps are using files in a folder", null) is { } path) _ = ScanFileLocks(path);
            }));
            buttons.Children.Add(w.Capsule("\uE72C", "Rescan", () => { if (fileLockPath != null) _ = ScanFileLocks(fileLockPath); }));
            fileLockStatus = Text("Drop a file or folder here to see which apps are using it.", 12, muted);
            AutomationProperties.SetName(fileLockStatus, "File lock scan status");
            fileLockStatus.TextWrapping = TextWrapping.Wrap;
            fileLockStatus.Margin = new Thickness(0, 7, 0, 9);
            DockPanel.SetDock(fileLockStatus, Dock.Top);
            pane.Children.Add(fileLockStatus);
            fileLockTable = NewTable();
            fileLockTable.Columns.AddRange(
            [
                new TmColumn { Header = "Process", Width = 0 },
                new TmColumn { Header = "PID", Width = 95, Right = true },
                new TmColumn { Header = "Service", Width = 165 },
                new TmColumn { Header = "Started", Width = 155 }
            ]);
            fileLockTable.BuildHeader();
            fileLockTable.Activated += row =>
            {
                if (row.Tag is TaskManagerFileLocks.Holder holder) OpenHolderInDetails(holder);
            };
            fileLockTable.MenuFor = row =>
            {
                if (row.Tag is not TaskManagerFileLocks.Holder holder) return null;
                var menu = w.AcrylicMenu();
                menu.Items.Add(MenuAction("Go to process details", () => OpenHolderInDetails(holder)));
                var end = MenuAction("End task", () =>
                {
                    if (FindLockHolder(holder) is { } process) EndTask([process], tree: false);
                    else w.Notify("That process is no longer in the current task list.");
                });
                end.IsEnabled = FindLockHolder(holder) is { Pid: > 4 };
                menu.Items.Add(end);
                return menu;
            };
            pane.Children.Add(fileLockTable.Root);
            return pane;
        }

        void OpenHolderInDetails(TaskManagerFileLocks.Holder holder)
        {
            if (FindLockHolder(holder) == null)
            { w.Notify("That process is no longer in the current task list."); return; }
            GoTo("Details", "d:" + holder.Pid);
        }

        TaskProcess? FindLockHolder(TaskManagerFileLocks.Holder holder) => holder.Started == default ? null :
            procs.Find(item => item.Pid == holder.Pid && item.Started.ToUniversalTime() == holder.Started);

        async Task ScanFileLocks(string path)
        {
            if (fileLockStatus == null || fileLockTable == null) return;
            fileLockScan?.Cancel();
            using var scan = new CancellationTokenSource();
            fileLockScan = scan;
            fileLockPath = path;
            fileLockStatus.Text = "Checking " + path + "…";
            fileLockTable.SetRows([]);
            try
            {
                var result = await Task.Run(() => TaskManagerFileLocks.Read(path, scan.Token), scan.Token);
                if (!loaded || fileLockScan != scan) return;
                var limits = result.Partial ? " Some files could not be checked." : "";
                fileLockStatus.Text = result.Holders.Count == 0
                    ? $"No apps found using the {result.FilesChecked:N0} checked files.{limits}"
                    : $"{result.Holders.Count:N0} apps using files in {path}.{limits}";
                fileLockTable.SetRows(result.Holders.Select(holder => new TmRow
                {
                    Key = "lock:" + holder.Pid + ":" + holder.Started.Ticks, Tag = holder,
                    Cells = [holder.Name, holder.Pid.ToString(), holder.Service, holder.Started == default ? "" : holder.Started.ToLocalTime().ToString("g")]
                }).ToList());
            }
            catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
            {
                if (loaded && fileLockScan == scan) fileLockStatus.Text = "Windows could not check these file locks. " + error.Message;
            }
            finally { if (fileLockScan == scan) fileLockScan = null; }
        }

        void EnableFileLockDrops()
        {
            Root.AllowDrop = true;
            Root.PreviewDragOver += (_, args) =>
            {
                if (!args.Data.GetDataPresent(DataFormats.FileDrop)) return;
                args.Effects = DragDropEffects.Link;
                args.Handled = true;
            };
            Root.PreviewDrop += (_, args) =>
            {
                if (args.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;
                args.Handled = true;
                Select("FileLocks");
                _ = ScanFileLocks(paths[0]);
            };
        }
    }
}
