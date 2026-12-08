using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed class DriveCapacityCard : Border
    {
        internal Border? InteractionWash;
        internal Brush? FinishEdge;
        internal bool HighContrast;
    }

    sealed record DriveCardLayout(double Width, double Height, double Icon, double Title, double Rail);

    static DriveCardLayout? LargerDriveCardLayout(string layout) => layout switch
    {
        "Small icons" => new(264, 86, 34, 13, 6),
        "Medium icons" => new(288, 100, 42, 14, 6),
        "Large icons" => new(332, 124, 56, 15, 7),
        "Extra large icons" => new(410, 156, 76, 17, 7),
        "Content" => new(double.NaN, 98, 42, 14, 6),
        _ => null
    };

    // Fixed preferred card widths are what lets the panel drop a column rather
    // than shrink every card. Only a pane narrower than one card caps its width.
    sealed class DriveCardWrapPanel : WrapPanel
    {
        public DriveCardWrapPanel() { }

        protected override Size MeasureOverride(Size constraint)
        {
            foreach (UIElement child in InternalChildren)
            {
                if (child is DriveCapacityCard card) CapDriveCardWidth(card, constraint.Width);
                else if (child is PickerListItem picker) picker.CapDriveTileWidth(constraint.Width);
            }
            return base.MeasureOverride(constraint);
        }
    }

    static void CapDriveCardWidth(DriveCapacityCard card, double width)
    {
        var cap = Math.Max(0, width - card.Margin.Left - card.Margin.Right);
        if (!card.MaxWidth.Equals(cap)) card.MaxWidth = cap;
    }

    static Color DriveCapacityColor(double ratio) => ratio switch
    {
        >= .95 => Color.FromRgb(226, 101, 99),
        >= .85 => Color.FromRgb(215, 165, 76),
        _ => Color.FromRgb(106, 161, 223)
    };

    static double DriveUsedRatio(long total, long free) => total > 0 ? Math.Clamp((double)(total - free) / total, 0, 1) : 0;

    static Brush DriveIconTone(string path) => string.Equals(Path.GetPathRoot(Environment.SystemDirectory), path,
        StringComparison.OrdinalIgnoreCase) ? BrushOf("#60B4E9") : BrushOf("#A2B7D5");

    FrameworkElement DriveTileGraphic(string path, double size)
    {
        if (FollowsWindowsAppearance) return WindowsItemGraphic(path, size, folder: true);
        if (SystemParameters.HighContrast) return Glyph("\uEDA2", size * .9, SystemColors.WindowTextBrush);
        if (FindPresetIcon(path, false, Math.Max(48, (int)size)) is { } custom)
            return new Image { Source = custom, Width = size, Height = size, Stretch = Stretch.Uniform };
        var drive = drives.Find(item => string.Equals(item.Name, path, StringComparison.OrdinalIgnoreCase));
        return NavigationArtwork.Place(drive == null ? "\uEDA2" : SidebarDriveGlyph(drive), path, size, folder: false, drive: true);
    }

    string? ActivePartitionStyle => FollowsWindowsAppearance ? prefs.WindowsPartitionStyle : prefs.PartitionStyle;

    FrameworkElement DriveCapacityBar(long total, long free, double height = 5, bool bottomEdge = false)
        => CreateDriveCapacityRail(total, free, height, bottomEdge, bottomEdge ? ActivePartitionStyle : null,
            SurfaceBrush("#384050", "#AD2C3545"), SystemParameters.HighContrast);

    internal static Grid CreateDriveCapacityRail(long total, long free, double height, bool bottomEdge,
        string? style, Brush housing, bool highContrast)
    {
        var ratio = DriveUsedRatio(total, free);
        var finish = highContrast || style == null ? null : DriveRailFinish.For(style);
        var reflection = ratio > 0 ? finish?.ReflectionHeight ?? 0 : 0;
        var (railHeight, inset) = finish?.TrackLayout(height) ?? (height, new Thickness(0, bottomEdge ? 0 : 4, 0, 0));
        var track = new Grid
        {
            Height = railHeight + reflection,
            Margin = inset,
            SnapsToDevicePixels = true,
            ClipToBounds = true
        };
        track.RowDefinitions.Add(new RowDefinition { Height = new GridLength(reflection) });
        track.RowDefinitions.Add(new RowDefinition());
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - ratio, GridUnitType.Star) });
        var curve = new CornerRadius(bottomEdge ? 0 : height / 2);
        var baseCoat = new Border
        {
            Background = highContrast ? SystemColors.WindowBrush : housing,
            BorderBrush = highContrast ? SystemColors.WindowTextBrush : Clear,
            BorderThickness = new Thickness(highContrast ? 1 : 0), CornerRadius = curve
        };
        Grid.SetColumnSpan(baseCoat, 2);
        At(track, baseCoat, 1, 0);
        Border? fill = null;
        FrameworkElement? detail = null;
        if (ratio > 0)
        {
            var tone = DriveCapacityColor(ratio);
            fill = new Border
            {
                Background = highContrast ? SystemColors.HighlightBrush : finish?.Coat(tone) ?? new SolidColorBrush(tone),
                ClipToBounds = true,
                CornerRadius = bottomEdge && ratio < 1 ? new CornerRadius(0, 2, 2, 0) : curve
            };
            At(track, fill, 1, 0);
            if (finish != null)
            {
                At(track, finish.Reflection(tone), 0, 0);
                if ((detail = finish.CreateDetail(tone)) != null) At(track, detail, 1, 0);
            }
        }
        if (finish != null && finish.Detail != DriveRailFinish.Pattern.None)
        {
            baseCoat.SizeChanged += (_, e) =>
            {
                baseCoat.Clip = finish.TrackShape(e.NewSize, filling: false);
                if (fill == null) return;
                var shape = finish.TrackShape(e.NewSize, filling: true);
                fill.Clip = shape;
                if (detail != null) detail.Clip = shape;
            };
        }
        AutomationProperties.SetName(track, total > 0 ? $"{ratio:P0} used" : "Storage information unavailable");
        return track;
    }

    DriveCapacityCard BuildDriveCapacityCard(FileEntry entry, bool selectable = false, DriveCardLayout? layout = null)
    {
        var drive = drives.Find(item => string.Equals(item.Name, entry.Path, StringComparison.OrdinalIgnoreCase));
        var (total, free) = Space(drive);
        var ratio = DriveUsedRatio(total, free);
        var content = new DockPanel { VerticalAlignment = VerticalAlignment.Stretch };
        var rail = DriveCapacityBar(total, free, height: layout?.Rail ?? 5, bottomEdge: true);
        AutomationProperties.SetAutomationId(rail, "FylrDriveCapacityRail");
        Put(content, rail, Dock.Bottom);

        var iconSize = layout?.Icon ?? 30;
        var icon = DriveTileGraphic(entry.Path, iconSize);
        var titleRow = Horizontal();
        if (total > 0)
        {
            var used = Text($"{ratio:P0}", 11, Muted, FontWeights.SemiBold);
            used.Margin = new Thickness(5, 0, 0, 0);
            used.ToolTip = $"{ratio:P0} used";
            Put(titleRow, used, Dock.Right);
        }
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = Text(entry.Name, layout?.Title ?? 12, Ink, FontWeights.SemiBold);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        Put(titleRow, name);
        labels.Children.Add(titleRow);
        var size = Text(total > 0 ? $"{SizeText(free)} free of {SizeText(total)}" : "Storage information unavailable",
            layout == null ? 10.5 : 11.5, Muted);
        size.TextTrimming = TextTrimming.CharacterEllipsis;
        size.ToolTip = size.Text;
        labels.Children.Add(size);
        var checks = selectable && prefs.ShowItemCheckBoxes;
        if (layout == null)
        {
            var row = Horizontal();
            row.VerticalAlignment = VerticalAlignment.Center;
            row.Margin = new Thickness(checks ? 21 : 9, 4, 9, 3);
            icon.Margin = new Thickness(0, 0, 8, 0);
            Put(row, icon);
            Put(row, labels);
            Put(content, row);
        }
        else
        {
            var row = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(checks ? 23 : 12, 6, 12, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.25, GridUnitType.Star), MaxWidth = iconSize + 10 });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.75, GridUnitType.Star) });
            var scaledArtwork = new Viewbox
            {
                Child = icon, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                MaxHeight = iconSize, Margin = new Thickness(0, 0, 8, 0)
            };
            At(row, scaledArtwork, 0, 0);
            At(row, labels, 0, 1);
            name.ToolTip = entry.Name;
            WrapDriveCaption(name, layout.Title);
            WrapDriveCaption(size, 11.5);
            Put(content, row);
        }
        var frame = CreateDriveCardFrame(content, ActivePartitionStyle, SystemParameters.HighContrast);
        UseItemAccent(frame, icon, DriveIconTone(entry.Path));
        return frame;

        void WrapDriveCaption(TextBlock label, double fontSize)
        {
            label.TextWrapping = TextWrapping.Wrap;
            label.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            label.LineHeight = Math.Ceiling(fontSize * 1.3 * AppTypography.NormalizeScale(prefs.FontScale) / 100d);
            label.MaxHeight = label.LineHeight * 2;
        }
    }

    DriveCapacityCard CreateDriveCardFrame(FrameworkElement content, string? style, bool highContrast)
    {
        var light = FollowsWindowsAppearance ? WindowsAppearance.Light : ModernDesign.Active && ModernDesign.Light;
        var finish = !highContrast && style != null ? DriveRailFinish.For(style).Card(light) : null;
        var radius = finish?.Radius ?? 8;
        var card = new DriveCapacityCard
        {
            Child = content, CornerRadius = new CornerRadius(radius), BorderThickness = finish?.Border ?? new Thickness(1),
            SnapsToDevicePixels = true, UseLayoutRounding = true, HighContrast = highContrast
        };
        if (finish != null)
        {
            var face = new Grid { Background = finish.Face };
            var wash = new Border { IsHitTestVisible = false };
            face.Children.Add(finish.Specular);
            face.Children.Add(wash);
            card.Child = face;
            face.Children.Add(content);
            card.InteractionWash = wash;
            card.FinishEdge = finish.Edge;
            card.SetResourceReference(Border.BackgroundProperty, "HomeDriveFill");
        }
        card.SizeChanged += (_, args) => card.Clip = new RectangleGeometry(new Rect(args.NewSize), radius, radius);
        PaintDriveCapacityCard(card, selected: false, hovered: false);
        return card;
    }

    static void PaintDriveCapacityCard(DriveCapacityCard card, bool selected, bool hovered)
    {
        if (ItemAccents.TryGetValue(card, out var accent))
            (accent.Selected, accent.Hovered) = (selected, hovered);
        if (card.InteractionWash is { } wash)
        {
            if (selected || hovered)
            {
                ApplyItemAccent(card, wash, selected);
                wash.Opacity = accent == null ? selected ? .60 : .38 : 1;
            }
            else
            {
                wash.ClearValue(Border.BackgroundProperty);
                card.BorderBrush = card.FinishEdge;
            }
        }
        else if (selected || hovered)
        {
            ApplyItemAccent(card, card, selected);
        }
        else if (card.HighContrast || SystemParameters.HighContrast)
        {
            card.Background = SystemColors.WindowBrush;
            card.BorderBrush = SystemColors.WindowTextBrush;
        }
        else
        {
            card.SetResourceReference(Border.BackgroundProperty, "HomeDriveFill");
            card.SetResourceReference(Border.BorderBrushProperty, WindowsAppearance.Active ? "FylrChromeEdge" : "FylrTileCardEdge");
        }
    }
}
