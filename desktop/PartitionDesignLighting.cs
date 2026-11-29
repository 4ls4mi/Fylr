using System;
using System.Windows;
using System.Windows.Media;

namespace Fylr;

internal sealed partial class PartitionLighting
{
    // Preserve each drive's assigned hue. In the two-color designs the second lamp
    // follows the same hue shift as the reference palette, including custom drives.
    static Color CompanionColor(string style, Color c)
    {
        var (reference, secondary, degrees) = style switch
        {
            PartitionStyles.Beacon   => (0xB8FC13, 0x1EFC72, 64),
            PartitionStyles.Helix    => (0x268AFF, 0xF03AFF, 84),
            PartitionStyles.Facet    => (0xFF6642, 0xFF285F, -28),
            PartitionStyles.Tideglass => (0x08FFE3, 0x00B5CA, 15),
            PartitionStyles.Notch    => (0xC2FF23, 0x65FC0D, 20),
            PartitionStyles.Halo     => (0xFF652A, 0x56F3E4, 152),
            PartitionStyles.Offset   => (0x61C1FF, 0x7554FF, 45),
            _ => (0, 0, 0)
        };
        if (degrees == 0) return c;
        if ((c.R << 16 | c.G << 8 | c.B) == reference)
            return Color.FromRgb((byte)(secondary >> 16), (byte)(secondary >> 8), (byte)secondary);
        double maximum = Math.Max(c.R, Math.Max(c.G, c.B)), minimum = Math.Min(c.R, Math.Min(c.G, c.B));
        double chroma = maximum - minimum;
        if (chroma < 1) return c;
        double hue = maximum == c.R ? (c.G - c.B) / chroma :
            maximum == c.G ? (c.B - c.R) / chroma + 2 : (c.R - c.G) / chroma + 4;
        hue = (hue + degrees / 60.0 + 6) % 6;
        double mid = minimum + chroma * (1 - Math.Abs(hue % 2 - 1));
        var (r, g, b) = (int)hue switch
        {
            0 => (maximum, mid, minimum), 1 => (mid, maximum, minimum), 2 => (minimum, maximum, mid),
            3 => (minimum, mid, maximum), 4 => (mid, minimum, maximum), _ => (maximum, minimum, mid)
        };
        return Color.FromRgb((byte)r, (byte)g, (byte)b);
    }

    // This routine runs inside the clipping rectangle for the used capacity. Every
    // profile also fits the smaller title-bar readout without adding child controls.
    void DrawProfile(DrawingContext dc, double rail, double top, double h)
    {
        double length = h - top;
        switch (style)
        {
            case PartitionStyles.Beacon:
                DrawTube(dc, rail * .13, top, rail * .66, length);
                double cap = Math.Min(rail * .21, length * .45);
                var lens = new EllipseGeometry(new Point(rail * .5, top + cap), rail * .49, cap);
                dc.DrawGeometry(companion, Stroke(color, .8), lens);
                dc.DrawGeometry(null, Stroke(hot, .85), lens);
                break;
            case PartitionStyles.Helix:
                DrawHelix(dc, rail, top, h);
                break;
            case PartitionStyles.Facet:
                DrawFacets(dc, rail, top, h);
                break;
            case PartitionStyles.Tideglass:
                DrawLiquid(dc, rail, top, h);
                break;
            case PartitionStyles.Notch:
                DrawNotches(dc, rail, top, h);
                break;
            case PartitionStyles.Halo:
                double radius = Math.Min(rail * .38, length * .40);
                double center = rail * .58, level = top + radius + Math.Min(.8, length * .06);
                DrawTube(dc, center - rail * .14, level, rail * .28, h - level);
                var head = new EllipseGeometry(new Point(center, level), radius, radius);
                dc.DrawGeometry(CellHousing, Stroke(color, 2.1), head);
                dc.DrawGeometry(null, Stroke(hot, .9), head);
                break;
            case PartitionStyles.Offset:
                var step = Polyline(new(rail * .26, 0), new(rail * .26, h * .50),
                    new(rail * .73, h * .50 + rail * .47), new(rail * .73, h));
                dc.DrawGeometry(null, Stroke(companion, Math.Max(2.0, rail * .56)), step);
                dc.DrawGeometry(null, Stroke(gradientEdge, Math.Max(1.3, rail * .35)), step);
                dc.DrawGeometry(null, Stroke(hot, .72), step);
                break;
            default:
                DrawTube(dc, rail * .06, top, rail * .86, length);
                break;
        }
    }

    void DrawHelix(DrawingContext dc, double rail, double top, double h)
    {
        // Alternating half-turns pass in front of the other strand; the crossings
        // remain distinguishable even at the smaller toolbar scale.
        double half = compact ? 4.7 : 8.6;
        for (int turn = 0; top + turn * half < h; turn++)
        {
            double y = top + turn * half, end = Math.Min(h, y + half);
            bool swap = turn % 2 == 1;
            Geometry Strand(double direction) => Path(c =>
            {
                c.BeginFigure(new Point(rail * .50, y), false, false);
                int steps = Math.Max(2, (int)Math.Ceiling(end - y));
                for (int i = 1; i <= steps; ++i)
                {
                    double t = (end - y) * i / steps;
                    double x = rail * (.5 + direction * .32 * Math.Sin(t / half * Math.PI));
                    c.LineTo(new Point(x, y + t), true, false);
                }
            });
            var front = Strand(swap ? -1 : 1);
            var back = Strand(swap ? 1 : -1);
            dc.DrawGeometry(null, Stroke(swap ? color : companion, rail * .34), back);
            dc.DrawGeometry(null, Stroke(swap ? hot : companionLight, .60), back);
            dc.DrawGeometry(null, Stroke(CellHousing, rail * .50), front);
            dc.DrawGeometry(null, Stroke(swap ? companion : color, rail * .34), front);
            dc.DrawGeometry(null, Stroke(swap ? companionLight : hot, .78), front);
        }
    }

    void DrawFacets(DrawingContext dc, double rail, double top, double h)
    {
        double length = h - top;
        Point P(double x, double y) => new(rail * x, top + length * y);
        Point peak = P(.47, 0), ridge = P(.29, .42), shoulder = P(.87, .35), seam = P(.53, .67);
        dc.DrawGeometry(companion, null, Polygon(peak, P(.91, .036), P(.91, .92), P(.52, 1), P(.12, 1), P(.12, .05)));
        dc.DrawGeometry(hot, null, Polygon(P(.12, .05), peak, ridge, P(.12, .48)));
        dc.DrawGeometry(glass, null, Polygon(peak, P(.91, .036), shoulder, ridge));
        dc.DrawGeometry(companionLight, null, Polygon(ridge, shoulder, seam));
        dc.DrawGeometry(color, null, Polygon(ridge, seam, P(.12, .91), P(.12, .48)));
        dc.DrawGeometry(gradientEdge, null, Polygon(seam, P(.91, .92), P(.52, 1), P(.12, 1)));
        dc.DrawGeometry(null, Stroke(hot, .65), Polyline(peak, ridge, seam, P(.28, .94)));
    }

    void DrawLiquid(DrawingContext dc, double rail, double top, double h)
    {
        double left = rail * .11, right = rail * .88;
        double depth = Math.Min(rail * .42, (h - top) * .35);
        void Surface(StreamGeometryContext c, bool fill)
        {
            c.BeginFigure(new Point(left, top), fill, fill);
            c.QuadraticBezierTo(new Point(rail * .47, top + 1.9 * depth), new Point(right, top), true, false);
        }
        var liquid = Path(c =>
        {
            Surface(c, true);
            c.LineTo(new Point(right, h), true, false);
            c.LineTo(new Point(left, h), true, false);
        });
        dc.DrawGeometry(glass, null, liquid);
        dc.PushClip(liquid);
        double pitch = compact ? 4.8 : 7.6;
        var waves = Path(c =>
        {
            for (double y = top + depth + pitch / 2; y < h + 2; y += pitch)
            {
                c.BeginFigure(new Point(left, y + 1.0), false, false);
                c.QuadraticBezierTo(new Point(rail * .50, y + 2.3), new Point(right, y - .9), true, false);
            }
        });
        dc.DrawGeometry(null, Stroke(companionLight, .68), waves);
        dc.Pop();
        dc.DrawGeometry(null, Stroke(hot, 1.05), Path(c => Surface(c, false)));
    }

    void DrawNotches(DrawingContext dc, double rail, double top, double h)
    {
        DrawTube(dc, rail * .08, top, rail * .83, h - top);
        double pitch = compact ? 3.2 : 5.0;
        for (int n = 0; top + n * pitch + 1.2 < h; n++)
        {
            double y = top + n * pitch + 1.2;
            double outer = rail * (n % 2 == 0 ? .06 : .94);
            double mid = rail * (n % 2 == 0 ? .43 : .59);
            double slope = n % 2 == 0 ? 1 : -1;
            var cut = new Point(mid, y + 2 * slope);
            dc.DrawGeometry(CellHousing, null, Polygon(new(outer, y - .8), new(outer, y + .8), cut));
            dc.DrawGeometry(null, Stroke(companionLight, .58), Polyline(new(outer, y + .9), cut));
        }
    }

    bool DrawProfileHighlight(DrawingContext dc, double w, double h, double right, double bottom, double r)
    {
        Geometry topLeft, far;
        switch (style)
        {
            case PartitionStyles.Beacon:
                Trace(dc, Polyline(new(9, 2.15), new(12, 1.65), new(Math.Max(13, w * .41), 1.65)), reflection, 1.25);
                dc.DrawGeometry(null, Stroke(hot, .9), Polyline(new(9, 5.3), new(13, 5.3)));
                dc.DrawGeometry(null, Stroke(color, .85), Polyline(new(9, 10), new(12, 10)));
                return true;
            case PartitionStyles.Helix:
                topLeft = Path(c =>
                {
                    c.BeginFigure(new Point(2, h * .36), false, false);
                    c.LineTo(new Point(2, r + 1.6), true, false);
                    c.QuadraticBezierTo(new Point(2, 1.6), new Point(r + 2, 1.6), true, false);
                    c.LineTo(new Point(w * .29, 1.6), true, false);
                });
                far = Path(c =>
                {
                    c.BeginFigure(new Point(w * .71, bottom), false, false);
                    c.LineTo(new Point(right - r, bottom), true, false);
                    c.QuadraticBezierTo(new Point(right, bottom), new Point(right, bottom - r), true, false);
                    c.LineTo(new Point(right, h * .71), true, false);
                });
                Trace(dc, topLeft, color, 1.55);
                Trace(dc, far, companion, 1.55, companion);
                dc.DrawGeometry(null, Stroke(companionLight, .55), far);
                return true;
            case PartitionStyles.Facet:
                double chamfer = Math.Min(17, Math.Min(w, h) * .22);
                far = Polyline(new(w * .52, bottom), new(right - chamfer, bottom), new(right, bottom - chamfer), new(right, h * .45));
                Trace(dc, far, gradientEdge, 1.55);
                dc.DrawGeometry(null, Stroke(companionLight, .83), Polyline(new(right - chamfer - 5, bottom - 3),
                    new(right - chamfer, bottom - 3), new(right - 3, bottom - chamfer)));
                return true;
            case PartitionStyles.Tideglass:
                topLeft = Path(c =>
                {
                    c.BeginFigure(new Point(2, Math.Min(h * .4, 14)), false, false);
                    c.QuadraticBezierTo(new Point(2, 1.6), new Point(r + 3, 1.6), true, false);
                    c.QuadraticBezierTo(new Point(w * .22, 2.5), new Point(w * .41, 1.6), true, false);
                });
                Trace(dc, topLeft, reflection, 1.4);
                return true;
            case PartitionStyles.Notch:
                double slash = Math.Min(5.4, h * .17);
                for (int i = 0; i < 2; i++)
                {
                    double x = 6.5 + i * 4.2;
                    Trace(dc, Polyline(new(x, 1.8 + slash), new(x + slash, 1.8)), gradientEdge, 1.12);
                    Trace(dc, Polyline(new(right - x - slash, bottom - slash), new(right - x, bottom)), gradientEdge, 1.12);
                }
                return true;
            case PartitionStyles.Halo:
                // Empty and unavailable volumes keep the left track quiet. Their hover
                // echo moves to the far edge of the card, away from the capacity scale.
                double top = h * (1 - fraction), radius = Math.Min(3.08, (h - top) * .40);
                double xHalo = available && fraction > 0 ? Math.Min(8, h * .28) * .58 : right - 7;
                double yHalo = available && fraction > 0 ? top + radius + Math.Min(.8, (h - top) * .06) : 8;
                var ring = new EllipseGeometry(new Point(xHalo, yHalo), radius + 1.65, radius + 1.65);
                dc.DrawGeometry(null, Stroke(companion, 1.1), ring);
                dc.DrawGeometry(null, Stroke(color, .70), new EllipseGeometry(new Point(xHalo, yHalo), radius + 2.8, radius + 2.8));
                return true;
            case PartitionStyles.Offset:
                double run = Math.Min(7, h * .14);
                var route = Polyline(new(5.8, bottom - run * 1.8), new(5.8, bottom - run), new(5.8 + run, bottom),
                    new(w * .70, bottom), new(w * .70 + 3.2, bottom - 3.2), new(w * .84, bottom - 3.2));
                Trace(dc, route, gradientEdge, 1.12, companion);
                return true;
            default:
                return false;
        }
    }

    static StreamGeometry Polyline(params Point[] points) => Connected(false, points);
    static StreamGeometry Polygon(params Point[] points) => Connected(true, points);
    static StreamGeometry Connected(bool closed, Point[] points) => Path(c =>
    {
        c.BeginFigure(points[0], closed, closed);
        for (int i = 1; i < points.Length; i++) c.LineTo(points[i], true, false);
    });
}
