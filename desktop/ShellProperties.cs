using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Fylr;

// Windows property system (the same values File Explorer shows in Details): Dimensions, Duration, Bit rate, Authors,
// Title, Camera model, Date taken and so on, read through the item's property store and formatted by Windows.
// Also cloud-file state for OneDrive and other sync providers.
static class ShellProperties
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey
    {
        public Guid Format;
        public uint Id;
        public PropertyKey(string format, uint id) { Format = new Guid(format); Id = id; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropVariant
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public IntPtr Value, Extra;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bindContext, int flags, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);
    [DllImport("propsys.dll", CharSet = CharSet.Unicode)]
    static extern int PSFormatForDisplayAlloc(ref PropertyKey key, ref PropVariant value, int flags, out IntPtr text);
    [DllImport("propsys.dll")] static extern int PropVariantToDouble(ref PropVariant value, out double result);
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant value);

    const int BestEffort = 0x40, OpenSlowItem = 0x10;
    const ushort Empty = 0, Null = 1, FileTime = 64, WideString = 31, Bstr = 8, StringVector = 0x101F;

    // Display text and a value to sort by (a number, a date or the text). Empty when the item has no such property.
    internal static (string Display, IComparable? Sort) Read(string path, PropertyKey key)
    {
        IPropertyStore? store = null;
        var value = new PropVariant();
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, BestEffort | OpenSlowItem, ref iid, out store) < 0 || store == null)
                return ("", null);
            if (store.GetValue(ref key, out value) < 0 || value.Type is Empty or Null) return ("", null);
            var display = PSFormatForDisplayAlloc(ref key, ref value, 0, out var text) >= 0 && text != IntPtr.Zero
                ? TakeString(text) : "";
            IComparable? sort = value.Type switch
            {
                FileTime => DateTime.FromFileTime(((long)(ulong)value.Value.ToInt64())),
                WideString or Bstr or StringVector => display,
                _ => PropVariantToDouble(ref value, out var number) >= 0 ? number : display
            };
            return (display.Replace("‎", "").Replace("‏", ""), sort);
        }
        catch (Exception error) when (error is COMException or InvalidCastException or ArgumentException or IOException) { return ("", null); }
        finally
        {
            PropVariantClear(ref value);
            if (store != null) Marshal.ReleaseComObject(store);
        }
    }

    static string TakeString(IntPtr text)
    {
        try { return Marshal.PtrToStringUni(text) ?? ""; }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    // Cloud files (OneDrive and other providers built on the Windows cloud files API).
    internal enum CloudState { None, OnlineOnly, Available, AlwaysAvailable }
    const int Pinned = 0x00080000, Unpinned = 0x00100000, RecallOnDataAccess = 0x00400000, RecallOnOpen = 0x00040000, Offline = 0x1000;

    [DllImport("cldapi.dll", CharSet = CharSet.Unicode)]
    static extern int CfGetSyncRootInfoByPath(string path, int infoClass, byte[] buffer, int length, out int returned);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetFileAttributesW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool SetFileAttributesW(string path, int attributes);

    internal static bool InSyncRoot(string path)
    {
        try
        {
            var buffer = new byte[64];
            var result = CfGetSyncRootInfoByPath(path, 0, buffer, buffer.Length, out _);
            return result >= 0 || result == unchecked((int)0x800700EA); // S_OK, or more data than the buffer holds
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    internal static CloudState StateOf(string path)
    {
        var attributes = GetFileAttributesW(path);
        if (attributes == -1) return CloudState.None;
        if ((attributes & Pinned) != 0) return CloudState.AlwaysAvailable;
        if ((attributes & (RecallOnDataAccess | RecallOnOpen | Offline)) != 0 || (attributes & Unpinned) != 0) return CloudState.OnlineOnly;
        return CloudState.Available;
    }

    // "Always keep on this device" pins the item; "Free up space" unpins it. The sync provider downloads or
    // dehydrates the files in response, exactly as with Explorer's commands.
    internal static bool SetPinned(string path, bool keep)
    {
        var attributes = GetFileAttributesW(path);
        if (attributes == -1) return false;
        attributes = keep ? (attributes | Pinned) & ~Unpinned : (attributes | Unpinned) & ~Pinned;
        return SetFileAttributesW(path, attributes & ~0x10); // the directory bit is not settable
    }
}
