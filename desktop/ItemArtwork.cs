using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    // The taskbar's 32px location badge uses a slanted front pocket at a smaller scale.
    static readonly Geometry FolderBack = ArtworkGeometry("M 2,12 Q 2,5 9,5 H 24 Q 28,5 31,9 L 37,14 H 69 Q 76,14 76,21 V 49 H 2 Z");
    static readonly Geometry FolderFront = ArtworkGeometry("M 14,21 H 72 Q 79,21 77,28 L 70,51 Q 69,56 63,56 H 8 Q 2,56 3,50 L 7,28 Q 8,21 14,21 Z");
    static readonly Geometry AfterglowFolder = ArtworkGeometry("M 2,23 Q 2,9 15,9 H 29 Q 34,9 40,16 L 44,20 H 83 Q 98,20 98,36 V 76 Q 98,96 77,96 H 22 Q 2,96 2,77 Z");
    static readonly Geometry AfterglowPaper = ArtworkGeometry("M 17,3 H 65 L 90,28 V 76 Q 90,97 69,97 H 25 Q 4,97 4,76 V 16 Q 4,3 17,3 Z");
    static readonly Geometry PaperFold = ArtworkGeometry("M 65,3 V 22 Q 65,29 72,29 H 90 Z");
    static readonly Geometry ArcPocket = ArtworkGeometry("M 0,54 C 19,37 44,43 64,35 Q 84,28 99,25 V 99 H 0 Z");
    static readonly Geometry EchoPocket = ArtworkGeometry("M 0,44 C 28,32 61,43 99,26 V 99 H 0 Z");
    static readonly Geometry FlarePocket = ArtworkGeometry("M 0,50 Q 25,31 50,39 Q 76,42 99,26 V 99 H 0 Z");
    static readonly Geometry ArcSill = ArtworkGeometry("M 0,75 C 23,77 63,96 100,59 V 99 H 0 Z");
    static readonly Geometry EchoSill = ArtworkGeometry("M 0,76 Q 49,93 99,71 V 99 H 0 Z");
    static readonly Geometry FlareSill = ArtworkGeometry("M 0,58 C 12,84 26,86 50,88 C 75,84 89,77 100,59 V 99 H 0 Z");
    static Geometry TileSilhouette(string style, bool folder) => folder ? AfterglowFolder : AfterglowPaper;

    static readonly Dictionary<(string Style, bool Palette, bool Folder, bool Alternate), DrawingImage> MaterialFaces = new();
    static readonly EnumerationOptions VisiblePreviewFiles = new()
    {
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        IgnoreInaccessible = true
    };

    // Only the dispatcher accesses these maps. Keep the completed images hot across navigation,
    // and give failures a short lifetime so icons created later can be picked up on the next visit.
    sealed class ArtworkCache
    {
        readonly Dictionary<string, (long Created, Task<ImageSource?> Image)> entries = new(StringComparer.OrdinalIgnoreCase);
        internal void Clear() => entries.Clear();
        internal void Remove(string path) => entries.Remove(path);
        internal Task<ImageSource?>? Peek(string path) => entries.TryGetValue(path, out var item) ? item.Image : null;
        internal Task<ImageSource?> Get(string key, Func<Task<ImageSource?>> load)
        {
            var now = Environment.TickCount64;
            if (entries.TryGetValue(key, out var current))
            {
                if (!current.Image.IsCompleted) return current.Image;
                var lifetime = current.Image.IsCompletedSuccessfully && current.Image.Result != null ? 300_000 : 5_000;
                if (now - current.Created < lifetime) return current.Image;
            }
            if (entries.Count >= 256) entries.Remove(entries.MinBy(item => item.Value.Created).Key);
            var pending = load();
            entries[key] = (now, pending);
            return pending;
        }
    }

    readonly ArtworkCache folderIcons = new(), systemIcons = new();

    void InvalidateArtwork(string path)
    {
        folderIcons.Remove(path);
        systemIcons.Remove(path);
        systemIcons.Remove("default:" + path);
        systemIcons.Remove("override:" + path);
        if (Path.GetDirectoryName(path) is { } parent) folderIcons.Remove(parent);
    }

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

    static DrawingImage MaterialFace(string style, bool folder, bool alternate = false)
    {
        var key = (style, AfterglowFamily.Alternate, folder, alternate);
        if (MaterialFaces.TryGetValue(key, out var cached)) return cached;
        bool echo = style == TileStyles.InkAndEnamel;
        bool flare = style == TileStyles.SmokedViolet;
        var (a, b, core) = AfterglowFamily.Colors(style);
        var graphite = Color.FromRgb(18, 19, 29);
        var face = Blend(graphite, a, alternate ? .20 : .17, 255);
        var shadow = Blend(Color.FromRgb(14, 14, 23), a, .075, 255);
        var back = Blend(face, a, .28, 255);
        var silhouette = TileSilhouette(style, folder);
        var surface = new DrawingGroup { ClipGeometry = silhouette };
        using (var dc = surface.Open())
        {
            dc.DrawGeometry(new LinearGradientBrush(back, shadow, 84), null, silhouette);
            var panel = new LinearGradientBrush { StartPoint = new Point(.15, .04), EndPoint = new Point(.77, 1) };
            panel.GradientStops.Add(new GradientStop(Blend(face, core, .10, 255), 0));
            panel.GradientStops.Add(new GradientStop(face, .38));
            panel.GradientStops.Add(new GradientStop(shadow, .77));
            panel.GradientStops.Add(new GradientStop(Blend(shadow, b, .35, 255), 1));
            var pocket = echo ? EchoPocket : flare ? FlarePocket : ArcPocket;
            dc.DrawGeometry(panel, new Pen(new SolidColorBrush(Blend(a, core, .35, 90)), .65), folder ? pocket : silhouette);
            var sill = echo ? EchoSill : flare ? FlareSill : ArcSill;
            var reflection = new LinearGradientBrush(Blend(face, b, .16, 22), Blend(a, b, .42, 116), 90);
            dc.DrawGeometry(reflection, null, sill);
            if (!folder)
            {
                dc.DrawGeometry(new LinearGradientBrush(Blend(face, core, .34, 255), Blend(face, b, .08, 255), 70),
                    new Pen(new SolidColorBrush(Blend(a, core, .50, 175)), .75), PaperFold);
            }
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Blend(a, core, .23, 145)), .85), silhouette);
        }
        var drawing = new DrawingImage(surface);
        drawing.Freeze();
        MaterialFaces[key] = drawing;
        return drawing;
    }

    static void ShowFolderCover(Grid art, string style, ImageSource picture, Stretch stretch)
    {
        var silhouette = TileSilhouette(style, true);
        // Paint the decoded artwork directly onto the live folder shape. Transparent ICO pixels
        // reveal the shared material beneath it, including the folder tab.
        art.Children.Add(new System.Windows.Shapes.Path
        {
            Data = silhouette, Stretch = stretch, IsHitTestVisible = false,
            Fill = new ImageBrush(picture) { Stretch = Stretch.UniformToFill }
        });
        if (stretch == Stretch.Fill)
            art.Children.Add(new System.Windows.Shapes.Path
            {
                Data = silhouette, Stretch = stretch, IsHitTestVisible = false,
                Fill = new LinearGradientBrush(Colors.Transparent, Color.FromArgb(202, 8, 12, 18), 90)
            });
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
            Task<ImageSource?> CachedFileImage(string path) => systemIcons.Get("override:" + path,
                () => PreviewWork<ImageSource?>(() => ReadIconImage(path)));

            ImageSource? picture = null;
            if (!string.IsNullOrEmpty(overridePath)) picture = await CachedFileImage(overridePath);
            if (picture == null && !string.IsNullOrEmpty(extensionOverride)) picture = await CachedFileImage(extensionOverride);
            if (picture == null && !entry.Folder && HasExtension(entry.Path, ".ico")) picture = await CachedFileImage(entry.Path);
            if (picture == null)
            {
                var cache = entry.Folder ? folderIcons : systemIcons;
                picture = await cache.Get(entry.Path, () => PreviewWork(() => entry.Folder
                    ? ReadWindowsFolderIcon(entry.Path) : ReadNativeFileLogo(entry.Path)));
            }
            bool stock = false;
            if (picture == null && stockFallback)
            {
                stock = true;
                picture = await systemIcons.Get(entry.Folder ? "stock:folder" : "default:" + entry.Path, () =>
                    PreviewWork<ImageSource?>(() => entry.Folder ? Native.StockFolderIcon() : Native.SystemIcon(entry.Path, 64)));
            }
            if (picture == null) return;
            void Apply()
            {
                if (host.IsLoaded) display(picture, stock);
                else host.Loaded += ShowAfterLoad;
            }
            void ShowAfterLoad(object sender, RoutedEventArgs args)
            {
                host.Loaded -= ShowAfterLoad;
                display(picture, stock);
            }
            if (host.Dispatcher.CheckAccess()) Apply();
            else await host.Dispatcher.InvokeAsync(Apply);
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
        if (!entry.Folder) host.Children.Add(ExtensionMark(entry.Path, size, true, style));
        ResolveArtwork(entry, host, true, (picture, stock) =>
        {
            if (host.Children.Count > 1) host.Children.RemoveAt(1);
            if (entry.Folder && !stock) ShowFolderCover(host, style, picture, Stretch.Uniform);
            else graphic.Source = picture;
        });
        return host;
    }

    sealed class MaterialTile : Border
    {
        internal required FrameworkElement Artwork { get; init; }
        internal required Image Picture { get; init; }
        internal required NeonTileLighting Lighting { get; init; }
        internal required TextBlock NameLabel { get; init; }
        internal required Brush IdleText { get; init; }
        internal required Brush LitText { get; init; }
        bool selected, hovered, pressed;

        internal void Highlight(bool isSelected, bool isHovered)
        {
            if (selected == isSelected && hovered == isHovered) return;
            if (selected != isSelected)
                NameLabel.TextDecorations = isSelected ? TextDecorations.Underline : null;
            selected = isSelected;
            hovered = isHovered;
            NameLabel.Foreground = selected && SystemParameters.HighContrast
                ? SystemColors.HighlightTextBrush : selected || hovered ? LitText : IdleText;
            Lighting.SetLevel((selected ? 2 : 0) + (hovered ? 1 : 0));
            RefreshLight();
            if (!hovered) pressed = false;
            UpdateScale();
        }

        internal void RefreshLight()
        {
            Picture.Effect = Lighting.HoverShadow(label: false);
            NameLabel.Effect = Lighting.HoverShadow(label: true);
        }

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonDown(e);
            pressed = true;
            UpdateScale();
        }

        protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonUp(e);
            EndPress();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            EndPress();
        }

        void EndPress()
        {
            if (!pressed) return;
            pressed = false;
            UpdateScale();
        }

        void UpdateScale()
        {
            var animate = VividMotion.GetEnabled(this) && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
            var scale = pressed ? .975 : hovered ? 1.015 : 1;
            VividMotion.ScaleArtwork(Artwork, animate ? scale : 1, animate);
        }
    }

    Border FileBackdrop(FileEntry entry, double size)
    {
        var style = prefs.TileStyle;
        var (primary, _, core) = AfterglowFamily.Colors(style);
        var layers = new Grid { Background = Brushes.Transparent };
        var art = new Grid { Margin = new Thickness(5, 7, 5, 6), IsHitTestVisible = false };
        var picture = new Image { Source = MaterialFace(style, entry.Folder, alternate: AlternateFace(entry)), Stretch = Stretch.Fill };
        art.Children.Add(picture);
        var extension = entry.Folder ? null : ExtensionMark(entry.Path, size, false, style);
        if (extension != null) art.Children.Add(extension);
        var lighting = new NeonTileLighting(style, entry.Folder);
        Panel.SetZIndex(lighting, 1);
        art.Children.Add(lighting);
        layers.Children.Add(art);

        var footer = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(size * (style == TileStyles.SmokedViolet ? .15 : .11), 0, size * .09, Math.Max(15, size * .135)),
            IsHitTestVisible = false
        };
        var labelColor = Blend(Colors.White, core, .28, 255).ToString();
        var hoverColor = Blend(Colors.White, primary, .13, 255).ToString();
        Brush idleText = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : ThemeColors.TextBrush(labelColor, labelColor);
        Brush litText = SystemParameters.HighContrast ? SystemColors.HotTrackBrush : ThemeColors.TextBrush(hoverColor, hoverColor);
        var title = Text(entry.Name, 13, idleText, FontWeights.SemiBold);
        title.TextWrapping = TextWrapping.Wrap;
        title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        title.LineHeight = Math.Max(15, title.FontSize * 1.22);
        title.MaxHeight = title.LineHeight * 2;
        title.ToolTip = entry.Name;
        var note = Text(entry.Folder ? "…" : SizeText(entry.Bytes), 11, ThemeColors.TextBrush("#ECEDF3"));
        footer.Children.Add(title);
        footer.Children.Add(note);
        layers.Children.Add(footer);
        if (entry.Folder) BindFolderMetrics(footer, entry, note);

        var frame = new MaterialTile
        {
            Child = layers, Artwork = art, Picture = picture, Lighting = lighting, NameLabel = title,
            IdleText = idleText, LitText = litText, Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(9)
        };
        ResolveArtwork(entry, frame, false, (source, _) =>
        {
            if (entry.Folder) { ShowFolderCover(art, style, source, Stretch.Fill); return; }
            // Keep the embedded logo's alpha silhouette and natural proportions; reserve its own caption area.
            if (extension != null) art.Children.Remove(extension);
            lighting.UseLogo();
            picture.Source = source;
            frame.RefreshLight();
            picture.Stretch = Stretch.Uniform;
            art.Margin = new Thickness(4, 2, 4, Math.Min(size * .46, footer.ActualHeight + 8));
            footer.HorizontalAlignment = HorizontalAlignment.Center;
            footer.Margin = new Thickness(3, 0, 3, 2);
            title.TextAlignment = note.TextAlignment = TextAlignment.Center;
        });
        frame.SetResourceReference(VividMotion.EnabledProperty, "FylrAnimateHighlights");
        return frame;
    }

    static FrameworkElement ExtensionMark(string path, double size, bool compact, string style)
    {
        var extension = FileExtensionLabel(path);
        var mark = new TextBlock
        {
            Text = extension.Length == 0 ? "···" : "." + extension, FontSize = 24,
            FontFamily = new FontFamily("Segoe UI"), FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Blend(Colors.White, AfterglowFamily.Colors(style).Core, .42, 255)),
            TextAlignment = TextAlignment.Center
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

    static ImageSource? ReadIconImage(string path)
    {
        // The Shell can decode some old or mixed-frame ICOs that WIC rejects.
        return Bitmap(path, 384, true) ?? (HasExtension(path, ".ico") ? Native.ExtractIcon(path, 0) : null);
    }

    static ImageSource? ReadFolderResource(string directory, FolderIconReference reference, ref bool allowShell)
    {
        try
        {
            var value = Environment.ExpandEnvironmentVariables(reference.File);
            if (string.IsNullOrWhiteSpace(value)) return null;
            var path = Path.GetFullPath(value, directory);
            if (Path.GetPathRoot(path) is { } root && root.StartsWith(@"\\", StringComparison.Ordinal) &&
                !string.Equals(root, Path.GetPathRoot(directory), StringComparison.OrdinalIgnoreCase))
            {
                // Do not let an untrusted local folder initiate authentication against a different share.
                allowShell = false;
                return null;
            }
            if (!File.Exists(path)) return null;
            if (IsImage(path)) return ReadIconImage(path);
            if (HasExtension(path, ".dll") || HasExtension(path, ".exe") || HasExtension(path, ".icl") ||
                HasExtension(path, ".cpl")) return Native.ExtractIcon(path, reference.Index);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }

    static ImageSource? ReadWindowsFolderIcon(string path)
    {
        var config = Path.Combine(path, "desktop.ini");
        bool hasConfig = File.Exists(config), allowShell = true;
        if (hasConfig)
        {
            try
            {
                foreach (var reference in FolderIconFile.Read(config))
                    if (ReadFolderResource(path, reference, ref allowShell) is { } image) return image;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }

        // Explorer uses the read-only/system bits for customized folders. Unmarked, ordinary
        // folders keep the Fylr material without starting Shell extraction for every row.
        try
        {
            if (allowShell && (hasConfig || (File.GetAttributes(path) &
                (FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) &&
                Native.CustomFolderIcon(path) is { } shell) return shell;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }

        // Icon generators can leave the cover inside the folder, even when desktop.ini was not copied.
        // Probe only the named covers. Never enumerate a potentially large directory or select unrelated icons.
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        ImageSource? Cover(string file)
        {
            var full = Path.Combine(path, file);
            return File.Exists(full) ? ReadIconImage(full) : null;
        }
        return Cover("folder.ico") ?? Cover(".folder.ico") ??
            (name.Length > 0 && !name.Equals("folder", StringComparison.OrdinalIgnoreCase) &&
                !name.Equals(".folder", StringComparison.OrdinalIgnoreCase) ? Cover(name + ".ico") : null);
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
