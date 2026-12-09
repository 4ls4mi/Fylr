using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Fylr;

sealed class ShellMenu : IDisposable
{
    const uint FirstCommand = 1;
    const uint ExtendedVerbs = 0x0100;
    readonly IntPtr owner;
    readonly Context context;
    IntPtr popup;

    public sealed record Action(string Label, uint Command, IReadOnlyList<Action> Children);
    public IReadOnlyList<Action> Actions { get; }

    ShellMenu(IntPtr owner, Context context, IntPtr popup)
    {
        this.owner = owner;
        this.context = context;
        this.popup = popup;
        Actions = ReadActions(popup, 0);
    }

    public static ShellMenu? Open(IntPtr owner, string path, bool extended = false)
    {
        if (SHParseDisplayName(path, IntPtr.Zero, out var absolute, 0, out _) < 0) return null;
        try { return Open(owner, absolute, extended); }
        finally { Marshal.FreeCoTaskMem(absolute); }
    }

    // Several file-system items from one folder, as one Windows menu (used for Share with a multiple selection).
    public static ShellMenu? OpenPaths(IntPtr owner, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return null;
        var absolute = new IntPtr[paths.Count];
        try
        {
            for (var index = 0; index < paths.Count; index++)
                if (SHParseDisplayName(paths[index], IntPtr.Zero, out absolute[index], 0, out _) < 0) return null;
            return Open(owner, absolute[0], selection: absolute);
        }
        finally
        {
            foreach (var id in absolute) if (id != IntPtr.Zero) Marshal.FreeCoTaskMem(id);
        }
    }

    public static ShellMenu? Open(IntPtr owner, byte[] item)
    {
        var absolute = WindowsNamespaceItems.AllocateIdList(item);
        if (absolute == IntPtr.Zero) return null;
        try { return Open(owner, absolute); }
        finally { Marshal.FreeCoTaskMem(absolute); }
    }

    public static ShellMenu? OpenSelection(IntPtr owner, IReadOnlyList<WindowsNamespaceItem> items)
    {
        if (items.Count == 0) return null;
        var absolute = new IntPtr[items.Count];
        try
        {
            for (var index = 0; index < items.Count; index++)
            {
                absolute[index] = WindowsNamespaceItems.AllocateIdList(items[index].IdList);
                if (absolute[index] == IntPtr.Zero) return null;
            }
            return Open(owner, absolute[0], selection: absolute);
        }
        finally
        {
            foreach (var id in absolute) Marshal.FreeCoTaskMem(id);
        }
    }

    static ShellMenu? Open(IntPtr owner, IntPtr absolute, bool extended = false, IntPtr[]? selection = null)
    {
        Folder? folder = null;
        Context? menu = null;
        IntPtr popup = IntPtr.Zero;
        try
        {
            var folderId = typeof(Folder).GUID;
            if (SHBindToParent(absolute, ref folderId, out folder, out var relative) < 0 || folder == null) return null;
            var menuId = typeof(Context).GUID;
            // The selected PIDLs come from one namespace listing, so they have the same parent.
            var children = selection == null ? new[] { relative } : Array.ConvertAll(selection, ILFindLastID);
            if (folder.GetUIObjectOf(owner, (uint)children.Length, children, ref menuId, IntPtr.Zero, out menu) < 0 || menu == null) return null;
            popup = CreatePopupMenu();
            if (popup == IntPtr.Zero || menu.QueryContextMenu(popup, 0, FirstCommand, 0x4000, extended ? ExtendedVerbs : 0) < 0) return null;
            var result = new ShellMenu(owner, menu, popup);
            menu = null;
            popup = IntPtr.Zero;
            return result;
        }
        catch (COMException) { return null; }
        finally
        {
            if (popup != IntPtr.Zero) DestroyMenu(popup);
            if (folder != null) Marshal.ReleaseComObject(folder);
            if (menu != null) Marshal.ReleaseComObject(menu);
        }
    }

    IReadOnlyList<Action> ReadActions(IntPtr handle, int depth)
    {
        var list = new List<Action>();
        if (depth > 4) return list;
        var count = Math.Min(GetMenuItemCount(handle), 100);
        for (uint i = 0; i < count; i++)
        {
            var text = new StringBuilder(260);
            if (GetMenuStringW(handle, i, text, text.Capacity, 0x0400) <= 0) continue;
            var label = text.ToString().Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&").Split('\t')[0].Trim();
            if (label.Length == 0) continue;
            var submenu = GetSubMenu(handle, (int)i);
            IReadOnlyList<Action> children = [];
            if (submenu != IntPtr.Zero)
            {
                if (GetMenuItemCount(submenu) <= 1 && context is Context2 lazy)
                    lazy.HandleMenuMsg(0x0117, submenu, new IntPtr(i));
                children = ReadActions(submenu, depth + 1);
            }
            var id = GetMenuItemID(handle, (int)i);
            if (id != uint.MaxValue && id >= FirstCommand || children.Count > 0) list.Add(new Action(label, id, children));
        }
        return list;
    }

    public bool Invoke(uint id, string path)
    {
        if (popup == IntPtr.Zero || id < FirstCommand || id == uint.MaxValue) return false;
        var directory = Path.IsPathFullyQualified(path) ? Marshal.StringToHGlobalUni(Path.GetDirectoryName(path) ?? path) : IntPtr.Zero;
        try
        {
            var offset = new IntPtr(id - FirstCommand);
            var invoke = new InvokeInfo
            {
                Size = (uint)Marshal.SizeOf<InvokeInfo>(), Mask = 0x4000, Owner = owner,
                Verb = offset, VerbW = offset, DirectoryW = directory, Show = 1
            };
            return context.InvokeCommand(ref invoke) >= 0;
        }
        catch (COMException) { return false; }
        finally { Marshal.FreeHGlobal(directory); }
    }

    public string CanonicalVerb(uint command)
    {
        if (command < FirstCommand || command == uint.MaxValue) return "";
        const uint unicodeVerb = 4;
        var verb = new StringBuilder(128);
        return context.GetCommandString(new UIntPtr(command - FirstCommand), unicodeVerb, IntPtr.Zero, verb, (uint)verb.Capacity) == 0
            ? verb.ToString() : "";
    }

    public void Dispose()
    {
        if (popup == IntPtr.Zero) return;
        DestroyMenu(popup);
        popup = IntPtr.Zero;
        Marshal.ReleaseComObject(context);
    }

    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHParseDisplayName(string path, IntPtr bind, out IntPtr pidl, uint attributes, out uint flags);
    [DllImport("shell32")]
    static extern int SHBindToParent(IntPtr pidl, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out Folder shellFolder, out IntPtr child);
    [DllImport("shell32", ExactSpelling = true)] static extern IntPtr ILFindLastID(IntPtr pidl);
    [DllImport("user32")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32")] static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32")] static extern uint GetMenuItemID(IntPtr menu, int position);
    [DllImport("user32")] static extern IntPtr GetSubMenu(IntPtr menu, int position);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetMenuStringW(IntPtr menu, uint position, StringBuilder value, int length, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    struct InvokeInfo
    {
        public uint Size, Mask;
        public IntPtr Owner, Verb, Parameters, Directory;
        public int Show;
        public uint Hotkey;
        public IntPtr Icon, Title, VerbW, ParametersW, DirectoryW, TitleW;
        public int X, Y;
    }

    [ComImport, Guid("000214e6-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Folder
    {
        void ParseDisplayName();
        void EnumObjects();
        void BindToObject();
        void BindToStorage();
        void CompareIDs();
        void CreateViewObject();
        void GetAttributesOf();
        [PreserveSig]
        int GetUIObjectOf(IntPtr owner, uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IntPtr[] pidls,
            ref Guid iid, IntPtr reserved, [MarshalAs(UnmanagedType.Interface)] out Context menu);
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Context
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint position, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeInfo command);
        [PreserveSig] int GetCommandString(UIntPtr command, uint flags, IntPtr reserved, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder verb, uint capacity);
    }

    [ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Context2
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint position, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeInfo command);
        void GetCommandString();
        [PreserveSig] int HandleMenuMsg(uint message, IntPtr w, IntPtr l);
    }
}
