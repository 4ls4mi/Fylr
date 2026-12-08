using System;
using System.Windows;
using System.Windows.Media;

namespace Fylr;

// The light is drawn as small concentric vector strokes. There is no idle animation,
// blur surface or timer per button, and pointer feedback never changes its layout.
public sealed class NeonChrome : FrameworkElement
{
    static readonly FrameworkPropertyMetadataOptions Paint = FrameworkPropertyMetadataOptions.AffectsRender;
    public static readonly DependencyProperty StyleKeyProperty = DependencyProperty.Register(
        nameof(StyleKey), typeof(string), typeof(NeonChrome), new FrameworkPropertyMetadata(TileStyles.MintGlass, Paint));
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(Color), typeof(NeonChrome), new FrameworkPropertyMetadata(Colors.Turquoise, Paint));
    public static readonly DependencyProperty SecondaryProperty = DependencyProperty.Register(
        nameof(Secondary), typeof(Color), typeof(NeonChrome), new FrameworkPropertyMetadata(Colors.Aquamarine, Paint));
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(ChromeLightState), typeof(NeonChrome), new FrameworkPropertyMetadata(ChromeLightState.Rest, Paint));
    public static readonly DependencyProperty SignedProperty = DependencyProperty.RegisterAttached(
        "Signed", typeof(bool), typeof(NeonChrome), new PropertyMetadata(false));
    public static readonly DependencyProperty SelectedProperty = DependencyProperty.RegisterAttached(
        "Selected", typeof(bool), typeof(NeonChrome), new PropertyMetadata(false));

    public string StyleKey { get => (string)GetValue(StyleKeyProperty); set => SetValue(StyleKeyProperty, value); }
    public Color Tone { get => (Color)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }
    public Color Secondary { get => (Color)GetValue(SecondaryProperty); set => SetValue(SecondaryProperty, value); }
    public ChromeLightState State { get => (ChromeLightState)GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public static bool GetSigned(DependencyObject target) => (bool)target.GetValue(SignedProperty);
    public static void SetSigned(DependencyObject target, bool value) => target.SetValue(SignedProperty, value);
    public static bool GetSelected(DependencyObject target) => (bool)target.GetValue(SelectedProperty);
    public static void SetSelected(DependencyObject target, bool value) => target.SetValue(SelectedProperty, value);

    static SolidColorBrush Ink(Color color, double opacity)
    {
        var brush = new SolidColorBrush(color) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }

    static Pen Stroke(Brush ink, double size)
    {
        var pen = new Pen(ink, size) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 9 || h < 9 || State == ChromeLightState.Rest) return;
        var idle = State == ChromeLightState.Signature;
        var selected = State == ChromeLightState.Selected;
        var pressed = State == ChromeLightState.Pressed;
        var focused = State == ChromeLightState.Focused;
        var area = new Rect(1.5, 1.5, w - 3, h - 3);
        if (SystemParameters.HighContrast)
        {
            if (!idle)
                dc.DrawRoundedRectangle(selected || pressed ? SystemColors.HighlightBrush : null,
                    new Pen(SystemColors.WindowTextBrush, focused ? 2.5 : 1.5), area, 4, 4);
            return;
        }

        if (StyleKey == WindowsAppearance.Id)
        {
            if (focused || selected)
                dc.DrawRoundedRectangle(null, Stroke(Ink(Tone, .85), focused ? 2 : 1), area, 4, 4);
            return;
        }
        if (WholeAppPresets.IsModern(StyleKey))
        {
            if (!idle)
            {
                var radius = StyleKey == WholeAppPresets.Obsidian ? 4 : StyleKey == WholeAppPresets.Porcelain ? h / 2 : 9;
                if (StyleKey == WholeAppPresets.Chromatic && !pressed)
                    dc.DrawRoundedRectangle(Ink(Tone, .09), Stroke(Ink(Tone, .13), 4), area, radius, radius);
                dc.DrawRoundedRectangle(Ink(Tone, pressed ? .42 : selected ? .32 : .21),
                    Stroke(Ink(Tone, focused ? .95 : .40), focused ? 2 : 1), area, radius, radius);
            }
            return;
        }
        if (TileStyles.IsAfterglowVariant(StyleKey)) DrawAfterglow(dc, area);
        else if (TileStyles.IsOriginalDirection(StyleKey)) DrawDirection(dc, area);
        else DrawClassic(dc, area);

        if (focused || pressed)
        {
            var ring = new Rect(4.5, 4.5, w - 9, h - 9);
            var pen = new Pen(Ink(Colors.White, focused ? .86 : .48), .9);
            if (focused) pen.DashStyle = DashStyles.Dash;
            dc.DrawRoundedRectangle(null, pen, ring, 2.5, 2.5);
        }
    }

    void DrawClassic(DrawingContext dc, Rect area)
    {
        double w = ActualWidth, h = ActualHeight;
        bool idle = State == ChromeLightState.Signature;
        bool selected = State == ChromeLightState.Selected;
        bool pressed = State == ChromeLightState.Pressed;
        var a = Tone;
        var b = Secondary;
        var graphite = pressed ? Color.FromRgb(18, 22, 27) : Color.FromRgb(22, 26, 32);
        double strength = idle ? .42 : selected ? .8 : 1;
        var key = StyleKey;
        if (!idle)
        {
            var topShade = Color.FromRgb((byte)(graphite.R + 7), (byte)(graphite.G + 7), (byte)(graphite.B + 8));
            var field = new LinearGradientBrush(topShade, graphite, 90) { Opacity = .85 };
            dc.DrawRoundedRectangle(field, Stroke(Ink(a, key == TileStyles.MintGlass ? .79 : .35), 1), area, 5, 5);
        }

        void Trace(Color color, Point p, Point q)
        {
            dc.DrawLine(Stroke(Ink(color, .085 * strength), idle ? 4 : 5), p, q);
            dc.DrawLine(Stroke(Ink(color, .25 * strength), idle ? 2.4 : 3.2), p, q);
            dc.DrawLine(Stroke(Ink(color, strength), pressed ? 2.25 : 1.55), p, q);
        }

        double left = 3, top = 2.4, right = w - 3, bottom = h - 2.5;
        if (key == TileStyles.InkAndEnamel)
        {
            double n = Math.Min(idle ? 5 : 13, w / 3);
            Trace(a, new(left + 1, top), new(left + n, top));
            Trace(a, new(left, top + 1), new(left, top + Math.Min(n * .65, h / 3)));
            Trace(b, new(right - n, bottom), new(right - 1, bottom));
            Trace(b, new(right, bottom - 1), new(right, bottom - Math.Min(n * .65, h / 3)));
        }
        else if (key == TileStyles.SmokedViolet)
        {
            double n = Math.Min(idle ? 5 : 18, w * .39);
            Trace(a, new(left + 1, top), new(left + n, top));
            Trace(b, new(right - n, bottom), new(right - 1, bottom));
            if (!idle) Trace(b, new(right, bottom - 2), new(right, h * .56));
        }
        else
        {
            double half = Math.Min(idle ? 3 : 29, w * .34);
            Trace(a, new(w / 2 - half, bottom), new(w / 2 + half, bottom));
            if (!idle) dc.DrawLine(Stroke(Ink(Colors.White, .86), 1), new(w / 2 - half * .57, bottom), new(w / 2 + half * .57, bottom));
        }
        if (selected)
            Trace(a, new(left, h * .37), new(left, h * .64));
    }

    void DrawDirection(DrawingContext dc, Rect area)
    {
        double w = ActualWidth, h = ActualHeight;
        bool idle = State == ChromeLightState.Signature;
        bool selected = State == ChromeLightState.Selected;
        bool pressed = State == ChromeLightState.Pressed;
        var a = Tone;
        var b = Secondary;
        bool rail = StyleKey == TileStyles.Signal, dusk = StyleKey == TileStyles.Afterglow;
        double strength = idle ? .50 : selected ? .83 : 1;
        if (!idle)
        {
            var face = rail ? Color.FromRgb(26, 29, 24) :
                dusk ? Color.FromRgb(35, 28, 37) : Color.FromRgb(29, 36, 43);
            var shade = rail ? Color.FromRgb(20, 23, 20) :
                dusk ? Color.FromRgb(65, 37, 47) : Color.FromRgb(20, 24, 29);
            var fill = new LinearGradientBrush(face, shade, 90) { Opacity = pressed ? .99 : .93 };
            dc.DrawRoundedRectangle(fill, Stroke(Ink(a, rail ? .14 : .28), 1), area, rail ? 2 : 5, rail ? 2 : 5);
        }
        if (rail)
        {
            // The two ticks measure out the rail. The flat middle stays dark around the glyph.
            double x = 3, y = Math.Max(4, h * (idle ? .38 : .19));
            var p = new Point(x, y);
            var q = new Point(x, h - y);
            dc.DrawLine(Stroke(Ink(a, .13 * strength), idle ? 3.6 : 6), p, q);
            dc.DrawLine(Stroke(Ink(a, strength), idle ? 1.4 : pressed ? 3.1 : 2.7), p, q);
            if (!idle)
            {
                dc.DrawLine(Stroke(Ink(b, .86), 1.15), new(x + 1.1, y), new(x + 6, y));
                dc.DrawLine(Stroke(Ink(a, .52), .85), new(x + 1.1, y + 4), new(x + 3.9, y + 4));
                dc.DrawLine(Stroke(Ink(b, .86), 1.15), new(x + 1.1, h - y), new(x + 5, h - y));
            }
        }
        else if (dusk)
        {
            // A shallow, curved sill carries the reflection up at the ends.
            double x = idle ? w * .31 : Math.Max(3, w * .055);
            double floor = h - 3;
            double depth = idle ? 1.2 : Math.Min(4, h * .13);
            var curve = new StreamGeometry();
            using (var path = curve.Open())
            {
                path.BeginFigure(new Point(x, floor - depth), false, false);
                path.BezierTo(new Point(x + (w - 2 * x) * .13, floor + .8), new Point(w - x - (w - 2 * x) * .13, floor + .8), new Point(w - x, floor - depth), true, false);
            }
            curve.Freeze();
            var reflected = new LinearGradientBrush(a, a, 0);
            reflected.GradientStops.Add(new GradientStop(b, .5));
            reflected.Opacity = strength;
            dc.DrawGeometry(null, Stroke(Ink(a, .12 * strength), idle ? 3.3 : 6.5), curve);
            dc.DrawGeometry(null, Stroke(Ink(a, .29 * strength), idle ? 2 : 3.8), curve);
            dc.DrawGeometry(null, Stroke(reflected, idle ? 1.2 : pressed ? 2.4 : 1.8), curve);
        }
        else
        {
            // Two narrow reflections at the top create a frosted upper lip.
            double x = idle ? w * .29 : Math.Max(3.5, w * .045), y = 3;
            var start = new Point(x, y); var end = new Point(w - x, y);
            var lip = new LinearGradientBrush(a, a, 0);
            lip.GradientStops.Add(new GradientStop(b, .30));
            lip.GradientStops.Add(new GradientStop(b, .69));
            lip.Opacity = strength;
            dc.DrawLine(Stroke(Ink(a, .15 * strength), idle ? 3 : 5), start, end);
            dc.DrawLine(Stroke(lip, idle ? 1.0 : pressed ? 2 : 1.55), start, end);
            if (!idle)
                dc.DrawLine(Stroke(Ink(a, .47), .75), new(x + 2.3, y + 2.9), new(w - x - 2.3, y + 2.9));
        }
        if (selected && !rail)
            dc.DrawEllipse(Ink(b, .9), null, new Point(w - 8, h * .5), 1.7, 1.7);
    }

    void DrawAfterglow(DrawingContext dc, Rect area)
    {
        double w = ActualWidth, h = ActualHeight;
        bool idle = State == ChromeLightState.Signature;
        bool selected = State == ChromeLightState.Selected;
        bool pressed = State == ChromeLightState.Pressed;
        var a = Tone;
        var b = Secondary;
        var core = ThemeColors.Vivid ? AfterglowFamily.Colors(StyleKey).Core : Colors.White;
        double strength = idle ? .72 : selected ? .92 : 1;
        var geometry = TileStyles.GeometryKey(StyleKey);
        bool echo = geometry == TileStyles.InkAndEnamel;
        bool flare = geometry == TileStyles.SmokedViolet;
        if (!idle)
        {
            var fill = new LinearGradientBrush
            {
                StartPoint = new Point(.5, 0), EndPoint = new Point(.5, 1)
            };
            fill.GradientStops.Add(new GradientStop(Color.FromRgb(21, 23, 30), 0));
            fill.GradientStops.Add(new GradientStop(Color.FromRgb(26, 26, 34), .54));
            fill.GradientStops.Add(new GradientStop(Color.FromRgb((byte)(18 + a.R * .18),
                (byte)(18 + a.G * .18), (byte)(25 + a.B * .18)), 1));
            dc.DrawRoundedRectangle(fill, Stroke(Ink(a, .28), 1), area, 6, 6);
        }

        // Only the lamp is emissive. The glyph and the text are painted independently.
        double floor = h - (idle ? 2.5 : 3.2);
        double side = idle ? w * .25 : Math.Max(3, w * .05);
        double rise = Math.Min(idle ? 2 : 5, h * .19);
        var lamp = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 0), Opacity = strength
        };
        lamp.GradientStops.Add(new GradientStop(a, 0));
        lamp.GradientStops.Add(new GradientStop(b, .28));
        lamp.GradientStops.Add(new GradientStop(core, .52));
        lamp.GradientStops.Add(new GradientStop(b, .74));
        lamp.GradientStops.Add(new GradientStop(a, 1));
        lamp.Freeze();

        void Emit(Geometry path, bool fine = false)
        {
            var width = fine ? .74 : 1;
            dc.DrawGeometry(null, Stroke(Ink(a, .11 * strength), (idle ? 6 : 12) * width), path);
            dc.DrawGeometry(null, Stroke(Ink(a, .25 * strength), (idle ? 4 : 7.5) * width), path);
            dc.DrawGeometry(null, Stroke(Ink(a, .64 * strength), (idle ? 2.6 : 4.5) * width), path);
            dc.DrawGeometry(null, Stroke(lamp, (idle ? 1.1 : pressed ? 2.5 : 1.85) * width), path);
        }

        static StreamGeometry Bowl(double x0, double x1, double y, double depth)
        {
            var path = new StreamGeometry();
            using (var g = path.Open())
            {
                var width = x1 - x0;
                g.BeginFigure(new Point(x0, y - depth), false, false);
                g.BezierTo(new Point(x0 + width * .14, y + depth * .32),
                    new Point(x1 - width * .14, y + depth * .32), new Point(x1, y - depth), true, false);
            }
            path.Freeze();
            return path;
        }

        if (flare)
        {
            double edge = idle ? 5 : 3.8;
            double reach = idle ? w * .24 : w * .36;
            double lift = idle ? 2.5 : Math.Min(h * .28, 9);
            for (int i = 0; i < 2; i++)
            {
                double sign = i == 0 ? 1 : -1;
                double x = i == 0 ? edge : w - edge;
                var path = new StreamGeometry();
                using (var g = path.Open())
                {
                    g.BeginFigure(new Point(x, floor - lift), false, false);
                    g.BezierTo(new Point(x, floor), new Point(x + sign * reach * .18, floor),
                        new Point(x + sign * reach, floor), true, false);
                }
                path.Freeze();
                Emit(path);
                dc.DrawEllipse(Ink(core, strength * .88), null,
                    new Point(x + sign * reach * .30, floor - .05), idle ? .9 : 1.4, idle ? .58 : .8);
            }
        }
        else
        {
            Emit(Bowl(side, w - side, floor, rise));
            if (echo)
            {
                var inset = Math.Min(w * .08, 6);
                Emit(Bowl(side + inset, w - side - inset, floor - (idle ? 3.65 : 5), rise * .83), fine: true);
            }
        }
        if (selected)
            dc.DrawEllipse(Ink(core, .94), null, new Point(w - 8, h * .5), 1.6, 1.6);
    }
}

public enum ChromeLightState { Rest, Signature, Selected, Hover, Focused, Pressed }
