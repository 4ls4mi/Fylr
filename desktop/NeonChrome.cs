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
        var core = ThemeColors.Vivid ? AfterglowFamily.Colors(StyleKey).Core : Colors.White;
        double strength = idle ? .72 : selected ? .92 : 1;
        bool echo = StyleKey == TileStyles.InkAndEnamel;
        bool flare = StyleKey == TileStyles.SmokedViolet;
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

        StreamGeometry Bowl(double x0, double x1, double y, double depth)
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
