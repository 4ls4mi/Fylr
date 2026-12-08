using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed class DriveCapacityCard : Border { }

    static Color DriveCapacityColor(double ratio) => ratio switch
    {
        >= .95 => Color.FromRgb(226, 101, 99),
        >= .85 => Color.FromRgb(215, 165, 76),
        _ => Color.FromRgb(106, 161, 223)
    };

    static double DriveUsedRatio(long total, long free) => total > 0 ? Math.Clamp((double)(total - free) / total, 0, 1) : 0;

    FrameworkElement DriveCapacityBar(long total, long free, double height = 5, bool bottomEdge = false)
    {
        var ratio = DriveUsedRatio(total, free);
        var contrast = SystemParameters.HighContrast;
        var reflection = bottomEdge && !contrast && !FollowsWindowsAppearance && prefs.VividHighlights && ratio > 0 ? 7d : 0;
        var track = new Grid
        {
            Height = height + reflection,
            Margin = new Thickness(0, bottomEdge ? 0 : 4, 0, 0),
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
            Background = contrast ? SystemColors.WindowBrush : SurfaceBrush("#384050", "#AD2C3545"),
            BorderBrush = contrast ? SystemColors.WindowTextBrush : Clear,
            BorderThickness = new Thickness(contrast ? 1 : 0), CornerRadius = curve
        };
        Grid.SetColumnSpan(baseCoat, 2);
        At(track, baseCoat, 1, 0);
        if (ratio > 0)
        {
            var tone = DriveCapacityColor(ratio);
            var fill = new Border
            {
                Background = contrast ? SystemColors.HighlightBrush : reflection > 0 ? DriveRailFinish(tone) : new SolidColorBrush(tone),
                CornerRadius = bottomEdge && ratio < 1 ? new CornerRadius(0, 2, 2, 0) : curve
            };
            At(track, fill, 1, 0);
            if (reflection > 0) At(track, DriveRailReflection(tone), 0, 0);
        }
        AutomationProperties.SetName(track, total > 0 ? $"{ratio:P0} used" : "Storage information unavailable");
        return track;
    }

    static Brush DriveRailFinish(Color tone)
    {
        var finish = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
            GradientStops =
            [
                new(Blend(tone, Colors.White, .18, 255), 0),
                new(Blend(tone, Colors.White, .58, 255), .18),
                new(tone, .48),
                new(tone, .70),
                new(Blend(tone, Colors.Black, .35, 255), 1)
            ]
        };
        finish.Freeze();
        return finish;
    }

    static Grid DriveRailReflection(Color tone)
    {
        Color Light(byte alpha) => Blend(tone, Colors.White, .18, alpha);
        var bounce = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
            GradientStops = [new(Light(0), 0), new(Light(9), .48), new(Light(26), .77), new(Light(76), 1)]
        };
        var endReflection = new RadialGradientBrush
        {
            Center = new Point(.82, 1), GradientOrigin = new Point(.82, 1), RadiusX = .67, RadiusY = .92,
            GradientStops = [new(Light(75), 0), new(Light(22), .52), new(Light(0), 1)]
        };
        bounce.Freeze();
        endReflection.Freeze();

        // Clip the specular reflection to the used column even when the rail is only a few pixels wide.
        var strip = new Grid { Background = bounce, ClipToBounds = true, IsHitTestVisible = false };
        strip.Children.Add(new Border { Background = endReflection, Width = 21, HorizontalAlignment = HorizontalAlignment.Right });
        return strip;
    }

    DriveCapacityCard BuildDriveCapacityCard(FileEntry entry, bool selectable = false)
    {
        var drive = drives.Find(item => string.Equals(item.Name, entry.Path, StringComparison.OrdinalIgnoreCase));
        var (total, free) = Space(drive);
        var ratio = DriveUsedRatio(total, free);
        var content = new DockPanel { VerticalAlignment = VerticalAlignment.Stretch };
        Put(content, DriveCapacityBar(total, free, height: 5, bottomEdge: true), Dock.Bottom);

        var row = Horizontal();
        row.VerticalAlignment = VerticalAlignment.Center;
        row.Margin = new Thickness(selectable && prefs.ShowItemCheckBoxes ? 21 : 9, 4, 9, 3);
        FrameworkElement icon = FollowsWindowsAppearance ? WindowsItemGraphic(entry.Path, 30, folder: true)
            : FindPresetIcon(entry.Path, false, 48) is { } custom ? new Image { Source = custom, Width = 30, Height = 30, Stretch = Stretch.Uniform }
            : Glyph("\uEDA2", 27, Muted);
        icon.Margin = new Thickness(0, 0, 8, 0);
        Put(row, icon);
        var titleRow = Horizontal();
        if (total > 0)
        {
            var used = Text($"{ratio:P0}", 11, Muted, FontWeights.SemiBold);
            used.Margin = new Thickness(5, 0, 0, 0);
            used.ToolTip = $"{ratio:P0} used";
            Put(titleRow, used, Dock.Right);
        }
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = Text(entry.Name, 12, Ink, FontWeights.SemiBold);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        Put(titleRow, name);
        labels.Children.Add(titleRow);
        var size = Text(total > 0 ? $"{SizeText(free)} free of {SizeText(total)}" : "Storage information unavailable", 10.5, Muted);
        size.TextTrimming = TextTrimming.CharacterEllipsis;
        size.ToolTip = size.Text;
        labels.Children.Add(size);
        Put(row, labels);
        Put(content, row);
        const double radius = 8;
        var card = new DriveCapacityCard
        {
            Child = content, CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true, UseLayoutRounding = true
        };
        card.SizeChanged += (_, args) => card.Clip = new RectangleGeometry(new Rect(args.NewSize), radius, radius);
        PaintDriveCapacityCard(card, selected: false, hovered: false);
        return card;
    }

    static void PaintDriveCapacityCard(DriveCapacityCard card, bool selected, bool hovered)
    {
        if (selected || hovered)
        {
            card.SetResourceReference(Border.BackgroundProperty, selected ? "FylrItemSelected" : "FylrItemHover");
            card.SetResourceReference(Border.BorderBrushProperty, selected ? "FylrItemSelectedEdge" : "FylrItemHoverEdge");
        }
        else if (SystemParameters.HighContrast)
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
