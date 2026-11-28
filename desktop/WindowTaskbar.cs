using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    static readonly Guid WindowPropertyStoreId = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    static readonly Guid AppUserModelProperties = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    static readonly WindowPropertyKey WindowAppIdKey = new(AppUserModelProperties, 5);
    static readonly WindowPropertyKey WindowPreventPinningKey = new(AppUserModelProperties, 9);
    static readonly string[] FolderTaskbarColors =
    [
        "#FF8383", "#F9B25B", "#E6D765", "#B5DF78", "#68D880", "#62D6AB", "#60D0CD",
        "#65C8EF", "#83ACFF", "#A09BFF", "#C091F4", "#EB9CFF", "#FE9ACF", "#F69AA9"
    ];
    const int DestroyingWindow = 0x0002;
    const ushort VariantBoolean = 11, VariantUnicodeString = 31;

    readonly string windowTaskbarAppId = $"Fylr.FileManager.Window.{Guid.NewGuid():N}";
    IWindowPropertyStore? windowTaskbarStore;
    HwndSourceHook? windowTaskbarHook;
    string? windowTaskbarArtwork;
    string? windowTaskbarArtworkLocation;
    Color windowTaskbarArtworkAccent;
    bool windowTaskbarArtworkHighContrast;
    bool windowTaskbarArtworkVivid;

    void InitializeWindowTaskbarIdentity()
    {
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (HwndSource.FromHwnd(handle) is not { } source ||
                SHGetPropertyStoreForWindow(handle, in WindowPropertyStoreId, out var store) < 0 || store == null) return;

            windowTaskbarStore = store;
            // HwndSource keeps only a weak reference to this delegate.
            windowTaskbarHook = WindowTaskbarMessage;
            source.AddHook(windowTaskbarHook);
            // A temporary identity separates windows; only the installed Start shortcut is a stable pin.
            var preventPinning = new WindowPropertyVariant { Type = VariantBoolean, Boolean = -1 };
            _ = store.SetValue(in WindowPreventPinningKey, in preventPinning);
            var id = new WindowPropertyVariant { Type = VariantUnicodeString, String = Marshal.StringToCoTaskMemUni(windowTaskbarAppId) };
            try
            {
                if (store.SetValue(in WindowAppIdKey, in id) < 0) ClearWindowTaskbarIdentity();
            }
            finally { Marshal.FreeCoTaskMem(id.String); }
        };
        Closed += (_, _) =>
        {
            ClearWindowTaskbarIdentity();
            windowTaskbarHook = null;
        };
    }

    IntPtr WindowTaskbarMessage(IntPtr handle, int message, IntPtr first, IntPtr second, ref bool handled)
    {
        if (message == DestroyingWindow) ClearWindowTaskbarIdentity();
        return IntPtr.Zero;
    }

    void ClearWindowTaskbarIdentity()
    {
        if (windowTaskbarStore is not { } store) return;
        windowTaskbarStore = null;
        try
        {
            // SHGetPropertyStoreForWindow requires removal with VT_EMPTY before destruction finishes.
            var empty = new WindowPropertyVariant();
            _ = store.SetValue(in WindowAppIdKey, in empty);
            _ = store.SetValue(in WindowPreventPinningKey, in empty);
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    void UpdateWindowTaskbarLocation()
    {
        var location = Location;
        Title = location == Home ? "Fylr" : $"{LabelFor(location)} · Fylr";
        var artwork = TaskbarArtworkFor(location);
        var target = (artwork is "folder" or "drive") && Path.IsPathFullyQualified(location)
            ? Path.TrimEndingDirectorySeparator(location) : null;
        var accent = ((SolidColorBrush)Violet).Color;
        var highContrast = SystemParameters.HighContrast;
        var vivid = ThemeColors.Vivid;
        if (artwork == windowTaskbarArtwork && accent == windowTaskbarArtworkAccent && highContrast == windowTaskbarArtworkHighContrast &&
            vivid == windowTaskbarArtworkVivid && string.Equals(target, windowTaskbarArtworkLocation, StringComparison.OrdinalIgnoreCase)) return;
        windowTaskbarArtwork = artwork;
        windowTaskbarArtworkLocation = target;
        windowTaskbarArtworkAccent = accent;
        windowTaskbarArtworkHighContrast = highContrast;
        windowTaskbarArtworkVivid = vivid;
        var tint = target is { } path && !highContrast ? FolderTaskbarTint(path, accent, vivid) : accent;
        Icon = artwork switch
        {
            "home" => browserIcon,
            "folder" or "drive" or "zip" => CreateTaskbarLocationArtwork(artwork, tint, highContrast),
            _ when artwork.StartsWith("category:", StringComparison.Ordinal) &&
                int.TryParse(artwork.AsSpan("category:".Length), out var category) => ControlPanelCategoryArtwork.Create(category),
            _ => ControlPanelIcons.Create(artwork)
        };
    }

    static string TaskbarArtworkFor(string location)
    {
        if (ControlPanelAppletAt(location) is { } applet) return applet.Canonical;
        if (OpenedArchive(location) != null) return "zip";
        if (Path.IsPathFullyQualified(location))
            return string.Equals(Path.GetPathRoot(location), location, StringComparison.OrdinalIgnoreCase) ? "drive" : "folder";
        if (WindowsLocationPath(location) is { } windowsLocation)
        {
            if (ControlPanelView.Handles(windowsLocation))
            {
                if (ControlPanelView.CategoryLabel(windowsLocation) != null &&
                    int.TryParse(windowsLocation.AsSpan(windowsLocation.LastIndexOf('\\') + 1), out var category))
                    return "category:" + (category switch { 4 => 2, 10 => 5, 11 => 0, _ => category });
                return "Microsoft.ControlPanel";
            }
            if (windowsLocation.Equals("shell:PrintersFolder", StringComparison.OrdinalIgnoreCase)) return "Microsoft.DevicesAndPrinters";
            if (windowsLocation.Equals("shell:NetworkPlacesFolder", StringComparison.OrdinalIgnoreCase)) return "Microsoft.NetworkAndSharingCenter";
            if (windowsLocation.Equals("shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase)) return "Fylr.RecycleBin";
            return "folder";
        }
        return location switch
        {
            Settings => "Microsoft.ControlPanel",
            Network => "Microsoft.NetworkAndSharingCenter",
            Search => "Microsoft.IndexingOptions",
            _ => "home"
        };
    }

    static Color FolderTaskbarTint(string path, Color accent, bool vivid)
    {
        // Derive the same color each time the same Windows folder path is opened.
        uint colorIndex = 2166136261;
        foreach (var character in path)
            colorIndex = unchecked((colorIndex ^ char.ToUpperInvariant(character)) * 16777619);
        var palette = ThemeColors.Parse(FolderTaskbarColors[(int)(colorIndex % (uint)FolderTaskbarColors.Length)]);
        var shade = Blend(palette, Colors.White, ((colorIndex >> 8) & 15) / 90.0, 255);
        return Blend(accent, shade, vivid ? .9 : .36, 255);
    }

    static DrawingImage CreateTaskbarLocationArtwork(string artwork, Color accent, bool highContrast)
    {
        Brush face = highContrast ? SystemColors.WindowTextBrush : new SolidColorBrush(Blend(accent, Colors.White, .39, 255));
        Brush shade = highContrast ? SystemColors.WindowBrush : new SolidColorBrush(Blend(accent, Color.FromRgb(32, 24, 58), .42, 255));
        Brush background = highContrast ? SystemColors.WindowBrush : new SolidColorBrush(Blend(accent, Color.FromRgb(28, 25, 47), .77, 255));
        Brush rim = highContrast ? SystemColors.WindowTextBrush : new SolidColorBrush(Blend(accent, Colors.White, .14, 255));
        var image = new DrawingGroup();
        image.Children.Add(new GeometryDrawing(background, new Pen(rim, 1), new RectangleGeometry(new Rect(.7, .7, 30.6, 30.6), 8, 8)));
        var stroke = new Pen(rim, 1.35) { LineJoin = PenLineJoin.Round };
        switch (artwork)
        {
            case "folder":
            {
                var folder = new DrawingGroup { Transform = new MatrixTransform(.31, 0, 0, .31, 3.5, 6.7) };
                folder.Children.Add(new GeometryDrawing(shade, new Pen(rim, 3), FolderBack));
                folder.Children.Add(new GeometryDrawing(face, new Pen(rim, 2.6), FolderFront));
                image.Children.Add(folder);
                break;
            }
            case "drive":
                image.Children.Add(new GeometryDrawing(shade, stroke, ArtworkGeometry("M 10,8 H 22 L 27,17 V 24 H 5 V 17 Z")));
                image.Children.Add(new GeometryDrawing(face, stroke, ArtworkGeometry("M 5,17 H 27 V 24 H 5 Z")));
                image.Children.Add(new GeometryDrawing(shade, null, new EllipseGeometry(new Point(23, 20.5), 1.2, 1.2)));
                break;
            case "zip":
                image.Children.Add(new GeometryDrawing(shade, stroke, ArtworkGeometry("M 8,5.5 H 19 L 24,10.5 V 26.5 H 8 Z M 19,5.5 V 10.5 H 24")));
                image.Children.Add(new GeometryDrawing(face, null, ArtworkGeometry("M 12,8 H 15 V 10 H 12 Z M 15,10 H 18 V 12 H 15 Z M 12,12 H 15 V 14 H 12 Z M 15,14 H 18 V 16 H 15 Z M 12,17 H 18 V 23 H 12 Z")));
                image.Children.Add(new GeometryDrawing(shade, null, new RectangleGeometry(new Rect(14, 19, 2, 2))));
                break;
        }
        var icon = new DrawingImage(image);
        if (icon.CanFreeze) icon.Freeze();
        return icon;
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct WindowPropertyKey(Guid format, uint property)
    {
        public readonly Guid Format = format;
        public readonly uint Property = property;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct VariantArray
    {
        public uint Count;
        public IntPtr Pointer;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct WindowPropertyVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public short Boolean;
        [FieldOffset(8)] public IntPtr String;
        // The native variant union also holds counted pointers, fixing its size on x86 and x64.
        [FieldOffset(8)] public VariantArray Array;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWindowPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out WindowPropertyKey property);
        [PreserveSig] int GetValue(in WindowPropertyKey property, out WindowPropertyVariant value);
        [PreserveSig] int SetValue(in WindowPropertyKey property, in WindowPropertyVariant value);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern int SHGetPropertyStoreForWindow(IntPtr window, in Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IWindowPropertyStore? store);
}
