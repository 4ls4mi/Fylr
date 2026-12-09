using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fylr;

// Program icons for the Task Manager tables. They are read from Windows on background threads and cached by file.
// Every row gets an icon: packaged apps use their tile logo, kernel processes and unreadable files a Windows stock icon.
internal static class TaskIcons
{
    internal const string SystemKey = "::system", ServiceKey = "::service";
    static readonly ConcurrentDictionary<string, ImageSource?> cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, List<Action<ImageSource?>>> waiting = new(StringComparer.OrdinalIgnoreCase);
    static readonly BlockingCollection<string> queue = new();
    static int workers;

    // The icon key for a process row.
    // The engine resolves it: the program, a packaged app's manifest logo, or "::system" for kernel processes.
    internal static string For(TaskProcess item) => item.IconPath ?? item.Path ?? SystemKey;

    public static void Get(string path, Action<ImageSource?> apply)
    {
        if (cache.TryGetValue(path, out var known)) { apply(known); return; }
        lock (waiting)
        {
            if (waiting.TryGetValue(path, out var list)) { list.Add(apply); return; }
            waiting[path] = [apply];
        }
        if (Interlocked.CompareExchange(ref workers, 1, 0) == 0)
            for (var index = 0; index < 2; index++)
            {
                // Shell icon extraction is only reliable on STA threads.
                var worker = new Thread(Work) { IsBackground = true, Name = "Fylr task icons", Priority = ThreadPriority.BelowNormal };
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
            }
        queue.Add(path);
    }

    static void Work()
    {
        foreach (var path in queue.GetConsumingEnumerable())
        {
            ImageSource? icon = null;
            try { icon = Load(path); }
            catch (Exception error) when (error is not OutOfMemoryException) { }
            icon ??= Stock(path == ServiceKey ? StockSettings : StockApplication);
            cache[path] = icon;
            List<Action<ImageSource?>> callbacks;
            lock (waiting) { callbacks = waiting[path]; waiting.Remove(path); }
            Application.Current?.Dispatcher.BeginInvoke(() => { foreach (var callback in callbacks) callback(icon); });
        }
    }

    static ImageSource? Load(string path)
    {
        if (path is SystemKey or ServiceKey) return null;
        if (!System.IO.File.Exists(path)) return null;
        var bitmap = IsImage(path) ? Picture(path) : Native.SystemIcon(path, 32);
        if (bitmap == null) return null;
        if (!bitmap.IsFrozen) bitmap.Freeze();
        return bitmap;
    }

    // ---- Packaged (Store and system) apps: the engine picks their logo file ----

    static bool IsImage(string path) => path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);

    static BitmapSource Picture(string file)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri(file);
        image.DecodePixelWidth = 32;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    // ---- Windows stock icons ----

    const uint StockApplication = 2, StockSettings = 106;
    static readonly ConcurrentDictionary<uint, ImageSource?> stock = new();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StockIconInfo
    {
        public uint Size;
        public IntPtr Icon;
        public int SystemIconIndex, IconIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHGetStockIconInfo(uint id, uint flags, ref StockIconInfo info);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    static ImageSource? Stock(uint id) => stock.GetOrAdd(id, key =>
    {
        const uint icon = 0x100;
        var info = new StockIconInfo { Size = (uint)Marshal.SizeOf<StockIconInfo>() };
        if (SHGetStockIconInfo(key, icon, ref info) != 0 || info.Icon == IntPtr.Zero) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is ArgumentException or ExternalException or InvalidOperationException) { return null; }
        finally { DestroyIcon(info.Icon); }
    });
}
