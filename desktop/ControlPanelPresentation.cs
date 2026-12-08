using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

internal static class ControlPanelPresentation
{
    internal static void ApplyResources(FrameworkElement surface)
    {
        surface.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Fylr.Desktop;component/ControlPanelViewTheme.xaml")
        });
    }

    internal static DockPanel Heading(string title, ImageSource artwork)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        AutomationProperties.SetAutomationId(row, "Fylr.ControlPanel.Heading");
        var icon = Icon(artwork, 30);
        icon.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        var text = Label(title, 19, emphasis: true);
        AutomationProperties.SetHeadingLevel(text, AutomationHeadingLevel.Level1);
        row.Children.Add(text);
        return row;
    }

    internal static Image Icon(ImageSource artwork, double size) => new()
    {
        Source = artwork, Width = size, Height = size, Stretch = Stretch.Uniform,
        VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
    };

    internal static TextBlock Label(string text, double size, bool emphasis = false, bool secondary = false)
    {
        var label = new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = emphasis ? FontWeights.SemiBold : FontWeights.Normal
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "FylrThemeMenuShortcut" : "FylrThemeText");
        AppTypography.SetBaseSize(label, size);
        return label;
    }

    internal static Border Card(UIElement content, Thickness padding)
    {
        var card = new Border { Child = content, Padding = padding, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9) };
        card.SetResourceReference(Border.BackgroundProperty, "FylrChromeSurface");
        card.SetResourceReference(Border.BorderBrushProperty, "FylrPanelEdge");
        return card;
    }

    internal static void Accent(Button button, Image icon, Color? color = null)
    {
        button.SetResourceReference(ActionHighlight.HighContrastProperty, "FylrMonochromeCommands");
        ActionHighlight.Apply(button, IconAccent.Brush(color ?? IconAccent.ForImage(icon.Source, Colors.SteelBlue)));
        VividMotion.DecorateIcon(button, icon);
    }
}
