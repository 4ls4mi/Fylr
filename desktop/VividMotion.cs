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

    public static void SetEnabled(DependencyObject target, bool value) => target.SetValue(EnabledProperty, value);
    public static bool GetEnabled(DependencyObject target) => (bool)target.GetValue(EnabledProperty);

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

    internal static void AnimateArtwork(FrameworkElement visual, bool active)
    {
        if (SystemParameters.HighContrast || !SystemParameters.ClientAreaAnimation) return;
        if (visual.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            if (!visual.RenderTransform.Value.IsIdentity) return;
            visual.RenderTransformOrigin = new Point(.5, .5);
            visual.RenderTransform = scale = new ScaleTransform();
        }
        var factor = active ? 1.025 : 1;
        Animate(scale, ScaleTransform.ScaleXProperty, factor);
        Animate(scale, ScaleTransform.ScaleYProperty, factor);
    }

    static void SetHighlight(Button button, bool reset = false)
    {
        if (button.Template?.FindName("VividWash", button) is not Border wash ||
            button.Template.FindName("VividContent", button) is not FrameworkElement content ||
            content.RenderTransform is not ScaleTransform scale) return;
        if (scale.IsFrozen)
        {
            scale = scale.CloneCurrentValue();
            content.RenderTransform = scale;
        }
        var active = !reset && button.IsEnabled && (button.IsMouseOver || button.IsKeyboardFocused);
        var opacity = active ? .75 : 0;
        var factor = active ? 1.035 : 1;
        if (reset || SystemParameters.HighContrast || !SystemParameters.ClientAreaAnimation)
        {
            wash.BeginAnimation(UIElement.OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            wash.Opacity = 0;
            scale.ScaleX = scale.ScaleY = 1;
            return;
        }
        Animate(wash, UIElement.OpacityProperty, opacity);
        Animate(scale, ScaleTransform.ScaleXProperty, factor);
        Animate(scale, ScaleTransform.ScaleYProperty, factor);
    }

    static void Animate(IAnimatable target, DependencyProperty property, double value) =>
        target.BeginAnimation(property, new DoubleAnimation(value, TimeSpan.FromMilliseconds(150))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
}
