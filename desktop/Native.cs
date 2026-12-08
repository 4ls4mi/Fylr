using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Fylr;

static class Native
{
    [DllImport("user32")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] static extern bool SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionData data);
    [DllImport("user32")] static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr hwnd, out WindowRect rect);
    [DllImport("user32")] static extern IntPtr MonitorFromRect(ref WindowRect rect, uint flags);
    [DllImport("user32", ExactSpelling = true)] static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("dwmapi")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref FrameMargins margins);
    [DllImport("user32", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("shell32", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")]
    static extern uint ExtractIconEx(string file, int index, out IntPtr large, IntPtr small, uint count);
    [DllImport("shell32", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")]
    static extern uint ExtractIconCount(string file, int index, IntPtr large, IntPtr small, uint count);
    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHDefExtractIconW(string file, int index, uint flags, out IntPtr large, IntPtr small, uint size);
    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern IntPtr SHGetFileInfoW(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);
    [DllImport("shlwapi", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int AssocQueryStringW(uint flags, uint kind, string association, string? extra, IntPtr buffer, ref uint characters);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr handle);
    [DllImport("user32")] static extern uint GetDpiForSystem();

    // Windows' display scale (1.5 at 150%). File Explorer sizes its largest icons in physical pixels, so views need it.
    public static double SystemDpiScale
    {
        get
        {
            try { return Math.Max(1d, GetDpiForSystem() / 96d); }
            catch (EntryPointNotFoundException) { return 1d; }
        }
    }
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out ShellImage result);
    [DllImport("shell32.dll", ExactSpelling = true)] static extern int SHCreateItemFromIDList(IntPtr path, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out ShellImage result);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, IntPtr token, out IntPtr path);

    [StructLayout(LayoutKind.Sequential)] struct CompositionData { public int Attribute; public IntPtr Data; public int Size; }
    [StructLayout(LayoutKind.Sequential)] struct WindowPosition { public IntPtr Window, InsertAfter; public int X, Y, Width, Height; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] struct WindowRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public WindowRect Monitor, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] struct Accent { public int State, Flags; public uint Color; public int Animation; }
    [StructLayout(LayoutKind.Sequential)] struct FrameMargins { public int Left, Right, Top, Bottom; }
    [StructLayout(LayoutKind.Sequential)] readonly struct ImageSize(int width, int height) { public readonly int Width = width, Height = height; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ShellImage { [PreserveSig] int GetImage(ImageSize size, int flags, out IntPtr bitmap); }

    public static IntPtr FitMaximizedWindow(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int windowPositionChanging = 0x0046;
        const uint noSize = 0x0001, noMove = 0x0002, nearestMonitor = 0x0002;
        if (message != windowPositionChanging || lParam == IntPtr.Zero || !IsZoomed(hwnd)) return IntPtr.Zero;

        var position = Marshal.PtrToStructure<WindowPosition>(lParam);
        if ((position.Flags & (noMove | noSize)) == (noMove | noSize)) return IntPtr.Zero;
        if (!GetWindowRect(hwnd, out var current)) return IntPtr.Zero;

        var left = (position.Flags & noMove) == 0 ? position.X : current.Left;
        var top = (position.Flags & noMove) == 0 ? position.Y : current.Top;
        var width = (position.Flags & noSize) == 0 ? position.Width : current.Right - current.Left;
        var height = (position.Flags & noSize) == 0 ? position.Height : current.Bottom - current.Top;
        var proposed = new WindowRect { Left = left, Top = top, Right = left + width, Bottom = top + height };
        var monitor = MonitorFromRect(ref proposed, nearestMonitor);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfoW(monitor, ref info)) return IntPtr.Zero;

        // Use Windows' proposed pixel bounds to choose the monitor even during a move between displays.
        position.X = info.Work.Left;
        position.Y = info.Work.Top;
        position.Width = info.Work.Right - info.Work.Left;
        position.Height = info.Work.Bottom - info.Work.Top;
        position.Flags &= ~(noMove | noSize);
        Marshal.StructureToPtr(position, lParam, false);
        return IntPtr.Zero;
    }

    public static bool SetBackdrop(IntPtr hwnd, string style)
    {
        const int none = 1, mica = 2, desktopAcrylic = 3, micaAlt = 4;
        var dark = UsesLightBackdrop(style) ? 0 : 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        // Remove the legacy accent before enabling a system backdrop on this HWND.
        SetAccent(hwnd, 0, 0);
        var backdrop = style switch
        {
            "Mica" or "Mica light" or "Mica dark" => mica,
            "Mica Alt" or "Mica Alt light" or "Mica Alt dark" => micaAlt,
            "Midnight Glass" or "Ocean Glass" or "Copper Glass" or "Acrylic" or "Acrylic light" or "Acrylic dark" or "Frosted" or "Translucent" or "Blur" or "Glass" => desktopAcrylic,
            _ => none
        };
        var glass = backdrop != none && SetGlassFrame(hwnd, true);
        if (glass && SetSystemBackdrop(hwnd, backdrop)) return true;
        SetSystemBackdrop(hwnd, none);
        // Older Windows builds lack the system backdrop attribute.
        if (glass && backdrop == desktopAcrylic && SetAccent(hwnd, 4,
            ThemeColors.TintAbgr(dark == 0 ? 0x703F3A52u : 0x632D1A22u))) return true;
        SetGlassFrame(hwnd, false);
        return false;
    }

    const string PersonalizationKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public static bool TransparencyEnabled => Registry.GetValue(PersonalizationKey, "EnableTransparency", 1) is not 0;

    public static bool UsesLightBackdrop(string style) => style.EndsWith(" light", StringComparison.Ordinal) ||
        ((style is "Mica" or "Mica Alt" or "Acrylic" or "Frosted" or "Translucent" or "Blur" or "Glass") &&
            Registry.GetValue(PersonalizationKey, "AppsUseLightTheme", 0) is 1);

    public static bool SetPopupAcrylic(IntPtr hwnd, string style)
    {
        const int extendedStyle = -20, layered = 0x00080000;
        var dark = UsesLightBackdrop(style) ? 0 : 1;
        var round = 2;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));

        if ((GetWindowLong(hwnd, extendedStyle) & layered) == 0)
        {
            SetAccent(hwnd, 0, 0);
            if (SetGlassFrame(hwnd, true) && SetSystemBackdrop(hwnd, 3)) return true;
            SetSystemBackdrop(hwnd, 1);
        }

        var tint = style == "Frosted" ? 0xA34D6C7Eu : dark == 0 ? 0xA34D3B55u : 0x922B1A23u;
        return SetAccent(hwnd, 4, ThemeColors.TintAbgr(tint));
    }

    static bool SetSystemBackdrop(IntPtr hwnd, int backdrop) =>
        DwmSetWindowAttribute(hwnd, 38, ref backdrop, sizeof(int)) == 0;

    static bool SetGlassFrame(IntPtr hwnd, bool extend)
    {
        var margins = new FrameMargins { Left = extend ? -1 : 0 };
        return DwmExtendFrameIntoClientArea(hwnd, ref margins) == 0;
    }

    static bool SetAccent(IntPtr hwnd, int state, uint tint)
    {
        var accent = new Accent { State = state, Color = tint };
        var size = Marshal.SizeOf<Accent>();
        var address = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, address, false);
            var data = new CompositionData { Attribute = 19, Data = address, Size = size };
            return SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally { Marshal.FreeHGlobal(address); }
    }

    public static string? KnownFolder(string id)
    {
        var folder = new Guid(id);
        if (SHGetKnownFolderPath(ref folder, 0, IntPtr.Zero, out var path) != 0) return null;
        try { return Marshal.PtrToStringUni(path); }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    public static BitmapSource? ExtractIcon(string file, int index)
    {
        // Shell resource extraction requests the largest frame for the file rather than the default 32px icon.
        if (SHDefExtractIconW(file, index, 0, out var handle, IntPtr.Zero, 256) != 0 || handle == IntPtr.Zero)
        {
            if (handle != IntPtr.Zero) DestroyIcon(handle);
            ExtractIconEx(file, index, out handle, IntPtr.Zero, 1);
        }
        return TakeShellIcon(handle);
    }

    internal static int IconResourceCount(string file)
    {
        var count = ExtractIconCount(file, -1, IntPtr.Zero, IntPtr.Zero, 0);
        return count == uint.MaxValue ? 0 : (int)Math.Min(count, 8192u);
    }

    static BitmapSource? TakeShellIcon(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is ArgumentException or ExternalException or InvalidOperationException) { return null; }
        finally { DestroyIcon(handle); }
    }

    const int ShellMayReturnLargerImage = 0x01, ShellIconOnly = 0x04, ShellThumbnailOnly = 0x08;
    const uint ShellUseFileAttributes = 0x0010, ShellSystemIconIndex = 0x4000, FileAttributeNormal = 0x0080, FileAttributeDirectory = 0x0010;
    static readonly uint shellFileInfoSize = (uint)Marshal.SizeOf<ShellFileInfo>();
    static readonly Lazy<int?> genericFolderIconIndex = new(() => FileIconIndex("Folder", ShellUseFileAttributes, FileAttributeDirectory));
    static readonly Lazy<int?> genericFileIconIndex = new(() => FileIconIndex("File", ShellUseFileAttributes));
    static readonly Lazy<int?> genericExecutableIconIndex = new(() => FileIconIndex("File.exe", ShellUseFileAttributes));

    public static BitmapSource? Thumbnail(string path, int width) => ShellBitmap(path, width, ShellMayReturnLargerImage | ShellThumbnailOnly);

    public static BitmapSource? SystemIcon(string path, int width)
    {
        var bitmap = ShellBitmap(path, width, ShellMayReturnLargerImage | ShellIconOnly);
        if (bitmap != null && (bitmap.Format == System.Windows.Media.PixelFormats.Pbgra32 ||
            bitmap.Format == System.Windows.Media.PixelFormats.Bgra32)) return bitmap;
        // HICON keeps legacy transparency masks if the shell bitmap has no alpha channel.
        const uint shellIcon = 0x0100;
        return SHGetFileInfoW(path, 0, out var info, shellFileInfoSize, shellIcon) != IntPtr.Zero
            ? TakeShellIcon(info.Icon) ?? bitmap : bitmap;
    }

    public static BitmapSource? CustomFolderIcon(string path)
    {
        var index = FileIconIndex(path, 0);
        return index.HasValue && genericFolderIconIndex.Value is int stock && index.Value != stock
            ? SystemIcon(path, 256) : null;
    }

    public static BitmapSource? StockFolderIcon() =>
        SHGetFileInfoW("Folder", FileAttributeDirectory, out var info, shellFileInfoSize, ShellUseFileAttributes | 0x0100) != IntPtr.Zero
            ? TakeShellIcon(info.Icon) : null;

    public static BitmapSource? ProgramIcon(string path, int index)
    {
        IntPtr icon = IntPtr.Zero;
        try
        {
            if (ExtractIconEx(path, index, out icon, IntPtr.Zero, 1) == 0 || icon == IntPtr.Zero) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(48, 48));
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is ArgumentException or ExternalException or InvalidOperationException) { return null; }
        finally { if (icon != IntPtr.Zero) DestroyIcon(icon); }
    }

    // Image-list indices are not an association: the first Shell lookup can fail, and a
    // type may initially get a different cache slot for the same blank document graphic.
    // Resolve the actual association before allowing the shell image to replace the tile.
    static readonly Dictionary<string, bool> iconAssociations = new(StringComparer.OrdinalIgnoreCase);
    static long refreshIconAssociations;

    public static string? AssociatedProgramId(string extension)
    {
        const uint ignoreUnknown = 0x0400, programId = 20;
        uint length = 0;
        if (AssocQueryStringW(ignoreUnknown, programId, extension, null, IntPtr.Zero, ref length) < 0 || length is < 2 or > 1024)
            return null;
        var buffer = Marshal.AllocHGlobal(checked((int)length * sizeof(char)));
        try
        {
            return AssocQueryStringW(ignoreUnknown, programId, extension, null, buffer, ref length) == 0
                ? Marshal.PtrToStringUni(buffer) : null;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    static bool HasIconAssociation(string extension)
    {
        if (extension.Length == 0) return false;
        lock (iconAssociations)
        {
            if (Environment.TickCount64 >= refreshIconAssociations)
            {
                iconAssociations.Clear();
                refreshIconAssociations = Environment.TickCount64 + 60_000;
            }
            if (iconAssociations.TryGetValue(extension, out var known)) return known;
        }

        // IGNOREUNKNOWN prevents the Shell's synthetic "Unknown" ProgID from looking
        // like a registered type. Per-user choices, extension-only icon resources and
        // icon handlers still count. A size query returns S_FALSE and a nonempty length.
        const uint ignoreUnknown = 0x0400, progId = 20, defaultIcon = 15, shellExtension = 16;
        bool HasValue(uint kind, string? extra = null)
        {
            uint length = 0;
            return AssocQueryStringW(ignoreUnknown, kind, extension, extra, IntPtr.Zero, ref length) >= 0 && length > 1;
        }
        var associated = HasValue(progId) || HasValue(defaultIcon) ||
            HasValue(shellExtension, "{000214FA-0000-0000-C000-000000000046}"); // IExtractIconW
        lock (iconAssociations)
        {
            if (iconAssociations.Count < 256) iconAssociations[extension] = associated;
        }
        return associated;
    }

    public static bool HasGenericFileIcon(string path)
    {
        var extension = Path.GetExtension(path);
        if (!HasIconAssociation(extension)) return true;
        var actual = FileIconIndex(path, 0);
        // If the index lookup is unavailable, permit the registered provider to supply its logo.
        return actual.HasValue && (actual == genericFileIconIndex.Value ||
            (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && actual == genericExecutableIconIndex.Value));
    }

    static int? FileIconIndex(string path, uint flags, uint attributes = FileAttributeNormal) =>
        SHGetFileInfoW(path, attributes, out var info, shellFileInfoSize, flags | ShellSystemIconIndex) != IntPtr.Zero
            ? info.IconIndex : null;

    static BitmapSource? ShellBitmap(string path, int width, int flags)
    {
        var iid = typeof(ShellImage).GUID;
        try
        {
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory) != 0 || factory == null) return null;
            return TakeShellBitmap(factory, width, flags);
        }
        catch (COMException) { return null; }
    }

    internal static BitmapSource? NamespaceIcon(byte[] id, int width)
    {
        var path = WindowsNamespaceItems.AllocateIdList(id);
        if (path == IntPtr.Zero) return null;
        try
        {
            var iid = typeof(ShellImage).GUID;
            return SHCreateItemFromIDList(path, in iid, out var factory) == 0 && factory != null
                ? TakeShellBitmap(factory, width, ShellMayReturnLargerImage | ShellIconOnly) : null;
        }
        catch (COMException) { return null; }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    static BitmapSource? TakeShellBitmap(ShellImage factory, int width, int flags)
    {
        try
        {
            if (factory.GetImage(new ImageSize(width, width), flags, out var handle) != 0 || handle == IntPtr.Zero) return null;
            try
            {
                var image = Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally { DeleteObject(handle); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }
}
