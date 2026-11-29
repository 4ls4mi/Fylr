using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Fylr;

public static class VividMotion
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(VividMotion), new PropertyMetadata(false, Changed));
    static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(FrameworkElement), typeof(VividMotion));

    public static void SetEnabled(DependencyObject target, bool value) => target.SetValue(EnabledProperty, value);
    public static bool GetEnabled(DependencyObject target) => (bool)target.GetValue(EnabledProperty);
    public static void DecorateIcon(Button button, FrameworkElement icon) => button.SetValue(IconProperty, icon);

    static void Changed(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not Button button) return;
        if ((bool)args.NewValue)
        {
            button.MouseEnter += Update;
            button.MouseLeave += Update;
            button.IsKeyboardFocusedChanged += FocusChanged;
            button.IsEnabledChanged += FocusChanged;
        }
        else
        {
            button.MouseEnter -= Update;
            button.MouseLeave -= Update;
            button.IsKeyboardFocusedChanged -= FocusChanged;
            button.IsEnabledChanged -= FocusChanged;
            SetHighlight(button, reset: true);
        }
    }

    static void Update(object sender, RoutedEventArgs args) => SetHighlight((Button)sender);
    static void FocusChanged(object sender, DependencyPropertyChangedEventArgs args) => SetHighlight((Button)sender);

    static void SetHighlight(Button button, bool reset = false)
    {
        var active = !reset && button.IsEnabled && (button.IsMouseOver || button.IsKeyboardFocused);
        var animate = !reset && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        if (button.Template?.FindName("VividWash", button) is Border wash)
            Transition(wash, UIElement.OpacityProperty, active && animate ? .75 : 0, animate);
        var graphic = button.GetValue(IconProperty) as FrameworkElement ??
            button.Template?.FindName("VividContent", button) as FrameworkElement;
        if (graphic != null) ScaleArtwork(graphic, active && animate ? 1.035 : 1, animate);
    }

    internal static void ScaleArtwork(FrameworkElement visual, double factor, bool animate)
    {
        if (visual.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            if (factor == 1 || !visual.RenderTransform.Value.IsIdentity) return;
            visual.RenderTransformOrigin = new Point(.5, .5);
            visual.RenderTransform = scale = new ScaleTransform();
        }
        Transition(scale, ScaleTransform.ScaleXProperty, factor, animate);
        Transition(scale, ScaleTransform.ScaleYProperty, factor, animate);
    }

    // The final value is the base value. Clocks only run while an interaction is transitioning.
    static void Transition<T>(T target, DependencyProperty property, double value, bool animate)
        where T : DependencyObject, IAnimatable
    {
        var current = (double)target.GetValue(property);
        target.SetValue(property, value);
        target.BeginAnimation(property, animate && current != value ? Tween(current, value) : null);
    }

    static DoubleAnimation Tween(double from, double to) => new(from, to, TimeSpan.FromMilliseconds(100))
        { FillBehavior = FillBehavior.Stop };
}
