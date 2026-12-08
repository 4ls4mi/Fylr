using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Fylr;

internal enum TransferKind { Copy, Move }

// NewName restores an original name when an undo moves an item back after Windows renamed it.
internal sealed record TransferRequest(string Source, string? NewName = null);
internal sealed record TransferredItem(string Source, string Target, bool Replaced);
internal sealed record RecycledItem(string Original, string RecycledPath);
internal sealed record ShellOutcome<T>(bool Completed, bool Aborted, IReadOnlyList<T> Items);

// Copy, move and recycle through the same Windows file-operation engine File Explorer uses. Windows shows the
// familiar progress, Replace / Skip / Keep both prompts and elevation prompts, and reports back what it created
// so that Fylr can select the new items and undo them precisely.
internal static class ShellFileOperations
{
    const uint Silent = 0x0004, AllowUndo = 0x0040, NoConfirmation = 0x0010, NoErrorUi = 0x0400;
    const uint ShowElevationPrompt = 0x00040000, RecycleOnDelete = 0x00080000;
    const uint EmptyNoConfirmation = 0x0001, EmptyNoProgressUi = 0x0002, EmptyNoSound = 0x0004;
    const uint OverwriteExisting = 0x2; // TSF_OVERWRITE_EXIST
    const uint FileSystemPath = 0x80058000; // SIGDN_FILESYSPATH
    static readonly Guid FileOperationClass = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    static readonly Guid ShellItemId = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    internal static Task<ShellOutcome<TransferredItem>> TransferAsync(
        IntPtr owner, IReadOnlyList<TransferRequest> sources, string destination, TransferKind kind) =>
        OnStaThread(() => Run(owner, ShowElevationPrompt, sink => TopLevel(sink.Transferred, destination), operation =>
        {
            var folder = Open(destination);
            var items = new List<IntPtr>();
            try
            {
                foreach (var request in sources)
                {
                    var item = Open(request.Source);
                    items.Add(item);
                    var result = kind == TransferKind.Copy
                        ? operation.CopyItem(item, folder, request.NewName, IntPtr.Zero)
                        : operation.MoveItem(item, folder, request.NewName, IntPtr.Zero);
                    if (result < 0) Marshal.ThrowExceptionForHR(result);
                }
                return Perform(operation);
            }
            finally
            {
                foreach (var item in items) Marshal.Release(item);
                Marshal.Release(folder);
            }
        }));

    // Windows also reports every file inside a copied or moved folder; only the items placed directly in the destination matter.
    static List<TransferredItem> TopLevel(List<TransferredItem> items, string destination)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        return items.Where(item => string.Equals(Path.GetDirectoryName(item.Target), folder, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    // The name Explorer gives a copy pasted into the folder it came from: "name - Copy", then "name - Copy (2)".
    internal static string CopyName(string folder, string name, bool isFolder)
    {
        var stem = isFolder ? name : Path.GetFileNameWithoutExtension(name);
        var extension = isFolder ? "" : Path.GetExtension(name);
        var candidate = stem + " - Copy" + extension;
        for (var index = 2; File.Exists(Path.Combine(folder, candidate)) || Directory.Exists(Path.Combine(folder, candidate)); index++)
            candidate = stem + " - Copy (" + index + ")" + extension;
        return candidate;
    }

    internal static Task<ShellOutcome<RecycledItem>> RecycleAsync(IntPtr owner, IReadOnlyList<string> paths) =>
        OnStaThread(() => Run(owner, AllowUndo | RecycleOnDelete | NoConfirmation | NoErrorUi | Silent, sink => sink.Recycled, operation =>
        {
            var items = new List<IntPtr>();
            try
            {
                foreach (var path in paths)
                {
                    var item = Open(path);
                    items.Add(item);
                    var result = operation.DeleteItem(item, IntPtr.Zero);
                    if (result < 0) Marshal.ThrowExceptionForHR(result);
                }
                return Perform(operation);
            }
            finally { foreach (var item in items) Marshal.Release(item); }
        }));

    internal static Task<bool> EmptyRecycleBinAsync(IntPtr owner) => OnStaThread(() =>
        SHEmptyRecycleBinW(owner, null, EmptyNoConfirmation | EmptyNoProgressUi | EmptyNoSound) == 0);

    internal static Task<bool> DeleteRecycledItemsAsync(IReadOnlyList<WindowsNamespaceItem> items, IntPtr owner)
    {
        if (items.Count == 0) return Task.FromResult(false);
        var selections = items.Select(item => (byte[])item.IdList.Clone()).ToArray();
        return OnStaThread(() =>
        {
            try
            {
                var result = Run(owner, NoConfirmation | NoErrorUi | Silent, sink => sink.Recycled, operation =>
                {
                    var handles = new List<IntPtr>();
                    var parsed = SHParseDisplayName("shell:RecycleBinFolder", IntPtr.Zero, out var recycleBin, 0, out _);
                    try
                    {
                        if (parsed < 0 || recycleBin == IntPtr.Zero) return (false, false);
                        foreach (var selection in selections)
                        {
                            var id = WindowsNamespaceItems.AllocateIdList(selection);
                            if (id == IntPtr.Zero) return (false, false);
                            try
                            {
                                // Generic Windows namespace items can also identify live files. Require a child of
                                // the Recycle Bin and open that exact Shell object, without resolving its original path.
                                if (!ILIsParent(recycleBin, id, true)) return (false, false);
                                var opened = SHCreateItemFromIDList(id, in ShellItemId, out var item);
                                if (item != IntPtr.Zero) handles.Add(item);
                                if (opened < 0 || item == IntPtr.Zero || operation.DeleteItem(item, IntPtr.Zero) < 0)
                                    return (false, false);
                            }
                            finally { Marshal.FreeCoTaskMem(id); }
                        }
                        return Perform(operation);
                    }
                    finally
                    {
                        foreach (var item in handles) Marshal.Release(item);
                        Marshal.FreeCoTaskMem(recycleBin);
                    }
                });
                return result.Completed && !result.Aborted;
            }
            catch (COMException) { return false; }
        });
    }

    // Puts items back where they were deleted from, as the Recycle Bin's own Restore command does.
    internal static Task<bool> RestoreAsync(IReadOnlyList<string> recycledPaths) => OnStaThread(() =>
    {
        object? shell = null, bin = null, items = null;
        try
        {
            var wanted = new HashSet<string>(recycledPaths, StringComparer.OrdinalIgnoreCase);
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
            bin = ((dynamic)shell!).NameSpace(10);
            items = ((dynamic)bin).Items();
            var restored = 0;
            foreach (var entry in (System.Collections.IEnumerable)items)
            {
                try
                {
                    string path = ((dynamic)entry).Path;
                    if (!wanted.Contains(path)) continue;
                    ((dynamic)entry).InvokeVerb("undelete");
                    restored++;
                }
                finally { Marshal.ReleaseComObject(entry); }
            }
            return restored == wanted.Count;
        }
        catch (Exception error) when (error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException)
        { return false; }
        finally
        {
            foreach (var value in new[] { items, bin, shell }) if (value != null) Marshal.ReleaseComObject(value);
        }
    });

    static ShellOutcome<T> Run<T>(IntPtr owner, uint flags, Func<Sink, List<T>> collect, Func<IFileOperation, (bool Completed, bool Aborted)> queue)
    {
        var sink = new Sink();
        var type = Type.GetTypeFromCLSID(FileOperationClass) ?? throw new COMException("Windows file operations are unavailable.");
        var operation = (IFileOperation)Activator.CreateInstance(type)!;
        uint cookie = 0;
        var advised = false;
        try
        {
            Marshal.ThrowExceptionForHR(operation.SetOperationFlags(flags));
            if (owner != IntPtr.Zero) operation.SetOwnerWindow(owner);
            advised = operation.Advise(sink, out cookie) >= 0;
            var (completed, aborted) = queue(operation);
            return new ShellOutcome<T>(completed, aborted, collect(sink));
        }
        finally
        {
            if (advised) operation.Unadvise(cookie);
            Marshal.ReleaseComObject(operation);
        }
    }

    static (bool Completed, bool Aborted) Perform(IFileOperation operation)
    {
        var result = operation.PerformOperations();
        var inspected = operation.GetAnyOperationsAborted(out var aborted);
        return (result >= 0 && inspected >= 0 && !aborted, aborted);
    }

    static IntPtr Open(string path)
    {
        var id = ShellItemId;
        var result = SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out var item);
        if (result < 0 || item == IntPtr.Zero) Marshal.ThrowExceptionForHR(result < 0 ? result : -2147467259);
        return item;
    }

    static string? PathOf(IntPtr item)
    {
        if (item == IntPtr.Zero || SHGetIDListFromObject(item, out var list) < 0) return null;
        try
        {
            if (SHGetNameFromIDList(list, FileSystemPath, out var name) < 0 || name == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(name); }
            finally { Marshal.FreeCoTaskMem(name); }
        }
        finally { Marshal.FreeCoTaskMem(list); }
    }

    // The shell's COM apartment rules require an STA thread; a dedicated one keeps the UI responsive
    // while Windows shows its own progress and conflict dialogs.
    static Task<T> OnStaThread<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.SetResult(work()); }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true, Name = "Fylr shell file operation" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    sealed class Sink : IFileOperationProgressSink
    {
        public readonly List<TransferredItem> Transferred = [];
        public readonly List<RecycledItem> Recycled = [];

        void Transfer(uint flags, IntPtr item, int result, IntPtr created)
        {
            // A skipped item reports success without creating anything.
            if (result < 0 || created == IntPtr.Zero) return;
            if (PathOf(item) is { } source && PathOf(created) is { } target)
                Transferred.Add(new TransferredItem(source, target, (flags & OverwriteExisting) != 0));
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, IntPtr item, string newName) => 0;
        public int PostRenameItem(uint flags, IntPtr item, string newName, int result, IntPtr created) => 0;
        public int PreMoveItem(uint flags, IntPtr item, IntPtr destination, string newName) => 0;
        public int PostMoveItem(uint flags, IntPtr item, IntPtr destination, string newName, int result, IntPtr created)
        { Transfer(flags, item, result, created); return 0; }
        public int PreCopyItem(uint flags, IntPtr item, IntPtr destination, string newName) => 0;
        public int PostCopyItem(uint flags, IntPtr item, IntPtr destination, string newName, int result, IntPtr created)
        { Transfer(flags, item, result, created); return 0; }
        public int PreDeleteItem(uint flags, IntPtr item) => 0;
        public int PostDeleteItem(uint flags, IntPtr item, int result, IntPtr created)
        {
            if (result >= 0 && created != IntPtr.Zero && PathOf(item) is { } original && PathOf(created) is { } recycled)
                Recycled.Add(new RecycledItem(original, recycled));
            return 0;
        }
        public int PreNewItem(uint flags, IntPtr destination, string newName) => 0;
        public int PostNewItem(uint flags, IntPtr destination, string newName, string template, uint attributes, int result, IntPtr created) => 0;
        public int UpdateProgress(uint total, uint sofar) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        [PreserveSig] int SetProgressDialog(IntPtr dialog);
        [PreserveSig] int SetProperties(IntPtr properties);
        [PreserveSig] int SetOwnerWindow(IntPtr owner);
        [PreserveSig] int ApplyPropertiesToItem(IntPtr item);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr items);
        [PreserveSig] int RenameItem(IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);
        [PreserveSig] int RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        [PreserveSig] int MoveItem(IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IntPtr sink);
        [PreserveSig] int MoveItems(IntPtr items, IntPtr destination);
        [PreserveSig] int CopyItem(IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IntPtr sink);
        [PreserveSig] int CopyItems(IntPtr items, IntPtr destination);
        [PreserveSig] int DeleteItem(IntPtr item, IntPtr sink);
        [PreserveSig] int DeleteItems(IntPtr items);
        [PreserveSig] int NewItem(IntPtr destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? template, IntPtr sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        [PreserveSig] int PostRenameItem(uint flags, IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string newName, int result, IntPtr created);
        [PreserveSig] int PreMoveItem(uint flags, IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        [PreserveSig] int PostMoveItem(uint flags, IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string newName, int result, IntPtr created);
        [PreserveSig] int PreCopyItem(uint flags, IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        [PreserveSig] int PostCopyItem(uint flags, IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string newName, int result, IntPtr created);
        [PreserveSig] int PreDeleteItem(uint flags, IntPtr item);
        [PreserveSig] int PostDeleteItem(uint flags, IntPtr item, int result, IntPtr created);
        [PreserveSig] int PreNewItem(uint flags, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        [PreserveSig] int PostNewItem(uint flags, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string newName,
            [MarshalAs(UnmanagedType.LPWStr)] string template, uint attributes, int result, IntPtr created);
        [PreserveSig] int UpdateProgress(uint total, uint sofar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IntPtr item);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHEmptyRecycleBinW(IntPtr owner, string? rootPath, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHParseDisplayName(string path, IntPtr bind, out IntPtr item, uint mask, out uint attributes);

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern int SHCreateItemFromIDList(IntPtr path, in Guid iid, out IntPtr item);

    [DllImport("shell32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool ILIsParent(IntPtr parent, IntPtr child, [MarshalAs(UnmanagedType.Bool)] bool immediate);

    [DllImport("shell32.dll")]
    static extern int SHGetIDListFromObject(IntPtr unknown, out IntPtr list);

    [DllImport("shell32.dll")]
    static extern int SHGetNameFromIDList(IntPtr list, uint kind, out IntPtr name);
}
