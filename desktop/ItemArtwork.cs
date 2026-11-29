using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Effects;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    // The taskbar's 32px location badge uses a slanted front pocket at a smaller scale.
    static readonly Geometry FolderBack = ArtworkGeometry("M 2,12 Q 2,5 9,5 H 24 Q 28,5 31,9 L 37,14 H 69 Q 76,14 76,21 V 49 H 2 Z");
    static readonly Geometry FolderFront = ArtworkGeometry("M 14,21 H 72 Q 79,21 77,28 L 70,51 Q 69,56 63,56 H 8 Q 2,56 3,50 L 7,28 Q 8,21 14,21 Z");
    static readonly Geometry SoftFolder = ArtworkGeometry("M 2,18 Q 2,9 12,9 H 32 Q 36,9 39,13 L 44,18 H 88 Q 98,18 98,29 V 88 Q 98,96 89,96 H 11 Q 2,96 2,87 Z");
    static readonly Geometry InkFolder = ArtworkGeometry("M 2,16 Q 2,8 10,8 H 31 L 40,18 H 89 Q 98,18 98,27 V 87 Q 98,96 89,96 H 11 Q 2,96 2,87 Z");
    static readonly Geometry GlassPocket = ArtworkGeometry("M 2,43 Q 2,33 14,33 H 86 Q 95,33 98,25 V 98 H 2 Z");
    static readonly Geometry InkPocket = ArtworkGeometry("M 2,51 Q 10,25 32,28 L 81,28 Q 95,28 98,23 V 98 H 2 Z");
    static readonly Geometry VioletPocket = ArtworkGeometry("M 2,44 Q 2,32 14,32 H 74 Q 87,32 98,20 V 98 H 2 Z");
    static readonly Geometry GlassReflection = ArtworkGeometry("M 0,5 H 100 V 26 C 67,25 56,66 0,80 Z");
    static readonly Geometry PaperShape = ArtworkGeometry("M 11,3 H 65 L 90,28 V 89 Q 90,97 82,97 H 11 Q 4,97 4,90 V 11 Q 4,3 11,3 Z");
    static readonly Geometry PaperFold = ArtworkGeometry("M 65,3 V 22 Q 65,29 72,29 H 90 Z");
    static readonly Geometry VioletFacet = ArtworkGeometry("M 73,96 L 98,71 V 96 Z");

    static readonly System.Collections.Generic.Dictionary<(string Style, bool Folder, bool Alternate), DrawingImage> MaterialFaces = new();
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

    static bool AlternateFace(FileEntry entry)
    {
        // Avoid runtime string hashes: a folder keeps its accent after restart.
        var identity = entry.Folder ? entry.Name : Path.GetExtension(entry.Path);
        int hash = 17;
        foreach (char character in identity) hash = unchecked(hash * 31 + char.ToUpperInvariant(character));
        return (hash & 1) == 0;
    }

    static DrawingImage MaterialFace(string style, bool folder, ImageSource? custom = null, bool alternate = false)
    {
        if (custom == null && MaterialFaces.TryGetValue((style, folder, alternate), out var cached)) return cached;
        var palette = TileStyles.Palette(style);
        var accent = ThemeColors.Parse(palette.Accent);
        var face = ThemeColors.Parse(palette.Face);
        var shadow = ThemeColors.Parse(palette.Shadow);
        var light = ThemeColors.Parse(palette.Highlight);
        var trim = ThemeColors.Parse(palette.Trim);
        var ink = style == TileStyles.InkAndEnamel;
        var violet = style == TileStyles.SmokedViolet;
        if (!folder && style == TileStyles.MintGlass)
        {
            face = ThemeColors.Parse(alternate ? "#506F97" : "#745795");
            light = ThemeColors.Parse(alternate ? "#B5DBFF" : "#E6D4FF");
            trim = Blend(face, light, .62, 255);
            accent = Blend(face, light, .35, 255);
            shadow = Blend(face, Colors.Black, .57, 255);
        }
        else if (alternate && ink)
        {
            face = ThemeColors.Parse("#466258");
            shadow = ThemeColors.Parse("#263B35");
        }
        else if (alternate && violet && folder)
        {
            face = ThemeColors.Parse("#397E7B");
            shadow = ThemeColors.Parse("#193C44");
            light = ThemeColors.Parse("#BDFFF3");
            accent = ThemeColors.Parse("#76DCD1");
            trim = Blend(face, light, .6, 255);
        }
        var silhouette = folder ? ink ? InkFolder : SoftFolder : PaperShape;
        var surface = new DrawingGroup { ClipGeometry = silhouette };
        using (var pen = surface.Open())
        {
            pen.DrawGeometry(new LinearGradientBrush(accent, shadow, 55), null, silhouette);
            if (folder)
            {
                var pocket = ink ? InkPocket : violet ? VioletPocket : GlassPocket;
                var fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(.74, 1) };
                fill.GradientStops.Add(new GradientStop(Blend(face, light, ink ? .15 : .34, 255), 0));
                fill.GradientStops.Add(new GradientStop(face, .46));
                fill.GradientStops.Add(new GradientStop(shadow, 1));
                pen.DrawGeometry(fill, new Pen(new SolidColorBrush(trim), ink ? 1.45 : .8), pocket);
                pen.DrawGeometry(new SolidColorBrush(Blend(light, accent, .5, ink ? (byte)16 : (byte)44)), null, GlassReflection);
                if (violet) pen.DrawGeometry(new SolidColorBrush(Blend(accent, light, .4, 66)), null, VioletFacet);
                if (custom != null)
                {
                    // The image fills the same complete outline, including the tab. Its alpha reveals the material beneath it.
                    pen.DrawGeometry(new ImageBrush(custom) { Stretch = Stretch.UniformToFill }, null, silhouette);
                    pen.DrawGeometry(new LinearGradientBrush(Colors.Transparent, Color.FromArgb(150, 9, 11, 17), 90), null, silhouette);
                }
            }
            else
            {
                pen.DrawGeometry(new LinearGradientBrush(Blend(face, light, .34, 255), shadow, 60), null, PaperShape);
                pen.DrawGeometry(new SolidColorBrush(Blend(light, accent, .6, 30)), null, GlassReflection);
                pen.DrawGeometry(new LinearGradientBrush(light, face, 60), new Pen(new SolidColorBrush(trim), .8), PaperFold);
            }
            pen.DrawGeometry(null, new Pen(new SolidColorBrush(trim), ink ? 1.8 : 1.05), silhouette);
        }
        var drawing = new DrawingImage(surface);
        drawing.Freeze();
        if (custom == null) MaterialFaces[(style, folder, alternate)] = drawing;
        return drawing;
    }

    static Viewbox FolderStylePreview(string style, double width, double height) => new()
    {
        Width = width, Height = height, Stretch = Stretch.Uniform,
        Child = new Image { Source = MaterialFace(style, true), Width = 100, Height = 90, Stretch = Stretch.Fill }
    };

    void ResolveArtwork(FileEntry entry, FrameworkElement host, bool compact, Action<ImageSource, bool> display)
    {
        // Read the mutable preferences on the dispatcher, then resolve icons only for visible items.
        prefs.Icons.TryGetValue(entry.Path, out var overridePath);
        string? extensionOverride = null;
        if (!entry.Folder)
            prefs.Icons.TryGetValue("ext:" + Path.GetExtension(entry.Path).ToLowerInvariant(), out extensionOverride);
        var stockFallback = compact && (entry.Folder ? prefs.WindowsFolderIcons : prefs.WindowsFileIcons);

        LoadItemInViewport(host, async () =>
        {
            Task<ImageSource?> CachedFileImage(string path) => systemIcons.GetOrAdd("override:" + path,
                _ => new Lazy<Task<ImageSource?>>(() => PreviewWork<ImageSource?>(() => Bitmap(path, 384, true)))).Value;

            ImageSource? picture = null;
            if (!string.IsNullOrEmpty(overridePath)) picture = await CachedFileImage(overridePath);
            if (picture == null && !string.IsNullOrEmpty(extensionOverride)) picture = await CachedFileImage(extensionOverride);
            if (picture == null && !entry.Folder && HasExtension(entry.Path, ".ico")) picture = await CachedFileImage(entry.Path);
            if (picture == null)
            {
                var cache = entry.Folder ? folderIcons : systemIcons;
                picture = await cache.GetOrAdd(entry.Path, path => new Lazy<Task<ImageSource?>>(() =>
                    PreviewWork(() => entry.Folder ? ReadWindowsFolderIcon(path) : ReadNativeFileLogo(path)))).Value;
            }
            if (!host.IsLoaded) return;
            bool stock = false;
            if (picture == null && stockFallback)
            {
                stock = true;
                picture = await systemIcons.GetOrAdd("default:" + entry.Path, _ => new Lazy<Task<ImageSource?>>(() =>
                    PreviewWork<ImageSource?>(() => Native.SystemIcon(entry.Path, 64)))).Value;
            }
            if (host.IsLoaded && picture != null) display(picture, stock);
        });
    }

    static ImageSource? ReadNativeFileLogo(string path)
    {
        // Some executable resources do not register a distinct shell image-list index.
        if (HasExtension(path, ".exe") && Native.ExtractIcon(path, 0) is { } embedded) return embedded;
        return Native.HasGenericFileIcon(path) ? null : Native.SystemIcon(path, 256);
    }

    FrameworkElement CompactEntryGraphic(FileEntry entry, double size)
    {
        var style = prefs.TileStyle;
        var host = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        var graphic = new Image { Source = MaterialFace(style, entry.Folder, alternate: AlternateFace(entry)), Stretch = Stretch.Uniform };
        host.Children.Add(graphic);
        if (!entry.Folder) host.Children.Add(ExtensionMark(entry.Path, size, true));
        ResolveArtwork(entry, host, true, (picture, stock) =>
        {
            if (host.Children.Count > 1) host.Children.RemoveAt(1);
            graphic.Source = entry.Folder && !stock ? MaterialFace(style, true, picture, AlternateFace(entry)) : picture;
        });
        return host;
    }

    sealed class MaterialTile : Border
    {
        internal required FrameworkElement Artwork { get; init; }
        internal required TextBlock NameLabel { get; init; }
        internal required DropShadowEffect Halo { get; init; }
        internal required Brush IdleText { get; init; }
        internal required Brush LitText { get; init; }
        internal void Highlight(bool selected, bool hovered)
        {
            Artwork.Effect = selected || hovered ? Halo : null;
            NameLabel.Foreground = selected || hovered ? LitText : IdleText;
            NameLabel.TextDecorations = selected ? TextDecorations.Underline : null;
        }
    }

    Border FileBackdrop(FileEntry entry, double size)
    {
        var style = prefs.TileStyle;
        var palette = TileStyles.Palette(style);
        var layers = new Grid { Background = Brushes.Transparent };
        var art = new Grid { Margin = new Thickness(2, 6, 2, 4), IsHitTestVisible = false };
        var picture = new Image { Source = MaterialFace(style, entry.Folder, alternate: AlternateFace(entry)), Stretch = Stretch.Fill };
        art.Children.Add(picture);
        if (!entry.Folder) art.Children.Add(ExtensionMark(entry.Path, size, false));
        layers.Children.Add(art);

        var footer = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(size * .08, 0, size * .08, Math.Max(8, size * .08)),
            IsHitTestVisible = false
        };
        var labelColor = Blend(Colors.White, ThemeColors.Parse(palette.Highlight), .4, 255);
        Brush idleText = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : ThemeColors.TextBrush(labelColor.ToString());
        Brush litText = SystemParameters.HighContrast ? SystemColors.HotTrackBrush : ThemeColors.TextBrush(palette.Highlight);
        var title = Text(entry.Name, 13, idleText, FontWeights.SemiBold);
        title.TextWrapping = TextWrapping.Wrap;
        title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        title.LineHeight = Math.Max(15, title.FontSize * 1.22);
        title.MaxHeight = title.LineHeight * 2;
        title.ToolTip = entry.Name;
        var note = Text(entry.Folder ? "…" : SizeText(entry.Bytes), 11, ThemeColors.TextBrush("#ECEDF3"));
        var lettering = new DropShadowEffect { Color = Colors.Black, BlurRadius = 3.5, ShadowDepth = 1.4, Opacity = 1 };
        lettering.Freeze();
        title.Effect = note.Effect = lettering;
        if (!SystemParameters.HighContrast && prefs.VividHighlights)
        {
            var light = new DropShadowEffect { Color = ThemeColors.Parse(palette.Accent), BlurRadius = 3, ShadowDepth = 0, Opacity = .44 };
            light.Freeze();
            footer.Effect = light;
        }
        footer.Children.Add(title);
        footer.Children.Add(note);
        layers.Children.Add(footer);
        if (entry.Folder) BindFolderMetrics(footer, entry, note);

        var halo = new DropShadowEffect { Color = ThemeColors.Parse(palette.Accent), BlurRadius = 7, ShadowDepth = 0, Opacity = .85 };
        halo.Freeze();
        var frame = new MaterialTile
        {
            Child = layers, Artwork = art, NameLabel = title, Halo = halo,
            IdleText = idleText, LitText = litText, Background = Brushes.Transparent
        };
        ResolveArtwork(entry, frame, false, (source, _) =>
        {
            if (entry.Folder) { picture.Source = MaterialFace(style, true, source, AlternateFace(entry)); return; }
            // Keep the embedded logo's alpha silhouette and natural proportions; reserve its own caption area.
            if (art.Children.Count > 1) art.Children.RemoveAt(1);
            picture.Source = source;
            picture.Stretch = Stretch.Uniform;
            art.Margin = new Thickness(4, 2, 4, Math.Min(size * .46, footer.ActualHeight + 8));
            footer.HorizontalAlignment = HorizontalAlignment.Center;
            footer.Margin = new Thickness(3, 0, 3, 2);
            title.TextAlignment = note.TextAlignment = TextAlignment.Center;
        });
        frame.SetResourceReference(VividMotion.EnabledProperty, "FylrAnimateHighlights");
        LoadItemInViewport(frame, () =>
        {
            VividMotion.DecorateArtwork(frame, art);
            return Task.CompletedTask;
        });
        return frame;
    }

    static FrameworkElement ExtensionMark(string path, double size, bool compact)
    {
        var extension = FileExtensionLabel(path);
        var mark = new TextBlock
        {
            Text = extension.Length == 0 ? "···" : "." + extension, FontSize = 24,
            FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextAlignment = TextAlignment.Center
        };
        return new Viewbox
        {
            Width = size * (compact ? .78 : .69), Height = size * (compact ? .39 : .23),
            Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = compact ? VerticalAlignment.Center : VerticalAlignment.Top,
            Margin = compact ? new Thickness(0) : new Thickness(0, size * .27, 0, 0),
            Child = mark
        };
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
