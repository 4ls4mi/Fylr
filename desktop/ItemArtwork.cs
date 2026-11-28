using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;

namespace Fylr;

sealed partial class FylrWindow
{
    static readonly Geometry Squircle = ArtworkGeometry("M 50,0 C 91,0 100,9 100,50 C 100,91 91,100 50,100 C 9,100 0,91 0,50 C 0,9 9,0 50,0 Z");
    static readonly Geometry BackdropSquircle = ArtworkGeometry(
        "M 16,0 H 84 C 97,0 100,3 100,16 V 84 C 100,97 97,100 84,100 H 16 C 3,100 0,97 0,84 V 16 C 0,3 3,0 16,0 Z");
    static readonly Brush BackdropRim = ThemeBrush("#70A188BC");
    static Brush backdropShade = MakeBackdropShade();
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
    readonly ConcurrentDictionary<string, Lazy<Task<ImageSource?>>> systemIcons = new(StringComparer.OrdinalIgnoreCase);

    static bool HasExtension(string path, string extension) => Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase);

    static bool ShowInFolderPreview(string path) => !HasExtension(path, ".ico") &&
        !Path.GetFileName(path).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);

    ImageSource? FindPresetIcon(string path, bool useExtension, int width = 160)
    {
        if (prefs.Icons.TryGetValue(path, out var individual) && Bitmap(individual, width) is { } custom) return custom;
        if (useExtension && Path.GetExtension(path) is { Length: > 0 } extension &&
            prefs.Icons.TryGetValue("ext:" + extension.ToLowerInvariant(), out var typeIcon)) return Bitmap(typeIcon, width);
        return null;
    }

    ImageSource? FileArtwork(FileEntry entry, int width = 160) =>
        FindPresetIcon(entry.Path, !entry.Folder, width) ??
        (!entry.Folder && HasExtension(entry.Path, ".ico") ? Bitmap(entry.Path, width) : null);

    FrameworkElement FileGraphic(FileEntry entry, string glyph, double size, Brush accent, double previewWidth, double previewHeight,
        bool isDrive)
    {
        if (entry.Folder && !isDrive)
            return CompactFolderBackdrop(entry, glyph, size, accent);

        var art = new Grid { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        if (!isDrive && !HasExtension(entry.Path, ".ico"))
        {
            var overlap = size * .24;
            var peek = MiniPreview(entry, previewWidth, previewHeight, overlap);
            peek.HorizontalAlignment = HorizontalAlignment.Left;
            peek.Margin = new Thickness(size - overlap, 0, 0, 0);
            art.Children.Add(peek);
        }

        var custom = FileArtwork(entry);
        var extension = custom == null && !isDrive ? FileExtensionLabel(entry.Path) : "";
        var icon = ItemIcon(glyph, size, accent, false, custom, extension);
        art.Children.Add(icon);
        if (custom == null && !isDrive && icon.Child is Grid plate && plate.Children[0] is Border symbol)
            LoadFileArtwork(entry, symbol);
        return art;
    }

    void LoadFileArtwork(FileEntry entry, Border artwork)
    {
        var useSystem = entry.Folder ? prefs.WindowsFolderIcons : prefs.WindowsFileIcons;
        if (!entry.Folder && !useSystem) return;
        LoadItemInViewport(artwork, async () =>
        {
            var picture = entry.Folder
                ? await folderIcons.GetOrAdd(entry.Path, path => new Lazy<Task<ImageSource?>>(
                    () => PreviewWork(() => ReadWindowsFolderIcon(path)))).Value
                : null;
            if (picture == null && useSystem && artwork.IsLoaded)
                picture = await systemIcons.GetOrAdd(entry.Path, path => new Lazy<Task<ImageSource?>>(
                    () => PreviewWork(() => ReadSystemItemIcon(path, entry.Folder)))).Value;
            if (picture != null && artwork.IsLoaded) artwork.Child = IconImage(picture);
        });
    }

    static ImageSource? ReadSystemItemIcon(string path, bool folder)
    {
        if (folder) return Native.SystemIcon(path, 256);
        if (HasExtension(path, ".exe"))
        {
            var embedded = Native.ExtractIcon(path, 0);
            return embedded == null ? null : Native.SystemIcon(path, 256) ?? embedded;
        }
        return Path.HasExtension(path) && Native.HasGenericFileIcon(path) ? null : Native.SystemIcon(path, 256);
    }

    static Geometry BackdropMask(double size)
    {
        var mask = BackdropSquircle.Clone();
        mask.Transform = new ScaleTransform(size / 100, size / 100);
        mask.Freeze();
        return mask;
    }

    Border BackdropArtwork(FileEntry entry, string glyph, double size, Brush accent, int imageWidth)
    {
        var archive = !ThemeColors.Vivid && IsZip(entry.Path) && !entry.Folder;
        var tone = ((SolidColorBrush)(archive ? Violet : accent)).Color;
        var custom = FileArtwork(entry, imageWidth);
        var extension = custom == null && !entry.Folder ? FileExtensionLabel(entry.Path) : "";
        var artwork = new Border
        {
            Background = BackdropGradient(tone),
            Child = custom != null ? IconImage(custom) : extension.Length > 0
                ? ExtensionArtwork(extension, size, tone, true) : DefaultArtwork(glyph, size * .75, tone, entry.Folder)
        };
        if (custom == null) LoadFileArtwork(entry, artwork);
        return artwork;
    }

    Border CompactFolderBackdrop(FileEntry entry, string glyph, double size, Brush accent)
    {
        var mask = BackdropMask(size);
        var layers = new Grid();
        layers.Children.Add(BackdropArtwork(entry, glyph, size, accent, 160));
        layers.Children.Add(BackdropPreview(entry, size * .60, size * .48,
            new Thickness(0, 0, size * .08, size * .08), VerticalAlignment.Bottom));
        layers.Children.Add(new ShapePath { Data = mask, Stroke = BackdropRim, StrokeThickness = 1, IsHitTestVisible = false });
        return new Border
        {
            Width = size, Height = size, Clip = mask, Child = layers,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
        };
    }

    Border FileBackdrop(FileEntry entry, string glyph, double size, Brush accent)
    {
        var mask = BackdropMask(size);
        var layers = new Grid();
        var frame = new Border { Background = Clear, BorderBrush = Clear, Child = layers, Clip = mask };
        layers.Children.Add(BackdropArtwork(entry, glyph, size, accent, 384));

        var selection = new Border { IsHitTestVisible = false };
        selection.SetBinding(Border.BackgroundProperty, new Binding(nameof(Border.Background)) { Source = frame });
        layers.Children.Add(selection);
        layers.Children.Add(new Border
        {
            Height = size * .54, VerticalAlignment = VerticalAlignment.Bottom, Background = backdropShade,
            IsHitTestVisible = false
        });

        if (entry.Folder || !HasExtension(entry.Path, ".ico"))
        {
            var previewHeight = size * .245;
            layers.Children.Add(BackdropPreview(entry, size * .30, previewHeight,
                new Thickness(0, size * .42 - previewHeight / 2, size * .07, 0), VerticalAlignment.Top));
        }

        layers.Children.Add(FileBackdropFooter(entry, size));
        layers.Children.Add(new ShapePath { Data = mask, Stroke = BackdropRim, StrokeThickness = 2, IsHitTestVisible = false });
        var highlight = new ShapePath { Data = mask, StrokeThickness = 3, IsHitTestVisible = false };
        highlight.SetBinding(ShapePath.StrokeProperty, new Binding(nameof(Border.BorderBrush)) { Source = frame });
        layers.Children.Add(highlight);
        return frame;
    }

    FrameworkElement BackdropPreview(FileEntry entry, double width, double height, Thickness margin, VerticalAlignment alignment)
    {
        var preview = MiniPreview(entry, width, height, 0, overlay: true);
        preview.HorizontalAlignment = HorizontalAlignment.Right;
        preview.VerticalAlignment = alignment;
        preview.Margin = margin;
        preview.IsHitTestVisible = false;
        return preview;
    }

    static Brush MakeBackdropShade()
    {
        var shade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        shade.GradientStops.Add(new GradientStop(ThemeColors.Tint(Color.FromArgb(0, 18, 13, 27)), .03));
        shade.GradientStops.Add(new GradientStop(ThemeColors.Tint(Color.FromArgb(35, 16, 11, 28)), .36));
        shade.GradientStops.Add(new GradientStop(ThemeColors.Tint(Color.FromArgb(230, 18, 13, 27)), .79));
        shade.GradientStops.Add(new GradientStop(ThemeColors.Tint(Color.FromRgb(18, 13, 27)), 1));
        shade.Freeze();
        return shade;
    }

    static Brush BackdropGradient(Color tone)
    {
        var center = new Point(.39, .22);
        var fill = new RadialGradientBrush { Center = center, GradientOrigin = center, RadiusX = .82, RadiusY = .86 };
        fill.GradientStops.Add(new GradientStop(Blend(tone, ThemeColors.Tint(Color.FromRgb(126, 94, 190)), .34, 255), 0));
        fill.GradientStops.Add(new GradientStop(Blend(tone, ThemeColors.Tint(Color.FromRgb(55, 41, 79)), .68, 255), .58));
        fill.GradientStops.Add(new GradientStop(ThemeColors.Tint(Color.FromRgb(38, 29, 54)), 1));
        return fill;
    }

    static string FileExtensionLabel(string path)
    {
        var extension = Path.GetExtension(path);
        if (extension.Length <= 1) return "";
        var label = string.Concat(extension[1..].Where(character =>
            !char.IsControl(character) && (char.GetUnicodeCategory(character) != UnicodeCategory.Format ||
                character is '\u200C' or '\u200D'))).ToUpperInvariant();
        var text = new StringInfo(label);
        return text.LengthInTextElements > 8 ? text.SubstringByTextElements(0, 7) + "…" : label;
    }

    static Border ExtensionArtwork(string extension, double size, Color tone, bool backdrop)
    {
        var verticalInset = size * (backdrop ? .07 : .025);
        var label = new TextBlock
        {
            Text = extension,
            FontFamily = RegularFont,
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = ThemeBrush("#FFF5FF"),
            FlowDirection = FlowDirection.LeftToRight
        };
        return new Border
        {
            Width = size * (backdrop ? .48 : .91),
            Height = size * (backdrop ? .45 : .64),
            CornerRadius = new CornerRadius(size * .055, size * .12, size * .055, size * .055),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = backdrop ? new Thickness(0, 0, size * .22, size * .15) : new Thickness(0),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Blend(tone, Colors.White, .58, 210)),
            Background = VerticalGradient(Blend(tone, ThemeColors.Tint(Color.FromRgb(41, 34, 65)), .65, 250),
                Blend(tone, ThemeColors.Tint(Color.FromRgb(25, 20, 43)), .78, 250)),
            IsHitTestVisible = false,
            Child = new Viewbox
            {
                Margin = new Thickness(size * .04, verticalInset, size * .04, verticalInset),
                Child = label
            }
        };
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
            if (HasExtension(iconPath, ".ico") || IsImage(iconPath)) return Bitmap(iconPath, 384);
            return HasExtension(iconPath, ".dll") || HasExtension(iconPath, ".exe") || HasExtension(iconPath, ".icl")
                ? Native.ExtractIcon(iconPath, index) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    static Border ItemIcon(string glyph, double size, Brush accent, bool folder, ImageSource? picture = null, string extension = "")
    {
        var mask = Squircle.Clone();
        mask.Transform = new ScaleTransform(size / 100, size / 100);
        var tone = ((SolidColorBrush)accent).Color;
        var plate = new Grid();
        var rim = new System.Windows.Shapes.Path
        {
            Data = Squircle, Stretch = Stretch.Fill, Stroke = ThemeBrush("#54DCDAFF"), StrokeThickness = 1
        };
        var symbol = new Border
        {
            Child = picture != null ? IconImage(picture) : extension.Length > 0
                ? ExtensionArtwork(extension, size, tone, false) : DefaultArtwork(glyph, size, tone, folder)
        };
        plate.Children.Add(symbol);
        plate.Children.Add(rim);
        return new Border
        {
            Width = size, Height = size, Clip = mask,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Background = VerticalGradient(Blend(tone, ThemeColors.Tint(Color.FromRgb(51, 40, 87)), .62, 245),
                Blend(tone, ThemeColors.Tint(Color.FromRgb(27, 20, 52)), .88, 245)),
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
        var artBottom = Blend(tone, ThemeColors.Tint(Color.FromRgb(62, 53, 131)), .28, 255);
        var face = VerticalGradient(artTop, artBottom);
        var stroke = new SolidColorBrush(Blend(tone, Colors.White, .6, 210));
        var drawing = new System.Windows.Controls.Canvas { Width = 80, Height = 68 };
        var back = new System.Windows.Shapes.Path { Data = folder ? FolderBack : FileSheet, Fill = face, Stroke = stroke, StrokeThickness = 1.6 };
        if (folder)
        {
            back.Fill = VerticalGradient(artBottom, Blend(tone, ThemeColors.Tint(Color.FromRgb(44, 35, 87)), .52, 255));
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
                Stroke = new SolidColorBrush(Blend(tone, ThemeColors.Tint(Color.FromRgb(46, 39, 101)), .55, 240)), StrokeThickness = 2.3,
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
