using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

// The finishes change the shape and strength of reflected light without changing the capacity hue.
internal sealed record DriveRailFinish(double ReflectionHeight, double ShinePosition, double ShineStrength,
    byte Scatter, double LensWidth, DriveRailFinish.Pattern Detail = DriveRailFinish.Pattern.None)
{
    internal enum Pattern { None, Pulse, Twin, Beacon, Helix, Facet, Tide, Notch, Halo, Offset }

    internal static DriveRailFinish For(string id) => id switch
    {
        PartitionStyles.Pulse => new(5, .20, .53, 53, 12, Pattern.Pulse),
        PartitionStyles.Afterglow => new(7, .32, .36, 63, 31),
        PartitionStyles.TwinRail => new(5, .15, .49, 49, 14, Pattern.Twin),
        PartitionStyles.Beacon => new(6, .23, .48, 63, 29, Pattern.Beacon),
        PartitionStyles.Helix => new(6, .20, .42, 57, 19, Pattern.Helix),
        PartitionStyles.Facet => new(5, .12, .64, 55, 13, Pattern.Facet),
        PartitionStyles.Tideglass => new(7, .25, .47, 65, 25, Pattern.Tide),
        PartitionStyles.Notch => new(5, .21, .44, 49, 16, Pattern.Notch),
        PartitionStyles.Halo => new(7, .25, .46, 67, 28, Pattern.Halo),
        PartitionStyles.Offset => new(6, .17, .48, 55, 17, Pattern.Offset),
        _ => new(7, .18, .58, 76, 21)
    };

    internal Brush Coat(Color tone) => Vertical(
        (0, Tint(tone, .18, 255)), (ShinePosition, Tint(tone, ShineStrength, 255)),
        (.48, tone), (.70, tone), (1, FylrWindow.Blend(tone, Colors.Black, .35, 255)));

    internal Grid Reflection(Color tone)
    {
        var bounce = Vertical((0, Tint(tone, .18, 0)), (.48, Tint(tone, .18, (byte)(Scatter * .12))),
            (.77, Tint(tone, .18, (byte)(Scatter * .35))), (1, Tint(tone, .18, Scatter)));
        var end = new RadialGradientBrush
        {
            Center = new Point(.82, 1), GradientOrigin = new Point(.82, 1), RadiusX = .67, RadiusY = .92,
            GradientStops = [new(Tint(tone, .18, Scatter), 0), new(Tint(tone, .18, (byte)(Scatter * .30)), .52), new(Tint(tone, .18, 0), 1)]
        };
        end.Freeze();
        // The outer grid is the same width as the used portion, including at 1% or 100%.
        var strip = new Grid { Background = bounce, ClipToBounds = true, IsHitTestVisible = false };
        strip.Children.Add(new Border { Background = end, Width = LensWidth, HorizontalAlignment = HorizontalAlignment.Right });
        return strip;
    }

    internal FrameworkElement? CreateDetail(Color tone) => Detail == Pattern.None ? null : new FinishDetail(Detail, tone);

    static Color Tint(Color tone, double amount, byte alpha) => FylrWindow.Blend(tone, Colors.White, amount, alpha);

    static LinearGradientBrush Vertical(params (double At, Color Color)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        foreach (var (at, color) in stops) brush.GradientStops.Add(new GradientStop(color, at));
        brush.Freeze();
        return brush;
    }

    sealed class FinishDetail : FrameworkElement
    {
        readonly Pattern pattern;
        readonly Pen highlight, recess;
        readonly Brush glass;

        internal FinishDetail(Pattern pattern, Color tone)
        {
            this.pattern = pattern;
            IsHitTestVisible = false;
            ClipToBounds = true;
            highlight = Stroke(Tint(tone, .73, 105), .75);
            recess = Stroke(FylrWindow.Blend(tone, Colors.Black, .59, 115), .75);
            glass = new SolidColorBrush(Tint(tone, .6, 96));
            glass.Freeze();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double width = RenderSize.Width, height = RenderSize.Height;
            if (width < 3 || height < 2) return;
            Point At(double x, double y) => new(x, height * y);
            void Line(Pen pen, double x1, double y1, double x2, double y2) =>
                dc.DrawLine(pen, At(x1, y1), At(x2, y2));

            switch (pattern)
            {
                case Pattern.Pulse:
                    for (double x = 5; x < width - 3; x += 12)
                    {
                        Line(recess, x, .16, x, .86);
                        Line(highlight, x + 1, .18, x + 1, .65);
                    }
                    break;
                case Pattern.Twin:
                    Line(recess, 1, .48, width - 1, .48);
                    Line(highlight, 1, .68, width - 2, .68);
                    break;
                case Pattern.Beacon:
                    var spot = Math.Min(10, width * .38);
                    dc.DrawEllipse(glass, null, At(width - spot - 1, .38), spot, height * .29);
                    break;
                case Pattern.Helix:
                    for (double x = 2; x < width - 6; x += 16)
                    {
                        Line(highlight, x, .77, x + 5, .18);
                        Line(recess, x + 1, .24, x + 7, .82);
                    }
                    break;
                case Pattern.Facet:
                    for (double x = 2; x < width - 7; x += 13)
                    {
                        Line(highlight, x, .70, x + 4, .20);
                        Line(highlight, x + 4, .20, x + 8, .20);
                        Line(recess, x + 4, .20, x + 8, .70);
                    }
                    break;
                case Pattern.Tide:
                    var wave = new StreamGeometry();
                    using (var path = wave.Open())
                    {
                        path.BeginFigure(At(1, .69), false, false);
                        path.BezierTo(At(width * .35, .20), At(width * .71, .18), At(width - 1, .61), true, false);
                    }
                    dc.DrawGeometry(null, highlight, wave);
                    break;
                case Pattern.Notch:
                    for (double x = 7; x < width - 3; x += 15)
                    {
                        Line(recess, x, 1, x + 2, .44);
                        Line(highlight, x + 2, .44, x + 4, .44);
                    }
                    break;
                case Pattern.Halo:
                    var radius = Math.Min(width * .22, 9);
                    dc.DrawEllipse(null, highlight, At(width - radius - 1, .42), radius, height * .27);
                    break;
                case Pattern.Offset:
                    Line(highlight, 2, .31, width * .58, .31);
                    Line(highlight, width * .58, .31, width * .67, .69);
                    Line(highlight, width * .67, .69, width - 2, .69);
                    break;
            }
        }

        static Pen Stroke(Color color, double thickness)
        {
            var pen = new Pen(new SolidColorBrush(color), thickness);
            pen.Freeze();
            return pen;
        }
    }
}
