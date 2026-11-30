using System;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Fylr;

public sealed class ChoiceDisplayConverter : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var value = values[0];
        var path = values[1] as string;
        if (values[1] is ComboBoxItem container)
            path = (ItemsControl.ItemsControlFromItemContainer(container) as ComboBox)?.DisplayMemberPath;
        if (value is ComboBoxItem item) value = item.Content;
        if (value == null || value == DependencyProperty.UnsetValue) return "";
        if (value is UIElement || value is string) return value;
        if (string.IsNullOrEmpty(path))
            foreach (var label in new[] { "Label", "Name", "DisplayName" })
                if (value.GetType().GetProperty(label) != null) { path = label; break; }
        if (!string.IsNullOrEmpty(path))
        {
            foreach (var segment in path.Split('.'))
            {
                if (value == null) return "";
                var property = value.GetType().GetProperty(segment, BindingFlags.Instance | BindingFlags.Public);
                if (property == null) return "";
                value = property.GetValue(value);
            }
            return value;
        }
        return value;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
