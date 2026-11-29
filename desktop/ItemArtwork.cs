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
    static readonly Geometry FrostFolder = ArtworkGeometry("M 2,16 Q 2,9 9,9 H 29 Q 33,9 36,12 L 42,17 H 89 Q 98,17 98,26 V 88 Q 98,95 91,95 H 9 Q 2,95 2,88 Z");
    static readonly Geometry SignalFolder = ArtworkGeometry("M 2,13 L 8,7 H 28 L 37,16 H 90 L 98,24 V 83 L 85,96 H 9 L 2,89 Z");
    static readonly Geometry AfterglowFolder = ArtworkGeometry("M 2,23 Q 2,9 15,9 H 29 Q 34,9 40,16 L 44,20 H 83 Q 98,20 98,36 V 76 Q 98,96 77,96 H 22 Q 2,96 2,77 Z");
    static readonly Geometry PaperShape = ArtworkGeometry("M 12,3 H 65 L 90,28 V 89 Q 90,97 82,97 H 12 Q 4,97 4,89 V 11 Q 4,3 12,3 Z");
    static readonly Geometry SignalPaper = ArtworkGeometry("M 4,10 L 11,3 H 65 L 90,28 V 84 L 77,97 H 11 L 4,90 Z");
    static readonly Geometry AfterglowPaper = ArtworkGeometry("M 17,3 H 65 L 90,28 V 76 Q 90,97 69,97 H 25 Q 4,97 4,76 V 16 Q 4,3 17,3 Z");
    static readonly Geometry PaperFold = ArtworkGeometry("M 65,3 V 22 Q 65,29 72,29 H 90 Z");
    static readonly Geometry FrostPocket = ArtworkGeometry("M 2,40 Q 2,29 13,29 H 77 Q 90,29 98,22 V 98 H 2 Z");
    static readonly Geometry SignalPocket = ArtworkGeometry("M 2,31 H 42 L 47,26 H 87 L 98,24 V 99 H 2 Z");
    static readonly Geometry AfterglowPocket = ArtworkGeometry("M 0,56 C 21,37 37,43 62,35 Q 82,30 99,25 V 98 H 0 Z");
    static readonly Geometry FrostFold = ArtworkGeometry("M 4,22 Q 28,29 57,21 L 66,17 V 25 Q 39,33 4,29 Z");
    static readonly Geometry SignalFold = ArtworkGeometry("M 10,6 H 16 V 90 L 11,95 L 6,89 V 11 Z");
    static readonly Geometry AfterglowEdge = ArtworkGeometry("M 0,77 C 24,70 55,96 99,61 V 99 H 0 Z");

    static Geometry TileSilhouette(string style, bool folder) => style switch
    {
        TileStyles.InkAndEnamel => folder ? SignalFolder : SignalPaper,
        TileStyles.SmokedViolet => folder ? AfterglowFolder : AfterglowPaper,
        _ => folder ? FrostFolder : PaperShape
    };

    static readonly Dictionary<(string Style, bool Folder, bool Alternate), DrawingImage> MaterialFaces = new();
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
        var key = (style, folder, alternate);
        if (MaterialFaces.TryGetValue(key, out var cached)) return cached;
        var signal = style == TileStyles.InkAndEnamel;
        var afterglow = style == TileStyles.SmokedViolet;
        var palette = TileStyles.Palette(style);
        var face = ThemeColors.Parse(palette.Face);
        var shadow = ThemeColors.Parse(palette.Shadow);
        var accent = ThemeColors.Parse(palette.Accent);
        var light = ThemeColors.Parse(palette.Highlight);
        var trim = ThemeColors.Parse(palette.Trim);
        if (alternate) face = Blend(face, light, .045, 255);
        var silhouette = TileSilhouette(style, folder);
        var surface = new DrawingGroup { ClipGeometry = silhouette };
        using (var dc = surface.Open())
        {
            dc.DrawGeometry(new LinearGradientBrush(Blend(face, accent, .34, 255), shadow, 85), null, silhouette);
            var panel = new LinearGradientBrush { StartPoint = new Point(.18, 0), EndPoint = new Point(.72, 1) };
            panel.GradientStops.Add(new GradientStop(Blend(face, light, signal ? .035 : .13, 255), 0));
            panel.GradientStops.Add(new GradientStop(face, .40));
            panel.GradientStops.Add(new GradientStop(shadow, .90));
            panel.GradientStops.Add(new GradientStop(Blend(shadow, accent, afterglow ? .38 : .05, 255), 1));
            var front = folder ? signal ? SignalPocket : afterglow ? AfterglowPocket : FrostPocket : silhouette;
            dc.DrawGeometry(panel, new Pen(new SolidColorBrush(Blend(trim, light, .15, signal ? (byte)85 : (byte)130)), .65), front);

            if (signal)
            {
                dc.DrawGeometry(new SolidColorBrush(Blend(face, accent, .19, 190)), null, SignalFold);
            }
            else if (afterglow)
            {
                var bloom = new LinearGradientBrush(Colors.Transparent, Blend(accent, shadow, .20, 125), 90);
                dc.DrawGeometry(bloom, null, AfterglowEdge);
            }
            else if (!folder)
            {
                dc.DrawGeometry(new SolidColorBrush(Blend(accent, light, .23, 28)), null, FrostFold);
            }
            if (!folder)
            {
                dc.DrawGeometry(new LinearGradientBrush(Blend(face, light, .38, 255), face, 68),
                    new Pen(new SolidColorBrush(Blend(trim, light, .20, 177)), .75), PaperFold);
            }
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Blend(trim, light, .03, 168)), .85), silhouette);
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
        var palette = TileStyles.Palette(style);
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
            Margin = new Thickness(size * (style == TileStyles.InkAndEnamel ? .16 : .10), 0, size * .08, Math.Max(11, size * .10)),
            IsHitTestVisible = false
        };
        var labelColor = Blend(Colors.White, ThemeColors.Parse(palette.Highlight), .60, 255).ToString();
        var hoverColor = style == TileStyles.InkAndEnamel ? "#F1FFD4" :
            style == TileStyles.SmokedViolet ? "#FFF2F6" : "#EAF9FF";
        Brush idleText = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : ThemeColors.TextBrush(labelColor, labelColor);
        Brush litText = SystemParameters.HighContrast ? SystemColors.HotTrackBrush : ThemeColors.TextBrush(palette.Highlight, hoverColor);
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
            FontFamily = new FontFamily(style == TileStyles.InkAndEnamel ? "Consolas" : "Segoe UI"),
            FontWeight = style == TileStyles.MintGlass ? FontWeights.Light : FontWeights.SemiBold,
            Foreground = new SolidColorBrush(ThemeColors.Parse(TileStyles.Palette(style).Highlight)),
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
