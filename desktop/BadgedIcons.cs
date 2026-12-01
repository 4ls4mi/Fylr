using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;

namespace Fylr
{
    // Builds icons that keep a native Windows icon and add a small Fylr badge in the
    // bottom-right corner, so redirected Windows items stay recognizable while showing
    // that Fylr opens them. The installer's C# 5 compiler builds this file too: keep it
    // free of newer syntax and of WPF.
    internal static class BadgedIcons
    {
        static readonly int[] Sizes = new int[] { 16, 32, 48, 256 };
        const double BadgeScale = 0.48;

        // %LOCALAPPDATA%\Fylr\Icons, or "" when Windows has no local application data folder.
        internal static string IconFolder()
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return string.IsNullOrEmpty(local) ? "" : Path.Combine(Path.Combine(local, "Fylr"), "Icons");
        }

        // Writes IconFolder()\<name>.ico from the icon at baseLocation ("file,index", where a
        // negative index is a resource ID) with the launcher's icon as the badge. Returns the
        // .ico path, or null when either icon is unavailable or the file cannot be written.
        internal static string Create(string name, string baseLocation, string launcher)
        {
            try
            {
                var folder = IconFolder();
                string file;
                int index;
                if (folder.Length == 0 || !File.Exists(launcher) || !ParseLocation(baseLocation, true, out file, out index))
                    return null;
                var sizes = new List<int>();
                var images = new List<byte[]>();
                foreach (var size in Sizes)
                {
                    var png = Render(file, index, launcher, size);
                    if (png == null) return null;
                    sizes.Add(size);
                    images.Add(png);
                }
                Directory.CreateDirectory(folder);
                var target = Path.Combine(folder, name + ".ico");
                var pending = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(pending, BuildIcon(sizes, images));
                    if (File.Exists(target)) File.Replace(pending, target, null);
                    else File.Move(pending, target);
                }
                finally
                {
                    if (File.Exists(pending)) File.Delete(pending);
                }
                return target;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (SecurityException) { return null; }
            catch (ArgumentException) { return null; }
            catch (ExternalException) { return null; }
            catch (OutOfMemoryException) { return null; } // GDI+ reports invalid images this way.
        }

        // The DefaultIcon form of a Create result.
        internal static string RegistryLocation(string icon)
        {
            return "\"" + icon + "\",0";
        }

        // True when a DefaultIcon or shortcut icon location points into IconFolder().
        internal static bool IsBadged(object location)
        {
            var text = location as string;
            var folder = IconFolder();
            string file;
            int index;
            return !string.IsNullOrEmpty(text) && folder.Length != 0 && ParseLocation(text, false, out file, out index) &&
                file.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        internal static void Delete(string name)
        {
            var folder = IconFolder();
            if (folder.Length == 0) return;
            try { File.Delete(Path.Combine(folder, name + ".ico")); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
        }

        internal static bool ParseLocation(string location, bool mustExist, out string file, out int index)
        {
            file = "";
            index = 0;
            if (string.IsNullOrWhiteSpace(location)) return false;
            var text = Environment.ExpandEnvironmentVariables(location.Trim());
            var comma = text.LastIndexOf(',');
            int parsed;
            if (comma > 0 && int.TryParse(text.Substring(comma + 1).Trim(), System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out parsed))
            {
                index = parsed;
                text = text.Substring(0, comma);
            }
            text = text.Trim().Trim('"');
            if (text.Length == 0 || text.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
            try
            {
                if (!Path.IsPathRooted(text)) return false;
                file = Path.GetFullPath(text);
            }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (PathTooLongException) { return false; }
            catch (SecurityException) { return false; }
            return !mustExist || File.Exists(file);
        }

        static byte[] Render(string file, int index, string launcher, int size)
        {
            var badgeSize = Math.Max(8, (int)Math.Round(size * BadgeScale));
            using (var baseImage = Extract(file, index, size))
            using (var badge = Extract(launcher, 0, badgeSize))
            {
                if (baseImage == null || badge == null) return null;
                using (var canvas = new Bitmap(size, size, PixelFormat.Format32bppArgb))
                {
                    using (var graphics = Graphics.FromImage(canvas))
                    {
                        graphics.Clear(Color.Transparent);
                        graphics.CompositingMode = CompositingMode.SourceOver;
                        graphics.CompositingQuality = CompositingQuality.HighQuality;
                        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        graphics.DrawImage(baseImage, new Rectangle(0, 0, size, size));
                        graphics.DrawImage(badge, new Rectangle(size - badgeSize, size - badgeSize, badgeSize, badgeSize));
                    }
                    using (var png = new MemoryStream())
                    {
                        canvas.Save(png, ImageFormat.Png);
                        return png.ToArray();
                    }
                }
            }
        }

        // Asks Windows for the icon at this exact size so each frame uses its native artwork.
        static Bitmap Extract(string file, int index, int size)
        {
            var handles = new IntPtr[1];
            var ids = new uint[1];
            var count = PrivateExtractIcons(file, index, size, size, handles, ids, 1, 0);
            if (count == 0 || count == uint.MaxValue || handles[0] == IntPtr.Zero) return null;
            try
            {
                using (var icon = Icon.FromHandle(handles[0]))
                {
                    // ToBitmap copies the pixels with their alpha channel, so the handle can be destroyed.
                    return icon.ToBitmap();
                }
            }
            finally { DestroyIcon(handles[0]); }
        }

        // ICONDIR, one ICONDIRENTRY per size, then each 32-bit PNG image (Windows Vista and later).
        static byte[] BuildIcon(List<int> sizes, List<byte[]> images)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)images.Count);
                var offset = 6 + 16 * images.Count;
                for (var index = 0; index < images.Count; index++)
                {
                    var dimension = (byte)(sizes[index] >= 256 ? 0 : sizes[index]);
                    writer.Write(dimension);
                    writer.Write(dimension);
                    writer.Write((byte)0);
                    writer.Write((byte)0);
                    writer.Write((ushort)1);
                    writer.Write((ushort)32);
                    writer.Write(images[index].Length);
                    writer.Write(offset);
                    offset += images[index].Length;
                }
                foreach (var image in images) writer.Write(image);
                writer.Flush();
                return stream.ToArray();
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern uint PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, uint[] ids,
            uint count, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool DestroyIcon(IntPtr icon);
    }
}
