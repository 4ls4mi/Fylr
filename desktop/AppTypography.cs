using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Documents;

namespace Fylr;

public static class AppTypography
{
    static readonly Dictionary<double, object> sizeKeys = new();
    static int scale = 100;

    public static readonly DependencyProperty BaseSizeProperty = DependencyProperty.RegisterAttached(
        "BaseSize", typeof(double), typeof(AppTypography), new PropertyMetadata(0d, BaseSizeChanged));

    public static void SetBaseSize(DependencyObject target, double value) => target.SetValue(BaseSizeProperty, value);
    public static double GetBaseSize(DependencyObject target) => (double)target.GetValue(BaseSizeProperty);

    internal static int NormalizeScale(int value) => Math.Clamp(value, 85, 125);

    internal static void Apply(int value, ResourceDictionary resources)
    {
        scale = NormalizeScale(value);
        foreach (var (size, key) in sizeKeys)
        {
            var scaled = size * scale / 100;
            if (!Equals(resources[key], scaled)) resources[key] = scaled;
        }
        if (SystemParameters.HighContrast) resources["FylrTextShadow"] = null;
        else resources.Remove("FylrTextShadow");
    }

    static void BaseSizeChanged(DependencyObject target, DependencyPropertyChangedEventArgs change)
    {
        if (target is not FrameworkElement element || change.NewValue is not double size) return;
        if (size <= 0)
        {
            element.ClearValue(TextElement.FontSizeProperty);
            return;
        }
        var resources = Application.Current?.Resources;
        if (resources == null)
        {
            element.SetValue(TextElement.FontSizeProperty, size * scale / 100);
            return;
        }
        if (!sizeKeys.TryGetValue(size, out var key)) sizeKeys.Add(size, key = new object());
        if (!resources.Contains(key)) resources[key] = size * scale / 100;
        element.SetResourceReference(TextElement.FontSizeProperty, key);
    }
}
