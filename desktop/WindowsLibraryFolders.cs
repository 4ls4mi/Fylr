using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;

namespace Fylr;

static partial class WindowsNamespaceItems
{
    static WindowsNamespaceResult ReadLibraryDefinition(string path, WindowsNamespaceResult existing)
    {
        var local = ReadLocalLibraryFolders(path);
        if (local.Count != 0) return new(local, Path.GetDirectoryName(path), 0);
        var loaded = ReadLibraryFolders(path);
        return loaded.Success || !existing.Success ? loaded : existing;
    }

    static List<WindowsNamespaceItem> ReadLocalLibraryFolders(string path)
    {
        var folders = new List<WindowsNamespaceItem>();
        try
        {
            using var reader = XmlReader.Create(path, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024
            });
            var root = XDocument.Load(reader).Root;
            if (root == null || root.Name.LocalName != "libraryDescription" ||
                root.Name.NamespaceName is not ("http://schemas.microsoft.com/windows/2009/library" or
                    "https://schemas.microsoft.com/windows/2009/library")) return folders;
            var ns = root.Name.Namespace;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var url in root.Elements(ns + "searchConnectorDescriptionList").Elements(ns + "searchConnectorDescription")
                         .Elements(ns + "simpleLocation").Elements(ns + "url"))
            {
                var folder = LocalLibraryPath(url.Value.Trim());
                if (folder == null || !seen.Add(folder)) continue;
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
                var itemId = typeof(IShellItem).GUID;
                byte[] id = [];
                if (SHCreateItemFromParsingName(folder, IntPtr.Zero, in itemId, out var item) >= 0 && item != null)
                {
                    try { id = CopyLibraryId(item); }
                    finally { Marshal.ReleaseComObject(item); }
                }
                folders.Add(new(name.Length == 0 ? folder : name, folder, true, folder, id));
            }
        }
        catch (Exception error) when (error is XmlException or IOException or UnauthorizedAccessException or ArgumentException) { }
        return folders;
    }

    static string? LocalLibraryPath(string source)
    {
        const string knownFolder = "knownfolder:";
        string? path = null;
        if (source.StartsWith(knownFolder, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParse(source.AsSpan(knownFolder.Length), out var folder))
        {
            var result = ReadKnownLibraryFolder(in folder, 0, IntPtr.Zero, out var value);
            try { if (result >= 0) path = Marshal.PtrToStringUni(value); }
            finally { Marshal.FreeCoTaskMem(value); }
        }
        else if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.IsFile && !uri.IsUnc)
            path = uri.LocalPath;
        if (path == null || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            return null;
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        return root != null && new DriveInfo(root).DriveType != DriveType.Network && Directory.Exists(full) ? full : null;
    }

    // A .library-ms file with a third-party default may no longer bind as a shell folder.
    static WindowsNamespaceResult ReadLibraryFolders(string path)
    {
        var parent = Path.GetDirectoryName(path);
        var itemId = typeof(IShellItem).GUID;
        var result = SHCreateItemFromParsingName(path, IntPtr.Zero, in itemId, out var item);
        if (result < 0 || item == null) return new([], parent, FailureCode(result));
        IShellLibrary? library = null;
        IShellItemArray? folders = null;
        try
        {
            library = (IShellLibrary)new ShellLibrary();
            result = library.LoadLibraryFromItem(item, 0); // STGM_READ
            if (result < 0) return new([], parent, result);
            var arrayId = typeof(IShellItemArray).GUID;
            result = library.GetFolders(1, in arrayId, out folders); // LFF_FORCEFILESYSTEM
            if (result < 0 || folders == null) return new([], parent, FailureCode(result));
            result = folders.GetCount(out var count);
            if (result < 0) return new([], parent, result);
            var items = new List<WindowsNamespaceItem>();
            for (uint index = 0; index < count; index++)
            {
                if (folders.GetItemAt(index, out var folder) < 0 || folder == null) continue;
                try
                {
                    var file = NameOf(folder, FileSystemName);
                    if (string.IsNullOrWhiteSpace(file)) continue;
                    var name = NameOf(folder, NormalDisplay);
                    items.Add(new(string.IsNullOrWhiteSpace(name) ? file : name, file, IsFolder: true, file, CopyLibraryId(folder)));
                }
                finally { Marshal.ReleaseComObject(folder); }
            }
            return new(items, parent, 0);
        }
        finally
        {
            if (folders != null) Marshal.ReleaseComObject(folders);
            if (library != null) Marshal.ReleaseComObject(library);
            Marshal.ReleaseComObject(item);
        }
    }

    static byte[] CopyLibraryId(IShellItem folder)
    {
        var status = SHGetIDListFromObject(folder, out var id);
        try
        {
            if (status < 0 || id == IntPtr.Zero) return [];
            var size = ILGetSize(id);
            if (size is < 2 or > MaximumIdListSize) return [];
            var bytes = new byte[size];
            Marshal.Copy(id, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { Marshal.FreeCoTaskMem(id); }
    }

    [ComImport, Guid("d9b3211d-e57f-4426-aaef-30a806add397")]
    class ShellLibrary;

    [ComImport, Guid("11a66efa-382e-451a-9234-1e0e12ef3085"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLibrary
    {
        [PreserveSig] int LoadLibraryFromItem(IShellItem library, uint mode);
        void LoadLibraryFromKnownFolder();
        void AddFolder();
        void RemoveFolder();
        [PreserveSig] int GetFolders(uint filter, in Guid iid, out IShellItemArray? items);
    }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemArray
    {
        void BindToHandler();
        void GetPropertyStore();
        void GetPropertyDescriptionList();
        void GetAttributes();
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetItemAt(uint index, out IShellItem? item);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHCreateItemFromParsingName(string parsingName, IntPtr bind, in Guid iid, out IShellItem? item);

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object item, out IntPtr list);

    [DllImport("shell32.dll", EntryPoint = "SHGetKnownFolderPath", ExactSpelling = true)]
    static extern int ReadKnownLibraryFolder(in Guid folder, uint flags, IntPtr user, out IntPtr path);
}
