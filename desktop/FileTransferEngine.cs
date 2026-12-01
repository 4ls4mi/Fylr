using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Fylr;

internal enum ConflictChoice { Replace, Skip, KeepBoth }
internal enum ErrorChoice { Retry, Skip, Cancel }

internal sealed record ConflictInfo(string Source, string Existing, bool SourceIsFolder);
internal sealed record ConflictAnswer(ConflictChoice Choice, bool ApplyToAll);

// Shared between the worker thread and the progress window. Numbers are written by the worker and read by the UI timer.
internal sealed class TransferHost
{
    public readonly CancellationTokenSource Cancellation = new();
    public readonly ManualResetEventSlim Running = new(true);
    public long TotalBytes, DoneBytes;
    public int TotalItems, DoneItems;
    public volatile string Current = "";
    public volatile string Status = "Preparing…";
    public volatile bool Determinate = true;
    public Func<ConflictInfo, ConflictAnswer> Conflict = _ => new(ConflictChoice.KeepBoth, false);
    public Func<string, string, ErrorChoice> Failure = (_, _) => ErrorChoice.Skip;

    public bool Paused => !Running.IsSet;
    public void Pause() => Running.Reset();
    public void Resume() => Running.Set();
    public void Cancel() { Cancellation.Cancel(); Running.Set(); }
    public void Checkpoint()
    {
        Running.Wait(Cancellation.Token);
        Cancellation.Token.ThrowIfCancellationRequested();
    }
}

// Copy, move and delete in Fylr's own engine: Win32 CopyFileEx for the data, same-volume renames for moves,
// and Fylr's own progress, Replace / Skip / Keep both and error prompts through TransferHost.
internal static class FileTransferEngine
{
    const uint FailIfExists = 0x1, AllowDecryptedDestination = 0x8;
    const uint ProgressContinue = 0, ProgressCancel = 1;
    const int RequestAborted = 1235;

    delegate uint CopyProgress(long total, long transferred, long streamSize, long streamTransferred,
        uint stream, uint reason, IntPtr source, IntPtr destination, IntPtr data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CopyFileExW")]
    static extern bool CopyFileEx(string source, string destination, CopyProgress? progress, IntPtr data, ref int cancel, uint flags);

    static string Long(string path)
    {
        if (path.Length < 248 || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    static bool Exists(string path) => File.Exists(Long(path)) || Directory.Exists(Long(path));

    static bool IsLink(string path)
    {
        try { return (File.GetAttributes(Long(path)) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    static string Root(string path) => (Path.GetPathRoot(path) ?? "").TrimEnd('\\').ToUpperInvariant();

    internal static string KeepBothName(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        var isFolder = Directory.Exists(Long(path));
        var name = Path.GetFileName(path);
        var stem = isFolder ? name : Path.GetFileNameWithoutExtension(name);
        var extension = isFolder ? "" : Path.GetExtension(name);
        for (var index = 2; ; index++)
        {
            var candidate = Path.Combine(folder, $"{stem} ({index}){extension}");
            if (!Exists(candidate)) return candidate;
        }
    }

    sealed class Job(TransferHost host, TransferKind kind)
    {
        public readonly TransferHost Host = host;
        public readonly TransferKind Kind = kind;
        public readonly List<TransferredItem> Items = [];
        public bool Failed;
        public ConflictChoice? Standing;
        public int Cancel;
    }

    // Copies or moves every request into destination and reports the top-level items it placed there.
    internal static ShellOutcome<TransferredItem> Transfer(TransferHost host, IReadOnlyList<TransferRequest> requests, string destination, TransferKind kind)
    {
        var job = new Job(host, kind);
        var aborted = false;
        try
        {
            host.Status = "Preparing…";
            destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
            Directory.CreateDirectory(Long(destination));
            var plans = new List<(string Source, string Target, bool Folder, bool SameVolume)>();
            foreach (var request in requests)
            {
                host.Checkpoint();
                var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.Source));
                var folder = Directory.Exists(Long(source));
                var target = Path.Combine(destination, request.NewName ?? Path.GetFileName(source));
                if (folder && (target.Equals(source, StringComparison.OrdinalIgnoreCase) ||
                    target.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("A folder cannot be " + (kind == TransferKind.Move ? "moved" : "copied") + " into itself.");
                var sameVolume = kind == TransferKind.Move && Root(source) == Root(destination);
                plans.Add((source, target, folder, sameVolume));
                Measure(host, source, folder, sameVolume);
            }
            foreach (var plan in plans)
            {
                host.Checkpoint();
                Place(job, plan.Source, plan.Target, plan.Folder, plan.SameVolume, true);
            }
        }
        catch (OperationCanceledException) { aborted = true; }
        host.Status = aborted ? "Canceled" : "Finishing…";
        return new ShellOutcome<TransferredItem>(!aborted && !job.Failed, aborted, job.Items);
    }

    static void Measure(TransferHost host, string source, bool folder, bool sameVolume)
    {
        host.Status = "Preparing…";
        if (sameVolume) { host.TotalItems++; return; }
        if (!folder)
        {
            host.TotalItems++;
            try { host.TotalBytes += new FileInfo(Long(source)).Length; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return;
        }
        var pending = new Stack<string>();
        pending.Push(source);
        while (pending.TryPop(out var current))
        {
            host.Cancellation.Token.ThrowIfCancellationRequested();
            try
            {
                foreach (var info in new DirectoryInfo(Long(current)).EnumerateFileSystemInfos())
                {
                    if (info is DirectoryInfo directory)
                    {
                        if ((directory.Attributes & FileAttributes.ReparsePoint) == 0) pending.Push(directory.FullName);
                    }
                    else { host.TotalItems++; host.TotalBytes += ((FileInfo)info).Length; }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        host.TotalItems = Math.Max(host.TotalItems, 1);
    }

    static void Place(Job job, string source, string target, bool folder, bool sameVolume, bool top)
    {
        var host = job.Host;
        host.Checkpoint();
        if (source.Equals(target, StringComparison.OrdinalIgnoreCase)) return;
        var replaced = false;
        if (folder)
        {
            if (File.Exists(Long(target)))
            {
                var answer = Resolve(job, new ConflictInfo(source, target, true));
                if (answer == ConflictChoice.Skip) { Skipped(job, source, folder, sameVolume); return; }
                target = KeepBothName(target);
            }
            var merging = Directory.Exists(Long(target));
            if (sameVolume && !merging)
            {
                Guarded(job, source, () => Directory.Move(Long(source), Long(target)));
                host.DoneItems++;
                if (top) job.Items.Add(new TransferredItem(source, target, false));
                return;
            }
            var created = false;
            Guarded(job, source, () => { Directory.CreateDirectory(Long(target)); created = true; });
            if (!created) return;
            var failedBefore = job.Failed;
            List<FileSystemInfo> children = [];
            Guarded(job, source, () => children = new DirectoryInfo(Long(source)).EnumerateFileSystemInfos().ToList());
            foreach (var child in children)
            {
                var childPath = Path.Combine(source, child.Name);
                var isFolder = child is DirectoryInfo;
                if (isFolder && (child.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (sameVolume) Guarded(job, childPath, () => Directory.Move(Long(childPath), Long(Path.Combine(target, child.Name))));
                    continue;
                }
                Place(job, childPath, Path.Combine(target, child.Name), isFolder, sameVolume, false);
            }
            if (job.Kind == TransferKind.Move && job.Failed == failedBefore)
                Guarded(job, source, () => { if (!Directory.EnumerateFileSystemEntries(Long(source)).Any()) Directory.Delete(Long(source)); });
            if (top) job.Items.Add(new TransferredItem(source, target, merging));
            return;
        }

        if (Exists(target))
        {
            var answer = Resolve(job, new ConflictInfo(source, target, false));
            if (answer == ConflictChoice.Skip) { Skipped(job, source, folder, sameVolume); return; }
            if (answer == ConflictChoice.KeepBoth) target = KeepBothName(target);
            else replaced = true;
        }
        var done = false;
        while (!done)
        {
            try
            {
                host.Checkpoint();
                host.Current = Path.GetFileName(source);
                if (sameVolume) MoveFile(source, target, replaced);
                else
                {
                    CopyOne(job, source, target, replaced);
                    if (job.Kind == TransferKind.Move) DeleteFile(source);
                }
                done = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
            {
                var choice = host.Failure(source, error.Message);
                if (choice == ErrorChoice.Cancel) throw new OperationCanceledException();
                if (choice == ErrorChoice.Skip) { job.Failed = true; Skipped(job, source, folder, sameVolume); return; }
            }
        }
        host.DoneItems++;
        if (top) job.Items.Add(new TransferredItem(source, target, replaced));
    }

    // A skipped file still counts as handled so the progress bar reaches the end.
    static void Skipped(Job job, string source, bool folder, bool sameVolume)
    {
        if (sameVolume) { job.Host.DoneItems++; return; }
        try
        {
            if (!folder) { Interlocked.Add(ref job.Host.DoneBytes, new FileInfo(Long(source)).Length); job.Host.DoneItems++; }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    static ConflictChoice Resolve(Job job, ConflictInfo info)
    {
        if (job.Standing is { } standing) return standing;
        job.Host.Checkpoint();
        var answer = job.Host.Conflict(info);
        if (answer.ApplyToAll) job.Standing = answer.Choice;
        return answer.Choice;
    }

    // Runs one filesystem step, asking Retry / Skip / Cancel when it fails.
    static void Guarded(Job job, string path, Action step)
    {
        while (true)
        {
            try { job.Host.Checkpoint(); step(); return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
            {
                var choice = job.Host.Failure(path, error.Message);
                if (choice == ErrorChoice.Cancel) throw new OperationCanceledException();
                if (choice == ErrorChoice.Skip) { job.Failed = true; return; }
            }
        }
    }

    static void ClearReadOnly(string path)
    {
        try
        {
            var attributes = File.GetAttributes(Long(path));
            if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(Long(path), attributes & ~FileAttributes.ReadOnly);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    static void MoveFile(string source, string target, bool replace)
    {
        if (replace) ClearReadOnly(target);
        File.Move(Long(source), Long(target), replace);
    }

    static void DeleteFile(string path)
    {
        ClearReadOnly(path);
        File.Delete(Long(path));
    }

    static void CopyOne(Job job, string source, string target, bool replace)
    {
        var host = job.Host;
        if (replace) ClearReadOnly(target);
        long last = 0;
        job.Cancel = 0;
        CopyProgress callback = (total, transferred, _, _, _, _, _, _, _) =>
        {
            Interlocked.Add(ref host.DoneBytes, transferred - last);
            last = transferred;
            try { host.Checkpoint(); }
            catch (OperationCanceledException) { return ProgressCancel; }
            return ProgressContinue;
        };
        var cancel = job.Cancel;
        var ok = CopyFileEx(Long(source), Long(target), callback, IntPtr.Zero, ref cancel, replace ? AllowDecryptedDestination : FailIfExists | AllowDecryptedDestination);
        GC.KeepAlive(callback);
        if (ok) return;
        var error = Marshal.GetLastWin32Error();
        Interlocked.Add(ref host.DoneBytes, -last);
        if (error == RequestAborted || host.Cancellation.IsCancellationRequested) throw new OperationCanceledException();
        throw new Win32Exception(error);
    }

    // Permanent deletion with the same progress and error handling.
    internal static ShellOutcome<string> Delete(TransferHost host, IReadOnlyList<string> paths)
    {
        var job = new Job(host, TransferKind.Move);
        var removed = new List<string>();
        var aborted = false;
        try
        {
            host.Status = "Preparing…";
            foreach (var path in paths)
            {
                var folder = Directory.Exists(Long(path));
                if (folder) Measure(host, path, true, false); else host.TotalItems++;
            }
            host.TotalBytes = 0;
            foreach (var path in paths)
            {
                host.Checkpoint();
                var folder = Directory.Exists(Long(path));
                var before = job.Failed;
                RemoveTree(job, path, folder);
                if (job.Failed == before) removed.Add(path);
            }
        }
        catch (OperationCanceledException) { aborted = true; }
        return new ShellOutcome<string>(!aborted && !job.Failed, aborted, removed);
    }

    static void RemoveTree(Job job, string path, bool folder)
    {
        var host = job.Host;
        host.Checkpoint();
        if (!folder)
        {
            host.Current = Path.GetFileName(path);
            Guarded(job, path, () => DeleteFile(path));
            host.DoneItems++;
            return;
        }
        if (IsLink(path))
        {
            Guarded(job, path, () => Directory.Delete(Long(path)));
            host.DoneItems++;
            return;
        }
        List<FileSystemInfo> children = [];
        Guarded(job, path, () => children = new DirectoryInfo(Long(path)).EnumerateFileSystemInfos().ToList());
        var before = job.Failed;
        foreach (var child in children) RemoveTree(job, Path.Combine(path, child.Name), child is DirectoryInfo);
        if (job.Failed == before) Guarded(job, path, () =>
        {
            if ((File.GetAttributes(Long(path)) & FileAttributes.ReadOnly) != 0) File.SetAttributes(Long(path), FileAttributes.Directory);
            Directory.Delete(Long(path));
        });
    }
}
