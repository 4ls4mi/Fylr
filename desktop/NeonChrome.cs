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
