using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Fylr;

sealed record FolderMetrics(long Bytes, long Items, bool Readable, bool Complete)
{
    internal static FolderMetrics Read(string path, CancellationToken token)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var root = new DirectoryInfo(path);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        var options = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 };
        long bytes = 0, children = 0;
        bool readable = false, complete = true;
        while (pending.TryPop(out var dir))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (dir == root) return new(0, 0, false, false);
                    continue;
                }
                foreach (var entry in dir.EnumerateFileSystemInfos("*", options))
                {
                    token.ThrowIfCancellationRequested();
                    // Bound automatic background scans so browsing a drive cannot trigger
                    // an unbounded walk through games, caches, or network trees.
                    if (elapsed.ElapsedMilliseconds >= 250) return new(bytes, children, readable, false);
                    if (dir == root) { children++; readable = true; }
                    try
                    {
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (entry is DirectoryInfo child) pending.Push(child);
                        else if (entry is FileInfo file) bytes += file.Length;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { complete = false; }
                }
                if (dir == root) readable = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { complete = false; }
        }
        return new(bytes, children, readable, complete);
    }
}

sealed partial class FylrWindow
{
    // One disk walk across all open browser windows. Completed sizes survive Back/Forward.
    static readonly SemaphoreSlim folderScanSlot = new(1, 1);
    readonly Dictionary<string, (DateTime Modified, long At, FolderMetrics Result)> folderMetrics = new(StringComparer.OrdinalIgnoreCase);
    CancellationTokenSource metricsCancellation = new();
    string? metricsLocation;
    long metricsResumeAt;
    string? measuringFolder;
    bool measurementInvalidated;

    void DeferFolderScans() => metricsResumeAt = Environment.TickCount64 + 700;

    void ResetFolderMetrics(bool clearCache = true)
    {
        metricsCancellation.Cancel();
        metricsCancellation.Dispose();
        metricsCancellation = new();
        if (clearCache) folderMetrics.Clear();
        metricsLocation = Location;
        DeferFolderScans();
    }

    void InvalidateFolderMetrics(string path)
    {
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            folderMetrics.Remove(current);
            if (string.Equals(current, measuringFolder, StringComparison.OrdinalIgnoreCase)) measurementInvalidated = true;
        }
    }

    bool TryFolderMetrics(FileEntry entry, out FolderMetrics result)
    {
        if (folderMetrics.TryGetValue(entry.Path, out var cached) &&
            cached.Modified == entry.Modified && Environment.TickCount64 - cached.At < 300_000)
        {
            result = cached.Result;
            return true;
        }
        result = null!;
        return false;
    }

    void BindFolderMetrics(FrameworkElement owner, FileEntry entry, TextBlock? size, TextBlock? items = null)
    {
        if (Path.TrimEndingDirectorySeparator(entry.Path).Equals(Path.GetPathRoot(entry.Path), StringComparison.OrdinalIgnoreCase))
        {
            var (total, _) = Space(drives.Find(d => d.Name.Equals(Path.GetPathRoot(entry.Path), StringComparison.OrdinalIgnoreCase)));
            if (size != null) size.Text = total > 0 ? SizeText(total) : "—";
            if (items != null) items.Text = "—";
            return;
        }
        if (TryFolderMetrics(entry, out var completed))
        {
            Display(completed);
            return;
        }

        void Queue() => LoadItemInViewport(owner, () =>
        {
            // A waiting disk scan should never occupy an artwork loader.
            _ = Populate(metricsCancellation.Token);
            return Task.CompletedTask;
        });

        async Task Populate(CancellationToken token)
        {
            try
            {
                long delay;
                while ((delay = metricsResumeAt - Environment.TickCount64) > 0)
                    await Task.Delay((int)delay, token);
                await folderScanSlot.WaitAsync(token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (!owner.IsLoaded || shuttingDown) return;
                    var (_, viewport) = FindWorkViewport(owner);
                    if (metricsResumeAt > Environment.TickCount64 || !ItemIntersectsViewport(owner, viewport ?? scroll))
                    {
                        Queue();
                        return;
                    }
                    if (!TryFolderMetrics(entry, out var measured))
                    {
                        measuringFolder = entry.Path;
                        measurementInvalidated = false;
                        measured = await Task.Run(() => FolderMetrics.Read(entry.Path, token), token);
                        token.ThrowIfCancellationRequested();
                        if (shuttingDown) return;
                        if (measurementInvalidated)
                        {
                            if (owner.IsLoaded) Queue();
                            return;
                        }
                        if (folderMetrics.Count >= 512) folderMetrics.Remove(folderMetrics.MinBy(pair => pair.Value.At).Key);
                        folderMetrics[entry.Path] = (entry.Modified, Environment.TickCount64, measured);
                    }
                    if (owner.IsLoaded) Display(measured);
                }
                finally { measuringFolder = null; folderScanSlot.Release(); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // A picker in this window can stay open while the underlying browser refreshes.
                if (owner.IsLoaded && !shuttingDown && FindWorkViewport(owner).Picker != null) Queue();
            }
        }

        void Display(FolderMetrics result)
        {
            if (items != null) items.Text = result.Readable ? $"{result.Items:N0} {(result.Items == 1 ? "item" : "items")}" : "—";
            if (size == null) return;
            size.Text = !result.Readable ? "—" : (result.Complete ? "" : "≥ ") + SizeText(result.Bytes);
            if (!result.Complete) size.ToolTip = result.Readable ? "Partial total: the background scan was limited to keep browsing responsive, or some files were inaccessible." : "Folder size is unavailable.";
        }

        Queue();
    }
}
