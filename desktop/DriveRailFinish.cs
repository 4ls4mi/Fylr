using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

// A drive finish styles both the housing and the light reflected by the capacity rail.
internal sealed record DriveRailFinish(double ReflectionHeight, double ShinePosition, double ShineStrength,
    byte Scatter, double LensWidth, DriveRailFinish.Pattern Detail = DriveRailFinish.Pattern.None)
{
    internal enum Pattern { None, Pulse, Afterglow, Twin, Beacon, Helix, Facet, Tide, Notch, Halo, Offset }

    internal static DriveRailFinish For(string id) => id switch
    {
        PartitionStyles.Pulse => new(5, .20, .53, 53, 12, Pattern.Pulse),
        PartitionStyles.Afterglow => new(7, .32, .36, 63, 31, Pattern.Afterglow),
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

    internal FrameworkElement? CreateDetail(Color tone) =>
        Detail is Pattern.None or Pattern.Afterglow ? null : new FinishDetail(Detail, tone);

    internal (double Height, Thickness Inset) TrackLayout(double height) => Detail switch
    {
        Pattern.Pulse => (height + 2, new Thickness(9, 0, 9, 3)),
        Pattern.Afterglow => (height + 2, new Thickness(5, 0, 5, 2)),
        Pattern.Twin => (height + 4, new Thickness(5, 0, 5, 1)),
        Pattern.Beacon => (Math.Max(3, height - 1), new Thickness(14, 0, 14, 6)),
        Pattern.Helix => (height + 3, new Thickness(8, 0, 8, 2)),
        Pattern.Facet => (height + 3, new Thickness(2, 0, 2, 1)),
        Pattern.Tide => (height + 4, new Thickness(3, 0, 3, 1)),
        Pattern.Notch => (height + 1, new Thickness(7, 0, 7, 4)),
        Pattern.Halo => (height + 3, new Thickness(11, 0, 11, 4)),
        Pattern.Offset => (height + 4, new Thickness(5, 0, 5, 2)),
        _ => (height, new Thickness(0))
    };

    // Track coordinates are shared by the housing and the used range. The meter column
    // clips this same shape at the real percentage, including across a partial segment.
    internal Geometry TrackShape(Size size, bool filling)
    {
        double w = size.Width, h = size.Height;
        if (w < 1 || h < 1) return Geometry.Empty;
        if (Detail is Pattern.Beacon or Pattern.Halo)
            return Rounded(new Rect(size), h / 2);
        if (Detail == Pattern.Afterglow)
            return filling ? Rounded(new Rect(0, h * .30, w, h * .48), h * .21) : Rounded(new Rect(size), h * .28);
        if (Detail == Pattern.None) return new RectangleGeometry(new Rect(size));

        var outline = new StreamGeometry();
        using (var path = outline.Open())
        {
            void Polygon(params Point[] points)
            {
                path.BeginFigure(points[0], isFilled: true, isClosed: true);
                for (var i = 1; i < points.Length; i++) path.LineTo(points[i], isStroked: true, isSmoothJoin: false);
            }

            switch (Detail)
            {
                case Pattern.Pulse:
                case Pattern.Helix:
                    var diagonal = Detail == Pattern.Helix;
                    var pitch = diagonal ? 16d : 11d;
                    var spacing = diagonal ? 2.5 : 2;
                    for (var x = 0d; x < w; x += pitch)
                    {
                        var right = Math.Min(w, x + pitch - spacing);
                        var cut = diagonal ? Math.Min(3, (right - x) * .38) : 0;
                        Polygon(new(x + cut, 0), new(right, 0), new(right - cut, h), new(x, h));
                    }
                    break;
                case Pattern.Twin:
                    Polygon(new(0, 0), new(w, 0), new(w, h * .44), new(0, h * .44));
                    Polygon(new(0, h * .62), new(w, h * .62), new(w, h), new(0, h));
                    break;
                case Pattern.Facet:
                    var chamfer = Math.Min(h * .45, w * .26);
                    Polygon(new(chamfer, 0), new(w - chamfer, 0), new(w, h * .5),
                        new(w - chamfer, h), new(chamfer, h), new(0, h * .5));
                    break;
                case Pattern.Tide:
                    path.BeginFigure(new Point(0, h * .50), isFilled: true, isClosed: true);
                    path.BezierTo(new Point(w * .14, -h * .48), new Point(w * .52, h * .08),
                        new Point(w, h * .40), isStroked: true, isSmoothJoin: true);
                    path.BezierTo(new Point(w * .83, h * 1.12), new Point(w * .22, h * 1.08),
                        new Point(0, h * .70), isStroked: true, isSmoothJoin: true);
                    break;
                case Pattern.Notch:
                    path.BeginFigure(new Point(0, h * .28), isFilled: true, isClosed: true);
                    for (var x = 8d; x < w - 3; x += 19)
                    {
                        path.LineTo(new Point(x, h * .28), true, false);
                        path.LineTo(new Point(x + 1, 0), true, false);
                        path.LineTo(new Point(x + 3, 0), true, false);
                        path.LineTo(new Point(x + 3, h * .28), true, false);
                    }
                    path.LineTo(new Point(w, h * .28), true, false);
                    path.LineTo(new Point(w, h), true, false);
                    path.LineTo(new Point(0, h), true, false);
                    break;
                case Pattern.Offset:
                    var joint = w * .5;
                    var run = Math.Min(h * .42, w * .2);
                    Polygon(new(0, 0), new(joint, 0), new(joint + run, h * .40), new(w, h * .40),
                        new(w, h), new(joint, h), new(joint - run, h * .60), new(0, h * .60));
                    break;
            }
        }
        outline.Freeze();
        return outline;

        static RectangleGeometry Rounded(Rect bounds, double radius)
        {
            var round = new RectangleGeometry(bounds, radius, radius);
            round.Freeze();
            return round;
        }
    }

    internal DriveCardFinish Card(bool light)
    {
        // Muted material tones remain independent of the blue / amber / red capacity signal.
        var (tint, radius, thickness, angle, sheen) = Detail switch
        {
            Pattern.Pulse => ("#77B799", 7d, new Thickness(1, 2, 1, 1), 90d, .38),
            Pattern.Afterglow => ("#CAA082", 11d, new Thickness(1), 270d, .26),
            Pattern.Twin => ("#A4ADBF", 5d, new Thickness(1, 2, 1, 1), 90d, .46),
            Pattern.Beacon => ("#A596D2", 8d, new Thickness(1, 1, 2, 1), 157d, .57),
            Pattern.Helix => ("#9A85BD", 8d, new Thickness(1), 32d, .37),
            Pattern.Facet => ("#A6BBCB", 3d, new Thickness(1, 2, 1, 1), 67d, .52),
            Pattern.Tide => ("#65B1B6", 12d, new Thickness(1), 102d, .47),
            Pattern.Notch => ("#ADB187", 4d, new Thickness(2, 1, 1, 1), 5d, .28),
            Pattern.Halo => ("#B594B9", 14d, new Thickness(1), 118d, .42),
            Pattern.Offset => ("#BF909E", 6d, new Thickness(1, 1, 2, 1), 159d, .43),
            _ => ("#83AEC8", 9d, new Thickness(1), 58d, .44)
        };
        var tone = ThemeColors.Parse(tint);
        var neutral = light ? Colors.White : Colors.Black;
        var body = FylrWindow.Blend(tone, neutral, light ? .78 : .73, 216);
        var shade = FylrWindow.Blend(tone, neutral, light ? .59 : .86, 223);
        var sheenColor = FylrWindow.Blend(tone, neutral, light ? .91 : .47, light ? (byte)223 : (byte)180);
        var face = new LinearGradientBrush(sheenColor, shade, angle);
        face.GradientStops.Insert(1, new GradientStop(body, sheen));
        face.Freeze();
        var edgeColor = FylrWindow.Blend(tone, Colors.Black, light ? .36 : .16, light ? (byte)150 : (byte)176);
        var edge = new SolidColorBrush(edgeColor);
        edge.Freeze();
        var specular = light ? FylrWindow.Blend(tone, Colors.Black, .42, 133) : Tint(tone, .32, 128);
        return new DriveCardFinish(radius, thickness, face, edge, new CardDetail(Detail, specular, radius));
    }

    internal sealed record DriveCardFinish(double Radius, Thickness Border, Brush Face, Brush Edge, FrameworkElement Specular);

    sealed class CardDetail : FrameworkElement
    {
        readonly Pattern pattern;
        readonly Pen shine, seam;
        readonly double radius;

        internal CardDetail(Pattern pattern, Color tone, double radius)
        {
            this.pattern = pattern;
            this.radius = radius;
            shine = Stroke(tone, 1);
            tone.A = (byte)(tone.A / 2);
            seam = Stroke(tone, 1);
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 36 || h < 19) return;
            void Line(Pen pen, double x1, double y1, double x2, double y2) =>
                dc.DrawLine(pen, new Point(x1, y1), new Point(x2, y2));

            switch (pattern)
            {
                case Pattern.Pulse:
                    Line(seam, 10, 5, w - 9, 5);
                    for (int n = 0; n < 5; n++)
                        Line(shine, w - 12 - n * 5, 7, w - 12 - n * 5, 10 - n * .5);
                    break;
                case Pattern.Afterglow:
                    Line(shine, 11, h - 13, Math.Max(21, w * .47), h - 13);
                    break;
                case Pattern.Twin:
                    Line(shine, 6, 3, w - 6, 3);
                    Line(seam, 6, 6, w - 6, 6);
                    break;
                case Pattern.Beacon:
                    Line(seam, w * .52, 4, w - 10, 4);
                    dc.DrawEllipse(shine.Brush, null, new Point(w - 11, 8), 1.8, 1.8);
                    break;
                case Pattern.Helix:
                    for (int n = 0; n < 4; n++)
                        Line(n % 2 == 0 ? shine : seam, w - 47 + n * 8, 3, w - 40 + n * 8, 10);
                    break;
                case Pattern.Facet:
                    Line(shine, 1, 12, 13, 1);
                    Line(seam, 14, 4, w - 16, 4);
                    Line(shine, w - 13, 1, w - 2, 12);
                    break;
                case Pattern.Tide:
                    var wave = new StreamGeometry();
                    using (var line = wave.Open())
                    {
                        line.BeginFigure(new Point(8, 9), false, false);
                        line.BezierTo(new Point(w * .32, 1), new Point(w * .70, 1), new Point(w - 8, 9), true, false);
                    }
                    dc.DrawGeometry(null, shine, wave);
                    break;
                case Pattern.Notch:
                    Line(shine, 4, 4, 4, h - 13);
                    Line(seam, w - 33, 4, w - 10, 4);
                    Line(shine, w - 10, 4, w - 7, 7);
                    Line(shine, w - 7, 7, w - 7, 10);
                    break;
                case Pattern.Halo:
                    dc.DrawRoundedRectangle(null, seam, new Rect(3, 3, w - 6, h - 7), radius - 3, radius - 3);
                    dc.DrawRoundedRectangle(null, seam, new Rect(5, 5, w - 10, h - 11), radius - 5, radius - 5);
                    break;
                case Pattern.Offset:
                    Line(shine, 8, 3, w * .59, 3);
                    Line(shine, w * .59, 3, w * .59 + 5, 7);
                    Line(seam, w * .59 + 5, 7, w - 7, 7);
                    break;
                default:
                    Line(shine, 11, 3, w * .70, 3);
                    break;
            }
        }
    }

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

    }

    static Pen Stroke(Color color, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness);
        pen.Freeze();
        return pen;
    }
}
