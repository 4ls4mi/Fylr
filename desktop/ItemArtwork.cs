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
    static readonly Geometry SoftFolder = ArtworkGeometry("M 2,18 Q 2,9 12,9 H 32 Q 36,9 39,13 L 44,18 H 88 Q 98,18 98,29 V 88 Q 98,96 89,96 H 11 Q 2,96 2,87 Z");
    static readonly Geometry InkFolder = ArtworkGeometry("M 2,16 Q 2,8 10,8 H 31 L 40,18 H 89 Q 98,18 98,27 V 87 Q 98,96 89,96 H 11 Q 2,96 2,87 Z");
    static readonly Geometry GlassPocket = ArtworkGeometry("M 2,43 Q 2,33 14,33 H 86 Q 95,33 98,25 V 98 H 2 Z");
    static readonly Geometry InkPocket = ArtworkGeometry("M 2,51 Q 10,25 32,28 L 81,28 Q 95,28 98,23 V 98 H 2 Z");
    static readonly Geometry VioletPocket = ArtworkGeometry("M 2,44 Q 2,32 14,32 H 74 Q 87,32 98,20 V 98 H 2 Z");
    static readonly Geometry GlassReflection = ArtworkGeometry("M 0,5 H 100 V 26 C 67,25 56,66 0,80 Z");
    static readonly Geometry PaperShape = ArtworkGeometry("M 11,3 H 65 L 90,28 V 89 Q 90,97 82,97 H 11 Q 4,97 4,90 V 11 Q 4,3 11,3 Z");
    static readonly Geometry PaperFold = ArtworkGeometry("M 65,3 V 22 Q 65,29 72,29 H 90 Z");
    static readonly Geometry VioletFacet = ArtworkGeometry("M 73,96 L 98,71 V 96 Z");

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
        var silhouette = TileSilhouette(style, folder);
        var surface = TileStyles.IsAfterglowVariant(style) ? DrawAfterglowFace(style, folder, alternate, silhouette)
            : TileStyles.IsOriginalDirection(style) ? DrawDirectionFace(style, folder, alternate, silhouette)
            : DrawClassicFace(style, folder, alternate, silhouette);
        var drawing = new DrawingImage(surface);
        drawing.Freeze();
        MaterialFaces[key] = drawing;
        return drawing;
    }

    static DrawingGroup DrawClassicFace(string style, bool folder, bool alternate, Geometry silhouette)
    {
        var ink = style == TileStyles.InkAndEnamel;
        var violet = style == TileStyles.SmokedViolet;
        var accent = ThemeColors.Parse(ink ? "#C48043" : violet ? "#926DBF" : "#35B8AB");
        var face = ThemeColors.Parse(ink ? alternate ? "#2D2624" : "#38302A" :
            violet ? alternate ? "#3B436A" : "#3E345A" :
            alternate ? "#1D4C52" : "#1C5958");
        var shadow = ThemeColors.Parse(ink ? "#151519" : violet ? "#1E1C31" : "#102B33");
        var light = ThemeColors.Parse(ink ? "#FFC28C" : violet ? "#C2B4FF" : "#86FDEE");
        var trim = ThemeColors.Parse(ink ? "#C58458" : violet ? "#9CA8F0" : "#58D9D0");
        var surface = new DrawingGroup { ClipGeometry = silhouette };
        using (var pen = surface.Open())
        {
            pen.DrawGeometry(new LinearGradientBrush(Blend(accent, face, .40, 255), shadow, 55), null, silhouette);
            if (folder)
            {
                var pocket = ink ? InkPocket : violet ? VioletPocket : GlassPocket;
                var fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(.74, 1) };
                fill.GradientStops.Add(new GradientStop(Blend(face, light, ink ? .09 : .20, 255), 0));
                fill.GradientStops.Add(new GradientStop(face, .46));
                fill.GradientStops.Add(new GradientStop(shadow, 1));
                pen.DrawGeometry(fill, new Pen(new SolidColorBrush(trim), ink ? 1.45 : .8), pocket);
                pen.DrawGeometry(new SolidColorBrush(Blend(light, accent, .5, ink ? (byte)8 : (byte)18)), null, GlassReflection);
                if (violet) pen.DrawGeometry(new SolidColorBrush(Blend(accent, light, .4, 66)), null, VioletFacet);
            }
            else
            {
                pen.DrawGeometry(new LinearGradientBrush(Blend(face, light, .20, 255), shadow, 60), null, PaperShape);
                pen.DrawGeometry(new SolidColorBrush(Blend(light, accent, .6, 15)), null, GlassReflection);
                pen.DrawGeometry(new LinearGradientBrush(light, face, 60), new Pen(new SolidColorBrush(trim), .8), PaperFold);
            }
            pen.DrawGeometry(null, new Pen(new SolidColorBrush(trim), ink ? 1.8 : 1.05), silhouette);
        }
        return surface;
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

    static Viewbox FolderStylePreview(string style, double width, double height)
    {
        var art = new Grid { Width = 100, Height = 90 };
        art.Children.Add(new Image { Source = MaterialFace(style, true), Stretch = Stretch.Fill });
        var lighting = new NeonTileLighting(style, true);
        lighting.SetLevel(1);
        art.Children.Add(lighting);
        return new Viewbox { Width = width, Height = height, Stretch = Stretch.Uniform, Child = art };
    }

    void ResolveArtwork(FileEntry entry, FrameworkElement host, bool compact, Action<ImageSource, bool> display,
        bool allowStockFallback = true, bool allowSystemArtwork = true, bool allowThumbnails = true)
    {
        // Read the mutable preferences on the dispatcher, then resolve icons only for visible items.
        prefs.Icons.TryGetValue(entry.Path, out var overridePath);
        string? extensionOverride = null;
        if (!entry.Folder)
            prefs.Icons.TryGetValue("ext:" + Path.GetExtension(entry.Path).ToLowerInvariant(), out extensionOverride);
        var stockFallback = compact && allowStockFallback && (entry.Folder ? prefs.WindowsFolderIcons : prefs.WindowsFileIcons);

        LoadItemInViewport(host, async () =>
        {
            Task<ImageSource?> CachedFileImage(string path) => systemIcons.Get("override:" + path,
                () => PreviewWork<ImageSource?>(() => ReadIconImage(path)));

            ImageSource? picture = null;
            if (!string.IsNullOrEmpty(overridePath)) picture = await CachedFileImage(overridePath);
            if (picture == null && !string.IsNullOrEmpty(extensionOverride)) picture = await CachedFileImage(extensionOverride);
            if (picture == null && allowSystemArtwork && !entry.Folder && HasExtension(entry.Path, ".ico"))
                picture = await CachedFileImage(entry.Path);
            if (picture == null && allowThumbnails && !entry.Folder && HasContentThumbnail(entry.Path))
                picture = await systemIcons.Get("thumb:" + entry.Path, () => PreviewWork(() => ReadContentThumbnail(entry.Path)));
            if (picture == null && allowSystemArtwork)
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

    // Pictures, videos and PDFs show their own content in tiles, like Windows Explorer's large icon views.
    static bool HasContentThumbnail(string path) => (IsImage(path) && !HasExtension(path, ".ico")) || IsVideo(path) || HasExtension(path, ".pdf");

    static ImageSource? ReadContentThumbnail(string path)
    {
        try
        {
            if (IsImage(path) && Bitmap(path, 256, true) is { } decoded) return decoded;
            return Native.Thumbnail(path, 256);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    static ImageSource? ReadNativeFileLogo(string path)
    {
        // Some executable resources do not register a distinct shell image-list index.
        if (HasExtension(path, ".exe") && Native.ExtractIcon(path, 0) is { } embedded) return embedded;
        return Native.HasGenericFileIcon(path) ? null : Native.SystemIcon(path, 256);
    }

    FrameworkElement CompactEntryGraphic(FileEntry entry, double size, bool themeConsistentSmallView = false, bool thumbnails = false)
    {
        if (FollowsWindowsAppearance)
        {
            var image = WindowsItemGraphic(entry.Path, size, entry.Folder, thumbnails);
            FadeHiddenArtwork(image, entry.Hidden);
            return image;
        }
        var style = prefs.TileStyle;
        var host = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        FadeHiddenArtwork(host, entry.Hidden);
        var graphic = new Image { Source = MaterialFace(style, entry.Folder, alternate: AlternateFace(entry)), Stretch = Stretch.Uniform };
        host.Children.Add(graphic);
        if (!entry.Folder) host.Children.Add(ExtensionMark(entry.Path, size, true, style));
        ResolveArtwork(entry, host, true, (picture, stock) =>
        {
            if (host.Children.Count > 1) host.Children.RemoveAt(1);
            if (entry.Folder && !stock) ShowFolderCover(host, style, picture, Stretch.Uniform);
            else graphic.Source = picture;
            if (!SystemParameters.HighContrast)
                IconAccent.Set(host, IconAccent.ForImage(picture, IconAccent.ForVisual(graphic, Colors.Silver)));
        }, allowStockFallback: !themeConsistentSmallView, allowSystemArtwork: !themeConsistentSmallView ||
            HasExtension(entry.Path, ".exe") || HasExtension(entry.Path, ".lnk"), allowThumbnails: thumbnails);
        return host;
    }

    FrameworkElement WindowsItemGraphic(string path, double size, bool folder, bool thumbnails = false, bool defer = true)
    {
        var image = new Image { Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        int pixels = Math.Clamp((int)Math.Ceiling(size * Native.SystemDpiScale), 16, 256);
        if (defer) LoadItemInViewport(image, Load);
        else _ = CompleteAuxiliaryArtwork(Load);
        return image;

        async Task Load()
        {
            var key = $"shell:{pixels}:{thumbnails}:{path}";
            // Freeze on the worker thread: an unfrozen shell bitmap belongs to that thread and cannot be shown in the window.
            Task<ImageSource?> Read() => systemIcons.Get(key, () => PreviewWork<ImageSource?>(() =>
                Frozen((thumbnails && pixels >= 48 ? Native.Thumbnail(path, pixels) : null) ??
                Native.SystemIcon(path, pixels) ?? (folder ? Native.StockFolderIcon() : null))));
            var picture = await Read();
            // The shell lookup fails now and then while many icons load at once (Quick access folders came up blank);
            // forget the empty result and ask once more.
            if (picture == null)
            {
                systemIcons.Remove(key);
                await Task.Delay(250);
                picture = await Read();
            }
            // Sidebar and tab icons can be requested before the window's dispatcher context exists, so the
            // continuation may land on a worker thread; set the picture on the image's own thread.
            void Show()
            {
                image.Source = picture;
                if (picture != null && !SystemParameters.HighContrast)
                    IconAccent.Set(image, IconAccent.ForImage(picture, WindowsAppearance.Active ? WindowsAppearance.Accent : Color.FromRgb(137, 187, 232)));
            }
            if (image.Dispatcher.CheckAccess()) Show();
            else await image.Dispatcher.InvokeAsync(Show);
        }
    }

    static ImageSource? Frozen(ImageSource? picture)
    {
        if (picture is { IsFrozen: false, CanFreeze: true }) picture.Freeze();
        return picture;
    }

    static async Task CompleteAuxiliaryArtwork(Func<Task> load)
    {
        try { await load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException) { }
    }

    sealed class MaterialTile : Border
    {
        internal required FrameworkElement Artwork { get; init; }
        internal required Image Picture { get; init; }
        internal required NeonTileLighting Lighting { get; init; }
        internal required TextBlock NameLabel { get; init; }
        internal required Brush IdleText { get; init; }
        internal required Brush LitText { get; init; }
        internal bool UnderlineSelection { get; init; } = true;
        internal bool ArtworkHighlights { get; init; }
        bool selected, hovered, pressed;

        internal void Highlight(bool isSelected, bool isHovered)
        {
            if (selected == isSelected && hovered == isHovered) return;
            if (UnderlineSelection && selected != isSelected)
                NameLabel.TextDecorations = isSelected ? TextDecorations.Underline : null;
            selected = isSelected;
            hovered = isHovered;
            NameLabel.Foreground = selected && SystemParameters.HighContrast
                ? SystemColors.HighlightTextBrush : selected || hovered ? LitText : IdleText;
            if (ArtworkHighlights) Lighting.SetLevel((selected ? 2 : 0) + (hovered ? 1 : 0));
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

    // An icon-view item: the artwork at exactly the Explorer icon size, centred, with only the name below it.
    // Icon-view names are limited to two lines so a long name does not open a gap under its whole row. A name that
    // does not fit keeps its start and its ending (with the extension) around a "…"; pointing at it shows it in full.
    static string ShortName(string name, double cellWidth)
    {
        var capacity = 2 * Math.Max(6, (int)((cellWidth - 14) / 7.2));
        if (name.Length <= capacity) return name;
        var extension = Path.GetExtension(name).Length;
        var tail = Math.Min(Math.Max(extension + 5, capacity / 3), capacity - 6);
        return name[..(capacity - tail - 1)].TrimEnd() + "…" + name[^tail..];
    }

    Border FileBackdrop(FileEntry entry, double cellWidth, double iconSize)
    {
        var style = prefs.TileStyle;
        var palette = TileStyles.Palette(style);
        var layers = new Grid { Background = Brushes.Transparent };
        layers.RowDefinitions.Add(new RowDefinition { Height = new GridLength(iconSize + 5) });
        layers.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var art = new Grid
        {
            Width = iconSize, Height = iconSize, Margin = new Thickness(0, 3, 0, 2),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false
        };
        FadeHiddenArtwork(art, entry.Hidden);
        var picture = new Image { Source = MaterialFace(style, entry.Folder, alternate: AlternateFace(entry)), Stretch = Stretch.Fill };
        art.Children.Add(picture);
        var extension = entry.Folder ? null : ExtensionMark(entry.Path, iconSize, false, style);
        if (extension != null) art.Children.Add(extension);
        var lighting = new NeonTileLighting(style, entry.Folder);
        Panel.SetZIndex(lighting, 1);
        art.Children.Add(lighting);
        layers.Children.Add(art);

        var (margin, labelColor, hoverColor, hoverAccent) = CaptionStyle(style, palette, iconSize);
        var footer = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(3, 0, 3, 3), IsHitTestVisible = false };
        Brush idleText = entry.Hidden ? HiddenItemForeground :
            SystemParameters.HighContrast ? SystemColors.WindowTextBrush : ThemeColors.TextBrush(labelColor, labelColor);
        Brush litText = SystemParameters.HighContrast ? SystemColors.HotTrackBrush :
            entry.Hidden ? HiddenItemForeground : ThemeColors.TextBrush(hoverAccent, hoverColor);
        // 9 pt (12 DIP) like Explorer; long names wrap onto as many lines as they need.
        var shortName = ShortName(DisplayFileName(entry), cellWidth);
        var title = Text(Breakable(shortName), 12, idleText, FontWeights.SemiBold);
        title.Tag = NameTag;
        title.TextWrapping = TextWrapping.Wrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.MaxHeight = 32;
        title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        title.LineHeight = 16;
        footer.Children.Add(title);
        // Size under the name: a file's size, or a folder's total once it has been measured.
        var note = Text(entry.Folder ? "…" : SizeText(entry.Bytes), 11, ThemeColors.TextBrush(labelColor, labelColor));
        note.TextAlignment = TextAlignment.Center;
        note.Opacity = .8;
        footer.Children.Add(note);
        if (entry.Folder) BindFolderMetrics(footer, entry, note);
        Grid.SetRow(footer, 1);
        title.TextAlignment = TextAlignment.Center;
        layers.Children.Add(footer);

        var frame = new MaterialTile
        {
            Child = layers, Artwork = art, Picture = picture, Lighting = lighting, NameLabel = title,
            IdleText = idleText, LitText = litText, ArtworkHighlights = prefs.Material != "Graphite", Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(9)
        };
        ResolveArtwork(entry, frame, false, (source, _) =>
        {
            Color? tone = null;
            if (!SystemParameters.HighContrast)
            {
                tone = IconAccent.ForImage(source, IconAccent.ForVisual(picture, Colors.Silver));
                IconAccent.Set(art, tone.Value);
            }
            if (entry.Folder) { ShowFolderCover(art, style, source, Stretch.Fill); return; }
            // Keep the embedded logo's alpha silhouette and natural proportions inside the icon square.
            if (extension != null) art.Children.Remove(extension);
            lighting.UseLogo(tone);
            picture.Source = source;
            frame.RefreshLight();
            picture.Stretch = Stretch.Uniform;
        });
        frame.SetResourceReference(VividMotion.EnabledProperty, "FylrAnimateHighlights");
        return frame;
    }

    static (Thickness Margin, string Idle, string Hover, string Accent) CaptionStyle(string style, TileStyles.Colors palette, double size)
    {
        if (TileStyles.IsAfterglowVariant(style))
        {
            var (primary, _, core) = AfterglowFamily.Colors(style);
            var flare = TileStyles.GeometryKey(style) == TileStyles.SmokedViolet;
            var hover = Blend(Colors.White, primary, .13, 255).ToString();
            return (new Thickness(size * (flare ? .15 : .11), 0, size * .09, Math.Max(15, size * .135)),
                Blend(Colors.White, core, .28, 255).ToString(), hover, hover);
        }

        string idle = Blend(Colors.White, ThemeColors.Parse(palette.Highlight), .60, 255).ToString();
        var margin = TileStyles.IsOriginalDirection(style)
            ? new Thickness(size * (style == TileStyles.Signal ? .16 : .10), 0, size * .08, Math.Max(11, size * .10))
            : new Thickness(size * .08, 0, size * .08, Math.Max(8, size * .08));
        return (margin, idle, style switch
        {
            TileStyles.Signal => "#F1FFD4",
            TileStyles.Afterglow => "#FFF2F6",
            TileStyles.Frostline => "#EAF9FF",
            TileStyles.InkAndEnamel => "#FFF0D9",
            TileStyles.SmokedViolet => "#F1E9FF",
            _ => "#E2FFF9"
        }, palette.Highlight);
    }

    static FrameworkElement ExtensionMark(string path, double size, bool compact, string style)
    {
        var extension = FileExtensionLabel(path);
        var mark = new TextBlock
        {
            Text = extension.Length == 0 ? "···" : "." + extension, FontSize = 24,
            FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextAlignment = TextAlignment.Center
        };
        if (TileStyles.IsOriginalDirection(style))
        {
            mark.FontFamily = new FontFamily(style == TileStyles.Signal ? "Consolas" : "Segoe UI");
            mark.FontWeight = style == TileStyles.Frostline ? FontWeights.Light : FontWeights.SemiBold;
            mark.Foreground = new SolidColorBrush(ThemeColors.Parse(TileStyles.Palette(style).Highlight));
        }
        else if (TileStyles.IsAfterglowVariant(style))
        {
            mark.FontFamily = new FontFamily("Segoe UI");
            mark.Foreground = new SolidColorBrush(Blend(Colors.White, AfterglowFamily.Colors(style).Core, .42, 255));
        }
        if (SystemParameters.HighContrast) mark.Foreground = SystemColors.WindowTextBrush;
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

    internal static Color Blend(Color a, Color b, double weight, byte alpha) => Color.FromArgb(alpha,
        (byte)(a.R * (1 - weight) + b.R * weight), (byte)(a.G * (1 - weight) + b.G * weight),
        (byte)(a.B * (1 - weight) + b.B * weight));
}
