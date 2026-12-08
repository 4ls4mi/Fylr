using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Fylr;

sealed record WindowsNamespaceItem(string Name, string ParsingName, bool IsFolder, string? FileSystemPath, byte[] IdList)
{
    internal NamespaceItemDetails? Details { get; init; }
}

sealed record NamespaceItemDetails(string? OriginalLocation, DateTime? DeletedAt, string? Type, long? Bytes);

sealed record WindowsNamespaceResult(IReadOnlyList<WindowsNamespaceItem> Items, string? ParentParsingName, int ErrorCode)
{
    public bool Success => ErrorCode >= 0;
}

static partial class WindowsNamespaceItems
{
    const int Unexpected = unchecked((int)0x8000FFFF);
    const uint ApartmentThreaded = 2;
    const uint EnumerateFoldersAndFiles = 0x20 | 0x40;
    const uint FolderAttribute = 0x20000000;
    const uint NormalDisplay = 0;
    const uint DesktopParsing = 0x80028000;
    const uint FileSystemName = 0x80058000;
    const uint InvokeIdList = 0x0000000C;
    const uint NoErrorDialog = 0x00000400;
    const int MaximumIdListSize = 1024 * 1024;

    public static WindowsNamespaceResult Read(string parsingName)
    {
        var result = CoInitializeEx(IntPtr.Zero, ApartmentThreaded);
        if (result < 0) return new([], null, result);
        try
        {
            var contents = ReadInApartment(parsingName);
            if (contents.Items.Count == 0 && System.IO.Path.IsPathFullyQualified(parsingName) &&
                parsingName.EndsWith(".library-ms", StringComparison.OrdinalIgnoreCase))
                return ReadLibraryDefinition(parsingName, contents);
            return contents;
        }
        catch (COMException error) { return new([], null, error.HResult); }
        finally { CoUninitialize(); }
    }

    static WindowsNamespaceResult ReadInApartment(string parsingName)
    {
        IntPtr path = IntPtr.Zero;
        IShellFolder? folder = null;
        IEnumIdList? children = null;
        var items = new List<WindowsNamespaceItem>();
        string? parent = null;
        try
        {
            var result = SHParseDisplayName(parsingName, IntPtr.Zero, out path, 0, out _);
            if (result < 0 || path == IntPtr.Zero) return new(items, parent, FailureCode(result));
            parent = ParentName(path);
            var folderId = typeof(IShellFolder).GUID;
            result = Marshal.ReadInt16(path) == 0
                ? SHGetDesktopFolder(out folder)
                : SHBindToObject(IntPtr.Zero, path, IntPtr.Zero, in folderId, out folder);
            if (result < 0 || folder == null) return new(items, parent, FailureCode(result));
            result = folder.EnumObjects(IntPtr.Zero, EnumerateFoldersAndFiles, out children);
            if (result < 0 || children == null) return new(items, parent, result);

            var recycle = parsingName.Equals("shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase) ||
                parsingName.EndsWith("::{645FF040-5081-101B-9F08-00AA002F954E}", StringComparison.OrdinalIgnoreCase);
            while (true)
            {
                result = children.Next(1, out var child, out var count);
                try
                {
                    if (result != 0 || count == 0 || child == IntPtr.Zero) return new(items, parent, result);
                    var item = ReadChild(path, child, recycle);
                    if (item != null) items.Add(item);
                }
                finally { Marshal.FreeCoTaskMem(child); }
            }
        }
        finally
        {
            if (children != null) Marshal.ReleaseComObject(children);
            if (folder != null) Marshal.ReleaseComObject(folder);
            Marshal.FreeCoTaskMem(path);
        }
    }

    static WindowsNamespaceItem? ReadChild(IntPtr parent, IntPtr child, bool recycle)
    {
        var absolute = ILCombine(parent, child);
        if (absolute == IntPtr.Zero) return null;
        IShellItem? item = null;
        try
        {
            var itemId = typeof(IShellItem).GUID;
            if (SHCreateItemFromIDList(absolute, in itemId, out item) < 0 || item == null) return null;
            var label = NameOf(item, NormalDisplay);
            if (string.IsNullOrWhiteSpace(label)) return null;
            var filePath = NameOf(item, FileSystemName);
            // Exact item actions remain available even for Shell objects without a text parsing name.
            var parsing = NameOf(item, DesktopParsing) ?? filePath ?? "";
            var size = ILGetSize(absolute);
            if (size is < 2 or > MaximumIdListSize) return null;
            var bytes = new byte[size];
            Marshal.Copy(absolute, bytes, 0, bytes.Length);
            var isFolder = item.GetAttributes(FolderAttribute, out var flags) >= 0 && (flags & FolderAttribute) != 0;
            return new(label, parsing, isFolder, filePath, bytes) { Details = recycle ? ItemMetadata.ReadRecycledItem(absolute) : null };
        }
        finally
        {
            if (item != null) Marshal.ReleaseComObject(item);
            Marshal.FreeCoTaskMem(absolute);
        }
    }

    static string? ParentName(IntPtr path)
    {
        var itemId = typeof(IShellItem).GUID;
        IShellItem? item = null, parent = null;
        try
        {
            if (SHCreateItemFromIDList(path, in itemId, out item) < 0 || item == null) return null;
            return item.GetParent(out parent) >= 0 && parent != null ? NameOf(parent, DesktopParsing) : null;
        }
        finally
        {
            if (parent != null) Marshal.ReleaseComObject(parent);
            if (item != null) Marshal.ReleaseComObject(item);
        }
    }

    static string? NameOf(IShellItem item, uint kind)
    {
        var hresult = item.GetDisplayName(kind, out var value);
        try { return hresult >= 0 ? Marshal.PtrToStringUni(value) : null; }
        finally { Marshal.FreeCoTaskMem(value); }
    }

    static int FailureCode(int result) => result < 0 ? result : Unexpected;

    public static bool Open(WindowsNamespaceItem item, IntPtr owner = default) => Open(item.IdList, owner);

    public static bool Open(string parsingName, IntPtr owner = default)
    {
        var result = SHParseDisplayName(parsingName, IntPtr.Zero, out var id, 0, out _);
        try { return result >= 0 && Execute(id, owner); }
        finally { Marshal.FreeCoTaskMem(id); }
    }

    static bool Open(byte[] bytes, IntPtr owner)
    {
        var id = AllocateIdList(bytes);
        try { return Execute(id, owner); }
        finally { Marshal.FreeCoTaskMem(id); }
    }

    public static IntPtr AllocateIdList(byte[] bytes)
    {
        if (bytes.Length is < 2 or > MaximumIdListSize) return IntPtr.Zero;
        var offset = 0;
        while (true)
        {
            var remaining = bytes.AsSpan(offset);
            if (remaining.Length < 2) return IntPtr.Zero;
            var length = BinaryPrimitives.ReadUInt16LittleEndian(remaining);
            if (length == 0)
            {
                if (remaining.Length != 2) return IntPtr.Zero;
                break;
            }
            if (length < 2 || length > remaining.Length - 2) return IntPtr.Zero;
            offset += length;
        }
        var path = Marshal.AllocCoTaskMem(bytes.Length);
        Marshal.Copy(bytes, 0, path, bytes.Length);
        return path;
    }

    static bool Execute(IntPtr path, IntPtr owner)
    {
        if (path == IntPtr.Zero) return false;
        var launch = new ShellExecuteInfo
        {
            Size = (uint)Marshal.SizeOf<ShellExecuteInfo>(),
            Mask = InvokeIdList | NoErrorDialog,
            Owner = owner,
            Show = 1,
            IdList = path
        };
        return ShellExecuteExW(ref launch);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ShellExecuteInfo
    {
        public uint Size, Mask;
        public IntPtr Owner, Verb, File, Parameters, Directory;
        public int Show;
        public IntPtr Instance, IdList, Class, ClassKey;
        public uint Hotkey;
        public IntPtr Monitor, Process;
    }

    [ComImport, Guid("000214e6-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        void ParseDisplayName();
        [PreserveSig] int EnumObjects(IntPtr owner, uint flags, out IEnumIdList? items);
    }

    [ComImport, Guid("000214f2-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumIdList
    {
        [PreserveSig] int Next(uint count, out IntPtr item, out uint fetched);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler();
        [PreserveSig] int GetParent(out IShellItem? item);
        [PreserveSig] int GetDisplayName(uint kind, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint flags);
    }

    [DllImport("ole32.dll")]
    static extern int CoInitializeEx(IntPtr reserved, uint flags);
    [DllImport("ole32.dll")]
    static extern void CoUninitialize();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHParseDisplayName(string name, IntPtr bind, out IntPtr item, uint mask, out uint flags);
    [DllImport("shell32.dll")]
    static extern int SHGetDesktopFolder(out IShellFolder? folder);
    [DllImport("shell32.dll")]
    static extern int SHBindToObject(IntPtr folder, IntPtr item, IntPtr bind, in Guid iid, out IShellFolder? result);
    [DllImport("shell32.dll")]
    static extern int SHCreateItemFromIDList(IntPtr item, in Guid iid, out IShellItem? result);
    [DllImport("shell32.dll")]
    static extern IntPtr ILCombine(IntPtr parent, IntPtr child);
    [DllImport("shell32.dll")]
    static extern uint ILGetSize(IntPtr item);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool ShellExecuteExW(ref ShellExecuteInfo info);
}
