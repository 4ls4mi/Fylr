using System;
using System.Windows;
using System.Windows.Media;

namespace Fylr;

// One drawing behind the card's contents. The light spills into the card from the
// filled edge, so it is visible at rest without a per-drive blur surface or timer.
internal sealed partial class PartitionLighting : FrameworkElement
{
    readonly string style;
    readonly double fraction;
    readonly bool available, compact;
    readonly Brush glass, spill, reflection, gradientEdge;
    readonly SolidColorBrush hot, color;
    readonly SolidColorBrush companion, companionLight;
    DrawingGroup? idle, hover;
    Size drawingSize;
    bool highlighted;

    internal PartitionLighting(string style, double ratio, Color accent, bool compact = false)
    {
        this.style = style;
        this.compact = compact;
        available = double.IsFinite(ratio) && ratio >= 0;
        // A displayed 0% should show the bare housing, even when a few bytes are in use.
        fraction = available && Math.Round(ratio * 100) != 0 ? Math.Min(1, ratio) : 0;
        IsHitTestVisible = false;
        ClipToBounds = true;

        var core = Mix(accent, Colors.White, .83);
        Color shoulder = style == PartitionStyles.Afterglow && accent.R > accent.G && accent.R > accent.B
            ? Mix(accent, Color.FromRgb(255, 185, 120), .67) : Mix(accent, Colors.White, .29);
        glass = Across((0, Mix(accent, Colors.Black, .32)), (.13, accent), (.30, core),
            (.42, shoulder), (.56, accent), (.78, Mix(accent, Colors.Black, .34)), (1, shoulder));
        spill = Across((0, Alpha(accent, 213)), (.18, Alpha(accent, 163)), (.43, Alpha(accent, 79)),
            (.71, Alpha(accent, 28)), (1, Alpha(accent, 0)));
        gradientEdge = Across((0, core), (.28, accent), (.75, shoulder), (1, core));
        reflection = Across((0, core), (.35, shoulder), (.68, Alpha(accent, 165)), (1, Alpha(accent, 0)));
        hot = Ink(core);
        color = Ink(accent);
        var secondary = CompanionColor(style, accent);
        companion = Ink(secondary);
        companionLight = Ink(Mix(secondary, Colors.White, .76));
    }

    internal bool Highlighted
    {
        get => highlighted;
        set
        {
            if (highlighted == value) return;
            highlighted = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc) =>
        Draw(dc, RenderSize, Highlighted, SystemParameters.HighContrast);

    internal void Draw(DrawingContext dc, Size size, bool highlighted, bool highContrast)
    {
        if (size.Width < 2 || size.Height < 2) return;
        double w = size.Width, h = size.Height;
        double rail = Math.Min(compact ? 4.75 : 8, Math.Min(h * .28, w * .5));
        if (highContrast)
        {
            if (available)
            {
                dc.DrawRectangle(SystemColors.WindowBrush, new Pen(SystemColors.WindowTextBrush, 1),
                    new Rect(.5, .5, rail - .5, h - 1));
                if (fraction > 0)
                    dc.DrawRectangle(SystemColors.HighlightBrush, null, new Rect(0, h * (1 - fraction), rail, h * fraction));
            }
            if (highlighted && !compact)
                dc.DrawRoundedRectangle(null, new Pen(SystemColors.HighlightBrush, 2), new Rect(1, 1, w - 2, h - 2), 7, 7);
            return;
        }
        if (drawingSize != size)
        {
            drawingSize = size;
            idle = hover = null;
        }
        bool active = highlighted && !compact;
        var drawing = active ? hover : idle;
        if (drawing == null)
        {
            drawing = new DrawingGroup();
            using (var paint = drawing.Open())
            {
                if (available) DrawMeter(paint, w, h, rail, active);
                if (active) DrawHighlight(paint, w, h);
            }
            drawing.Freeze();
            if (active) hover = drawing;
            else idle = drawing;
        }
        dc.DrawDrawing(drawing);
    }

    void DrawMeter(DrawingContext dc, double w, double h, double rail, bool active)
    {
        double top = h * (1 - fraction);
        dc.DrawRectangle(Track, null, new Rect(0, 0, rail, h));
        bool segmented = style == PartitionStyles.Pulse;
        int count = compact ? 6 : 10;
        if (segmented) DrawCells(dc, rail, h, count, false);
        if (fraction <= 0) return;

        // The dark part of the track stays a faithful capacity reading. Give the
        // always-on aura its own width, independent of the tube's narrow width.
        dc.PushClip(new RectangleGeometry(new Rect(0, top, w, h - top)));
        double spillWidth = Math.Min(w - rail, compact ? 7 : active ? 28 : 23);
        dc.DrawRoundedRectangle(spill, null, new Rect(rail - .9, top, spillWidth + .9, h - top),
            Math.Min(2.5, spillWidth / 2), Math.Min(2, (h - top) / 2));
        if (segmented) DrawCells(dc, rail, h, count, true);
        else if (style == PartitionStyles.TwinRail)
        {
            DrawTube(dc, rail * .08, top, rail * .36, h - top);
            DrawTube(dc, rail * .58, top, rail * .32, h - top);
        }
        else DrawProfile(dc, rail, top, h);

        if (style == PartitionStyles.Afterglow && !compact)
        {
            var foot = Path(c =>
            {
                double x = rail * .42, y = h - 2;
                double bend = Math.Min(9, Math.Min(h / 3, w / 8));
                c.BeginFigure(new Point(x, y - bend), false, false);
                c.QuadraticBezierTo(new Point(x, y), new Point(x + bend, y), true, false);
                c.LineTo(new Point(Math.Min(w, x + bend + 23), y), true, false);
            });
            Trace(dc, foot, reflection, .95);
        }
        dc.Pop();
    }

    void DrawTube(DrawingContext dc, double x, double top, double width, double length)
    {
        dc.DrawRoundedRectangle(glass, null, new Rect(x, top, width, length), Math.Min(1, width / 3), .7);
        dc.DrawRectangle(hot, null, new Rect(x + width * .22, top, Math.Max(.42, width * .14), length));
        // A fine meniscus makes the leading end of the live fill legible.
        dc.DrawRoundedRectangle(hot, null, new Rect(x + width * .16, top, width * .66, Math.Min(.95, length)), .3, .3);
    }

    void DrawCells(DrawingContext dc, double rail, double h, int count, bool lit)
    {
        double pitch = h / count;
        double gap = Math.Min(compact ? .65 : 1.25, pitch * .20);
        for (int i = 0; i < count; ++i)
        {
            var cell = new Rect(rail * .07, i * pitch + gap * .5, rail * .85, pitch - gap);
            dc.DrawRoundedRectangle(lit ? glass : CellHousing, null, cell, .7, .7);
            if (lit)
                dc.DrawRectangle(hot, null, new Rect(cell.X + cell.Width * .19, cell.Y + gap * .21,
                    cell.Width * .60, Math.Min(.80, cell.Height * .27)));
        }
    }

    void DrawHighlight(DrawingContext dc, double w, double h)
    {
        if (w < 12 || h < 9) return;
        double right = w - 1.7, bottom = h - 1.6;
        double r = Math.Min(8, Math.Min(w, h) * .19);
        if (DrawProfileHighlight(dc, w, h, right, bottom, r)) return;
        var shape = new StreamGeometry();
        using (var c = shape.Open())
        {
            if (style == PartitionStyles.Pulse)
            {
                double arm = Math.Min(w * .19, 26), rise = Math.Min(h * .37, 20);
                c.BeginFigure(new Point(2, rise), false, false);
                c.LineTo(new Point(2, r + 2), true, false);
                c.QuadraticBezierTo(new Point(2, 1.6), new Point(r + 2, 1.6), true, false);
                c.LineTo(new Point(arm + 2, 1.6), true, false);
                c.BeginFigure(new Point(right, h - rise), false, false);
                c.LineTo(new Point(right, bottom - r), true, false);
                c.QuadraticBezierTo(new Point(right, bottom), new Point(right - r, bottom), true, false);
                c.LineTo(new Point(right - arm, bottom), true, false);
            }
            else if (style == PartitionStyles.Afterglow)
            {
                c.BeginFigure(new Point(2, bottom - r * 1.35), false, false);
                c.QuadraticBezierTo(new Point(2, bottom), new Point(r * 2.4, bottom), true, false);
                c.LineTo(new Point(right - r * 2.4, bottom), true, false);
                c.QuadraticBezierTo(new Point(right - 3, bottom), new Point(right, bottom - r * .95), true, false);
                c.BeginFigure(new Point(w * .15, bottom - 3.3), false, false);
                c.LineTo(new Point(right - 2.8 * r, bottom - 3.3), true, false);
                c.QuadraticBezierTo(new Point(right - 1.1 * r, bottom - 3.3), new Point(right - r, bottom - r * .8), true, false);
            }
            else if (style == PartitionStyles.TwinRail)
            {
                c.BeginFigure(new Point(3.1, Math.Min(h * .44, 16)), false, false);
                c.LineTo(new Point(3.1, r + 1), true, false);
                c.QuadraticBezierTo(new Point(3.1, 1.6), new Point(r + 3.1, 1.6), true, false);
                c.LineTo(new Point(Math.Max(r + 3.1, w * .34), 1.6), true, false);
            }
        }
        Geometry outline = style == PartitionStyles.Lightpipe
            ? new RectangleGeometry(new Rect(1.6, 1.6, w - 3.2, h - 3.2), r, r) : shape;
        Trace(dc, outline, style == PartitionStyles.TwinRail ? reflection : gradientEdge,
            style == PartitionStyles.Pulse ? 1.55 : 1.22);
    }

    void Trace(DrawingContext dc, Geometry shape, Brush edge, double width, Brush? bloom = null)
    {
        Brush aura = bloom ?? (edge == reflection ? reflection : color);
        dc.PushOpacity(.14);
        dc.DrawGeometry(null, Stroke(aura, width + 6), shape);
        dc.Pop();
        dc.PushOpacity(.33);
        dc.DrawGeometry(null, Stroke(aura, width + 2.7), shape);
        dc.Pop();
        dc.DrawGeometry(null, Stroke(edge, width), shape);
    }

    static StreamGeometry Path(Action<StreamGeometryContext> draw)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open()) draw(context);
        geometry.Freeze();
        return geometry;
    }

    static readonly Brush Track = Across((0, Color.FromRgb(17, 20, 25)), (.55, Color.FromRgb(38, 43, 50)),
        (.83, Color.FromRgb(46, 50, 57)), (1, Color.FromRgb(16, 19, 24)));
    static readonly Brush CellHousing = Ink(Color.FromRgb(48, 52, 60));
    static SolidColorBrush Ink(Color c) { var brush = new SolidColorBrush(c); brush.Freeze(); return brush; }
    static Pen Stroke(Brush ink, double width) => new(ink, width)
    {
        LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
    };
    static Color Alpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
    static Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    static LinearGradientBrush Across(params (double Offset, Color Color)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, .5), EndPoint = new Point(1, .5) };
        foreach (var stop in stops) brush.GradientStops.Add(new GradientStop(stop.Color, stop.Offset));
        brush.Freeze();
        return brush;
    }
}
