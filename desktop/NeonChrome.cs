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
    public static readonly DependencyProperty PreviewHoverProperty = DependencyProperty.RegisterAttached(
        "PreviewHover", typeof(bool), typeof(NeonChrome), new PropertyMetadata(false, (target, args) =>
        {
            if (target is System.Windows.Controls.Button button && VividMotion.GetEnabled(button))
                VividMotion.UpdateHover(button);
        }));

    public string StyleKey { get => (string)GetValue(StyleKeyProperty); set => SetValue(StyleKeyProperty, value); }
    public Color Tone { get => (Color)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }
    public Color Secondary { get => (Color)GetValue(SecondaryProperty); set => SetValue(SecondaryProperty, value); }
    public ChromeLightState State { get => (ChromeLightState)GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public static bool GetSigned(DependencyObject target) => (bool)target.GetValue(SignedProperty);
    public static void SetSigned(DependencyObject target, bool value) => target.SetValue(SignedProperty, value);
    public static bool GetSelected(DependencyObject target) => (bool)target.GetValue(SelectedProperty);
    public static void SetSelected(DependencyObject target, bool value) => target.SetValue(SelectedProperty, value);
    public static bool GetPreviewHover(DependencyObject target) => (bool)target.GetValue(PreviewHoverProperty);
    public static void SetPreviewHover(DependencyObject target, bool value) => target.SetValue(PreviewHoverProperty, value);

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

        var a = Tone;
        var b = Secondary;
        bool rail = StyleKey == TileStyles.InkAndEnamel, dusk = StyleKey == TileStyles.SmokedViolet;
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
        if (focused || pressed)
        {
            var ring = new Rect(4.5, 4.5, w - 9, h - 9);
            var pen = new Pen(Ink(Colors.White, focused ? .86 : .48), .9);
            if (focused) pen.DashStyle = DashStyles.Dash;
            dc.DrawRoundedRectangle(null, pen, ring, 2.5, 2.5);
        }
    }
}

public enum ChromeLightState { Rest, Signature, Selected, Hover, Focused, Pressed }
