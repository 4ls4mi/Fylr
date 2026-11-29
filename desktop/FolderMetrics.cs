using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Fylr;

sealed record FolderMetrics(long Bytes, long Items, bool Readable, bool Complete)
{
    internal static FolderMetrics Read(string path, CancellationToken token)
    {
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
    readonly Dictionary<string, Task<FolderMetrics>> folderMetrics = new(StringComparer.OrdinalIgnoreCase);
    CancellationTokenSource metricsCancellation = new();
    string? metricsLocation;

    void ResetFolderMetrics()
    {
        metricsCancellation.Cancel();
        metricsCancellation.Dispose();
        metricsCancellation = new();
        folderMetrics.Clear();
        metricsLocation = Location;
    }

    async Task<FolderMetrics> ReadFolderMetrics(string path, CancellationToken token)
    {
        await sizeWorkers.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => FolderMetrics.Read(path, token), token).ConfigureAwait(false); }
        finally { sizeWorkers.Release(); }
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
        LoadItemInViewport(owner, () =>
        {
            // Scans have their own two-worker queue. A large folder must not delay icons in the viewport.
            _ = PopulateMetrics();
            return Task.CompletedTask;
        });
        async Task PopulateMetrics()
        {
            var token = metricsCancellation.Token;
            try
            {
                if (!folderMetrics.TryGetValue(entry.Path, out var task))
                    folderMetrics[entry.Path] = task = ReadFolderMetrics(entry.Path, token);
                var result = await task;
                if (token.IsCancellationRequested || !owner.IsLoaded || shuttingDown) return;
                if (items != null) items.Text = result.Readable ? $"{result.Items:N0} {(result.Items == 1 ? "item" : "items")}" : "—";
                if (size == null) return;
                size.Text = !result.Readable ? "—" : (result.Complete ? "" : "≥ ") + SizeText(result.Bytes);
                if (!result.Complete) size.ToolTip = result.Readable ? "Total of accessible files." : "Folder size is unavailable.";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }
}
