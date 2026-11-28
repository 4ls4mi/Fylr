using System;
using System.ComponentModel;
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
        if (button.GetValue(IconMotionProperty) is IconMotion icon) icon.Update();
    }

    static readonly DependencyProperty IconMotionProperty = DependencyProperty.RegisterAttached(
        "IconMotion", typeof(IconMotion), typeof(VividMotion));

    public static void DecorateIcon(Button button, FrameworkElement icon)
    {
        if (button.GetValue(IconMotionProperty) == null)
            button.SetValue(IconMotionProperty, new IconMotion(button, icon));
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
        var factor = active && button.GetValue(IconMotionProperty) == null ? 1.035 : 1;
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

    sealed class IconMotion
    {
        static readonly DependencyPropertyDescriptor PressedProperty = DependencyPropertyDescriptor.FromProperty(Button.IsPressedProperty, typeof(Button));
        readonly Button button;
        readonly FrameworkElement icon;
        readonly ScaleTransform scale = new();
        readonly TranslateTransform lift = new();
        Window? owner;
        bool observing;
        bool pointerOver;
        int state = -1;

        public IconMotion(Button button, FrameworkElement icon)
        {
            this.button = button;
            this.icon = icon;
            var transform = new TransformGroup();
            transform.Children.Add(icon.RenderTransform);
            transform.Children.Add(scale);
            transform.Children.Add(lift);
            icon.RenderTransform = transform;
            icon.RenderTransformOrigin = new Point(.5, .5);
            button.Loaded += Loaded;
            button.Unloaded += Unloaded;
            button.MouseEnter += Pointer;
            button.MouseLeave += Pointer;
            button.IsKeyboardFocusedChanged += Availability;
            button.IsEnabledChanged += Availability;
            button.IsVisibleChanged += Availability;
            if (button.IsLoaded) Start();
        }

        void Loaded(object sender, RoutedEventArgs args) => Start();
        void Pointer(object sender, RoutedEventArgs args)
        {
            pointerOver = args.RoutedEvent == UIElement.MouseEnterEvent;
            Update();
        }
        void Availability(object sender, DependencyPropertyChangedEventArgs args) => Update();
        void OwnerChanged(object? sender, EventArgs args) => Update();
        void DisplayChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is not (nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))) return;
            if (button.Dispatcher.CheckAccess()) Update();
            else if (!button.Dispatcher.HasShutdownStarted) button.Dispatcher.BeginInvoke(Update);
        }

        void Start()
        {
            if (observing) return;
            observing = true;
            pointerOver = button.IsMouseOver;
            owner = Window.GetWindow(button);
            if (owner != null)
            {
                owner.Activated += OwnerChanged;
                owner.Deactivated += OwnerChanged;
                owner.StateChanged += OwnerChanged;
            }
            PressedProperty.AddValueChanged(button, OwnerChanged);
            SystemParameters.StaticPropertyChanged += DisplayChanged;
            Update();
        }

        void Unloaded(object sender, RoutedEventArgs args)
        {
            if (!observing) return;
            observing = false;
            PressedProperty.RemoveValueChanged(button, OwnerChanged);
            SystemParameters.StaticPropertyChanged -= DisplayChanged;
            if (owner != null)
            {
                owner.Activated -= OwnerChanged;
                owner.Deactivated -= OwnerChanged;
                owner.StateChanged -= OwnerChanged;
                owner = null;
            }
            Update();
        }

        public void Update()
        {
            var next = !observing || !button.IsVisible || !button.IsEnabled || !GetEnabled(button) ||
                SystemParameters.HighContrast || !SystemParameters.ClientAreaAnimation ||
                owner is { IsActive: false } || owner?.WindowState == WindowState.Minimized ? 0 :
                button.IsPressed ? 3 : (pointerOver || button.IsKeyboardFocused) ? 2 : 1;
            if (next == state) return;
            state = next;
            if (state == 0)
            {
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                lift.BeginAnimation(TranslateTransform.YProperty, null);
                return;
            }
            if (state == 1)
            {
                var breath = new DoubleAnimation(1, 1.075, TimeSpan.FromMilliseconds(2100))
                {
                    AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, breath);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, breath);
                Animate(lift, TranslateTransform.YProperty, 0);
                return;
            }
            var size = state == 3 ? .86 : 1.15;
            Animate(scale, ScaleTransform.ScaleXProperty, size);
            Animate(scale, ScaleTransform.ScaleYProperty, size);
            Animate(lift, TranslateTransform.YProperty, state == 3 ? 1 : -1.5);
        }
    }
}
