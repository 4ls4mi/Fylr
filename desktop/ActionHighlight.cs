using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

public static class ActionHighlight
{
    const byte HoverOpacity = 69; // The context menu's 27 percent wash.
    const byte PressedOpacity = 103;

    public static readonly DependencyProperty HasAccentProperty = DependencyProperty.RegisterAttached(
        "HasAccent", typeof(bool), typeof(ActionHighlight), new PropertyMetadata(false));

    public static bool GetHasAccent(DependencyObject element) => (bool)element.GetValue(HasAccentProperty);
    public static void SetHasAccent(DependencyObject element, bool value) => element.SetValue(HasAccentProperty, value);

    public static readonly DependencyProperty HighContrastProperty = DependencyProperty.RegisterAttached(
        "HighContrast", typeof(bool), typeof(ActionHighlight), new PropertyMetadata(false));

    public static bool GetHighContrast(DependencyObject element) => (bool)element.GetValue(HighContrastProperty);
    public static void SetHighContrast(DependencyObject element, bool value) => element.SetValue(HighContrastProperty, value);

    internal static void Apply(Control control, Brush accent)
    {
        if (accent is not SolidColorBrush solid) return;
        var color = solid.Color;
        control.Resources["FylrActionHoverFill"] = Fill(HoverOpacity);
        control.Resources["FylrActionPressedFill"] = Fill(PressedOpacity);
        control.Resources["FylrActionAccent"] = accent;
        SetHasAccent(control, true);

        SolidColorBrush Fill(byte alpha)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }
    }
}
