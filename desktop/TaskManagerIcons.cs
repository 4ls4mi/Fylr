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
    internal static string For(TaskProcess item) => item.Path ?? SystemKey;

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
        var bitmap = PackageLogo(path) ?? Native.SystemIcon(path, 32);
        if (bitmap == null) return null;
        if (!bitmap.IsFrozen) bitmap.Freeze();
        return bitmap;
    }

    // ---- Packaged (Store and system) apps: the logo from the package manifest ----

    static BitmapSource? PackageLogo(string path)
    {
        var marker = path.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) is var apps and >= 0 ? apps + 13 :
            path.IndexOf(@"\SystemApps\", StringComparison.OrdinalIgnoreCase) is var system and >= 0 ? system + 12 : -1;
        if (marker < 0) return null;
        var end = path.IndexOf('\\', marker);
        if (end < 0) return null;
        var root = path[..end];
        var manifest = System.IO.Path.Combine(root, "AppxManifest.xml");
        if (!System.IO.File.Exists(manifest)) return null;
        var document = System.Xml.Linq.XDocument.Load(manifest);
        var relative = path[(end + 1)..];
        var applications = document.Descendants().Where(element => element.Name.LocalName == "Application").ToList();
        var application = applications.FirstOrDefault(element => string.Equals((string?)element.Attribute("Executable"), relative, StringComparison.OrdinalIgnoreCase))
            ?? applications.FirstOrDefault();
        var visual = application?.Descendants().FirstOrDefault(element => element.Name.LocalName == "VisualElements");
        var logo = (string?)visual?.Attribute("Square44x44Logo") ?? (string?)visual?.Attribute("Square150x150Logo") ??
            document.Descendants().FirstOrDefault(element => element.Name.LocalName == "Logo")?.Value;
        if (logo is not { Length: > 0 }) return null;
        var file = LogoAsset(System.IO.Path.Combine(root, logo));
        if (file == null) return null;
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri(file);
        image.DecodePixelWidth = 32;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    // Manifests name "Assets\\Logo.png"; the files are scale or target-size variants such as Logo.targetsize-32_altform-unplated.png.
    static string? LogoAsset(string logo)
    {
        if (System.IO.File.Exists(logo)) return logo;
        var folder = System.IO.Path.GetDirectoryName(logo);
        if (folder == null || !System.IO.Directory.Exists(folder)) return null;
        var stem = System.IO.Path.GetFileNameWithoutExtension(logo) + ".";
        var candidates = System.IO.Directory.EnumerateFiles(folder, stem + "*" + System.IO.Path.GetExtension(logo))
            .Where(file => !file.Contains("contrast-", StringComparison.OrdinalIgnoreCase) &&
                !file.Contains("altform-lightunplated", StringComparison.OrdinalIgnoreCase)).ToList();
        int Rank(string file)
        {
            var name = System.IO.Path.GetFileName(file).ToLowerInvariant();
            var score = name.Contains("altform-unplated") ? 0 : 1000;
            var size = System.Text.RegularExpressions.Regex.Match(name, @"targetsize-(\d+)");
            if (size.Success) return score + Math.Abs(int.Parse(size.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) - 32);
            var scale = System.Text.RegularExpressions.Regex.Match(name, @"scale-(\d+)");
            return score + 500 + (scale.Success ? Math.Abs(int.Parse(scale.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) - 200) : 300);
        }
        return candidates.OrderBy(Rank).FirstOrDefault();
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
