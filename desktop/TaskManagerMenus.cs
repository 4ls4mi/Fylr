using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    // A quick action in the icon row at the top of a Task Manager right-click menu.
    internal sealed record MenuIcon(string Tip, string Glyph, string Tone, Action Click, bool Enabled = true);

    sealed partial class TaskManagerPage
    {
        // One menu row of small icon buttons (with tooltips) for the most frequent actions, so the menu below stays short.
        // Each button gets the soft icon-coloured hover wash the rest of Fylr's menus use.
        static MenuItem IconRow(params MenuIcon[] icons)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 6, 4) };
            var row = new MenuItem { Header = panel, Focusable = false, StaysOpenOnClick = true };
            var template = new ControlTemplate(typeof(MenuItem));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            template.VisualTree = presenter;
            row.Template = template;
            foreach (var icon in icons)
            {
                var accent = BrushOf(icon.Tone);
                var color = ((SolidColorBrush)accent).Color;
                var hover = new SolidColorBrush(Color.FromArgb(69, color.R, color.G, color.B));
                var pressed = new SolidColorBrush(Color.FromArgb(103, color.R, color.G, color.B));
                var button = new Border
                {
                    Width = 38, Height = 32, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 4, 0),
                    Background = Brushes.Transparent, Cursor = icon.Enabled ? Cursors.Hand : Cursors.Arrow,
                    Child = Glyph(icon.Glyph, 16, accent),
                    ToolTip = icon.Tip, Opacity = icon.Enabled ? 1 : 0.4
                };
                System.Windows.Automation.AutomationProperties.SetName(button, icon.Tip);
                if (icon.Enabled)
                {
                    button.MouseEnter += (_, _) => button.Background = hover;
                    button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
                    button.MouseLeftButtonDown += (_, e) => { button.Background = pressed; e.Handled = true; };
                    button.MouseLeftButtonUp += (_, e) =>
                    {
                        e.Handled = true;
                        button.Background = Brushes.Transparent;
                        if (FindMenu(row) is { } menu) menu.IsOpen = false;
                        icon.Click();
                    };
                }
                panel.Children.Add(button);
            }
            return row;
        }

        static System.Windows.Controls.ContextMenu? FindMenu(DependencyObject? item)
        {
            while (item != null && item is not System.Windows.Controls.ContextMenu) item = LogicalTreeHelper.GetParent(item) ?? VisualTreeHelper.GetParent(item);
            return item as System.Windows.Controls.ContextMenu;
        }
    }
}
