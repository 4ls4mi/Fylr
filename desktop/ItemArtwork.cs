using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    static readonly Geometry Squircle = ArtworkGeometry("M 50,0 C 91,0 100,9 100,50 C 100,91 91,100 50,100 C 9,100 0,91 0,50 C 0,9 9,0 50,0 Z");
    static readonly Geometry FolderBack = ArtworkGeometry("M 2,12 Q 2,5 9,5 H 24 Q 28,5 31,9 L 37,14 H 69 Q 76,14 76,21 V 49 H 2 Z");
    static readonly Geometry FolderFront = ArtworkGeometry("M 14,21 H 72 Q 79,21 77,28 L 70,51 Q 69,56 63,56 H 8 Q 2,56 3,50 L 7,28 Q 8,21 14,21 Z");
    static readonly Geometry FileSheet = ArtworkGeometry("M 12,2 H 38 L 55,19 V 58 Q 55,65 48,65 H 12 Q 5,65 5,58 V 9 Q 5,2 12,2 Z");
    static readonly Geometry FileFold = ArtworkGeometry("M 38,3 V 14 Q 38,20 44,20 H 54");
    static readonly Geometry FileLines = ArtworkGeometry("M 17,32 H 43 M 17,42 H 43 M 17,52 H 33");
    static readonly EnumerationOptions VisiblePreviewFiles = new()
    {
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        IgnoreInaccessible = true
    };

    readonly ConcurrentDictionary<string, Lazy<Task<ImageSource?>>> folderIcons = new(StringComparer.OrdinalIgnoreCase);

    static bool HasExtension(string path, string extension) => Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase);

    static bool ShowInFolderPreview(string path) => !HasExtension(path, ".ico") &&
        !Path.GetFileName(path).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);

    ImageSource? FindPresetIcon(string path, bool useExtension)
    {
        if (prefs.Icons.TryGetValue(path, out var individual) && Bitmap(individual, 160) is { } custom) return custom;
        if (useExtension && Path.GetExtension(path) is { Length: > 0 } extension &&
            prefs.Icons.TryGetValue("ext:" + extension.ToLowerInvariant(), out var typeIcon)) return Bitmap(typeIcon, 160);
        return null;
    }

    FrameworkElement FileGraphic(FileEntry entry, string glyph, double size, Brush accent, double previewWidth, double previewHeight, bool isDrive)
    {
        var art = new Grid { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        if (!isDrive && !HasExtension(entry.Path, ".ico"))
        {
            var overlap = size * .24;
            var peek = MiniPreview(entry, previewWidth, previewHeight, overlap);
            peek.HorizontalAlignment = HorizontalAlignment.Left;
            peek.Margin = new Thickness(size - overlap, 0, 0, 0);
            art.Children.Add(peek);
        }

        var custom = FindPresetIcon(entry.Path, !entry.Folder) ?? (!entry.Folder && HasExtension(entry.Path, ".ico") ? Bitmap(entry.Path, 160) : null);
        var icon = ItemIcon(glyph, size, accent, !isDrive && entry.Folder, custom);
        art.Children.Add(icon);
        if (custom == null && entry.Folder && !isDrive)
        {
            art.Loaded += async (_, _) =>
            {
                var windowsIcon = await folderIcons.GetOrAdd(entry.Path, path => new Lazy<Task<ImageSource?>>(
                    () => PreviewWork(() => ReadWindowsFolderIcon(path)))).Value;
                if (windowsIcon != null && art.IsLoaded && icon.Child is Grid plate && plate.Children[0] is Border symbol)
                    symbol.Child = IconImage(windowsIcon);
            };
        }

        return art;
    }

    static ImageSource? ReadWindowsFolderIcon(string path)
    {
        try
        {
            var config = Path.Combine(path, "desktop.ini");
            if (!File.Exists(config)) return null;
            string? file = null, resource = null;
            var index = 0;
            var section = false;
            foreach (var raw in File.ReadLines(config).Take(128))
            {
                var line = raw.Trim();
                if (line.StartsWith('[')) section = line.Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase);
                if (!section) continue;
                var equals = line.IndexOf('=');
                if (equals < 0) continue;
                var key = line[..equals].Trim();
                var value = line[(equals + 1)..].Trim();
                if (key.Equals("IconResource", StringComparison.OrdinalIgnoreCase)) resource = value;
                if (key.Equals("IconFile", StringComparison.OrdinalIgnoreCase)) file = value;
                if (key.Equals("IconIndex", StringComparison.OrdinalIgnoreCase)) int.TryParse(value, out index);
            }
            if (!string.IsNullOrWhiteSpace(resource))
            {
                var comma = resource.LastIndexOf(',');
                if (comma >= 0 && int.TryParse(resource[(comma + 1)..], out var resourceIndex))
                {
                    file = resource[..comma];
                    index = resourceIndex;
                }
                else file = resource;
            }
            if (string.IsNullOrWhiteSpace(file)) return null;
            var iconPath = Path.GetFullPath(Path.Combine(path, Environment.ExpandEnvironmentVariables(file.Trim('"'))));
            var iconRoot = Path.GetPathRoot(iconPath);
            if (iconRoot?.StartsWith(@"\\", StringComparison.Ordinal) == true &&
                !string.Equals(iconRoot, Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase)) return null;
            if (HasExtension(iconPath, ".ico") || IsImage(iconPath)) return Bitmap(iconPath, 160);
            return HasExtension(iconPath, ".dll") || HasExtension(iconPath, ".exe") || HasExtension(iconPath, ".icl")
                ? Native.ExtractIcon(iconPath, index) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    static Border ItemIcon(string glyph, double size, Brush accent, bool folder, ImageSource? picture = null)
    {
        var mask = Squircle.Clone();
        mask.Transform = new ScaleTransform(size / 100, size / 100);
        var tone = ((SolidColorBrush)accent).Color;
        var plate = new Grid();
        var rim = new System.Windows.Shapes.Path
        {
            Data = Squircle, Stretch = Stretch.Fill, Stroke = BrushOf("#54DCDAFF"), StrokeThickness = 1
        };
        var symbol = new Border { Child = picture != null ? IconImage(picture) : DefaultArtwork(glyph, size, tone, folder) };
        plate.Children.Add(symbol);
        plate.Children.Add(rim);
        return new Border
        {
            Width = size, Height = size, Clip = mask,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Background = VerticalGradient(Blend(tone, Color.FromRgb(51, 40, 87), .62, 245), Blend(tone, Color.FromRgb(27, 20, 52), .88, 245)),
            Child = plate
        };
    }

    static Image IconImage(ImageSource source) => new() { Source = source, Stretch = Stretch.UniformToFill };

    static UIElement DefaultArtwork(string glyph, double size, Color tone, bool folder)
    {
        if (!folder && glyph is not "\uE7C3")
        {
            var symbol = Glyph(glyph, size * .49, new SolidColorBrush(Blend(tone, Colors.White, .24, 255)));
            symbol.HorizontalAlignment = HorizontalAlignment.Center;
            return symbol;
        }

        var art = new Grid { Width = size * .69, Height = size * .69 };
        var artTop = Blend(tone, Colors.White, .50, 255);
        var artBottom = Blend(tone, Color.FromRgb(62, 53, 131), .28, 255);
        var face = VerticalGradient(artTop, artBottom);
        var stroke = new SolidColorBrush(Blend(tone, Colors.White, .6, 210));
        var drawing = new System.Windows.Controls.Canvas { Width = 80, Height = 68 };
        var back = new System.Windows.Shapes.Path { Data = folder ? FolderBack : FileSheet, Fill = face, Stroke = stroke, StrokeThickness = 1.6 };
        if (folder)
        {
            back.Fill = VerticalGradient(artBottom, Blend(tone, Color.FromRgb(44, 35, 87), .52, 255));
            drawing.Children.Add(back);
            drawing.Children.Add(new System.Windows.Shapes.Path { Data = FolderFront, Fill = face, Stroke = stroke, StrokeThickness = 1.6 });
        }
        else
        {
            Canvas.SetLeft(back, 10);
            drawing.Children.Add(back);
            var detail = new System.Windows.Shapes.Path
            {
                Data = new GeometryGroup { Children = { FileFold, FileLines } },
                Stroke = new SolidColorBrush(Blend(tone, Color.FromRgb(46, 39, 101), .55, 240)), StrokeThickness = 2.3,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
            Canvas.SetLeft(detail, 10);
            drawing.Children.Add(detail);
        }
        art.Children.Add(new Viewbox { Child = drawing });
        return art;
    }

    static Geometry ArtworkGeometry(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    static LinearGradientBrush VerticalGradient(Color top, Color bottom) => new(top, bottom, 90);

    static Color Blend(Color a, Color b, double weight, byte alpha) => Color.FromArgb(alpha,
        (byte)(a.R * (1 - weight) + b.R * weight), (byte)(a.G * (1 - weight) + b.G * weight),
        (byte)(a.B * (1 - weight) + b.B * weight));
}
