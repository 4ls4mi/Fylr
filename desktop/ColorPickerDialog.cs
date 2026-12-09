using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Fylr;

// Fylr's own colour picker, in the themed dialog style, in place of the Windows colour dialog: a saturation and
// brightness field, a hue strip, a hex field and a row of ready colours.
sealed partial class FylrWindow
{
    static readonly string[] PickerSwatches =
        ["#FF6478", "#FF8A5B", "#FFC34F", "#C8E66B", "#42E6A0", "#3ED6D0", "#4FB3FF", "#6F8CFF", "#A27BFF", "#E07BFF"];

    Color? PickColor(string title, Color initial, Window? owner = null)
    {
        var (hue, saturation, value) = ToHsv(initial);
        var current = Color.FromRgb(initial.R, initial.G, initial.B);
        var updating = false;

        var content = new StackPanel();
        var top = Horizontal();
        var preview = new Border
        {
            Width = 46, Height = 46, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            BorderBrush = Edge, Margin = new Thickness(0, 0, 13, 0), VerticalAlignment = VerticalAlignment.Center
        };
        Put(top, preview);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(Text("Choose a color", 16, Ink, FontWeights.SemiBold));
        var hint = Text("Pick it in the field or type a hex value.", 13, Muted);
        hint.Margin = new Thickness(0, 4, 0, 0);
        labels.Children.Add(hint);
        var hex = PickerField("Hex color", "");
        hex.Width = 112;
        hex.MinHeight = 34;
        hex.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        hex.VerticalAlignment = VerticalAlignment.Center;
        hex.Margin = new Thickness(12, 0, 0, 0);
        Put(top, hex, Dock.Right);
        Put(top, labels);
        content.Children.Add(Pill(top, CardSurface, 10, new Thickness(14), Edge));

        // Saturation runs left to right, brightness bottom to top, over the pure hue.
        const double fieldWidth = 440, fieldHeight = 130;
        var hueFill = new SolidColorBrush();
        var field = new Grid { Width = fieldWidth, Height = fieldHeight, Cursor = Cursors.Cross, ClipToBounds = true };
        field.Children.Add(new Border { Background = hueFill, CornerRadius = new CornerRadius(8) });
        field.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0)
        });
        field.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90)
        });
        var fieldCanvas = new Canvas { IsHitTestVisible = false };
        var ring = new Ellipse { Width = 16, Height = 16, Stroke = Brushes.White, StrokeThickness = 2,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 0, Opacity = .6 } };
        fieldCanvas.Children.Add(ring);
        field.Children.Add(fieldCanvas);
        AutomationProperties.SetName(field, "Saturation and brightness");
        var fieldFrame = Pill(field, Brushes.Transparent, 9, new Thickness(0), Edge);
        fieldFrame.Margin = new Thickness(0, 14, 0, 0);
        fieldFrame.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(fieldFrame);

        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (var stop = 0; stop <= 6; stop++) rainbow.GradientStops.Add(new GradientStop(FromHsv(stop * 60 % 360, 1, 1), stop / 6.0));
        var strip = new Grid { Width = fieldWidth, Height = 14, Cursor = Cursors.Hand };
        strip.Children.Add(new Border { Background = rainbow, CornerRadius = new CornerRadius(7) });
        var stripCanvas = new Canvas { IsHitTestVisible = false };
        var knob = new Border { Width = 8, Height = 20, CornerRadius = new CornerRadius(4), BorderBrush = Brushes.White,
            BorderThickness = new Thickness(2), Margin = new Thickness(0, -3, 0, 0),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 0, Opacity = .6 } };
        stripCanvas.Children.Add(knob);
        strip.Children.Add(stripCanvas);
        strip.Margin = new Thickness(0, 12, 0, 0);
        strip.HorizontalAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetName(strip, "Hue");
        content.Children.Add(strip);

        var swatches = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var swatch in PickerSwatches)
        {
            var color = ThemeColors.Parse(swatch);
            var chip = new Button
            {
                Width = 26, Height = 26, Margin = new Thickness(3, 0, 3, 0), Cursor = Cursors.Hand, ToolTip = swatch,
                Template = ChipTemplate(), Background = new SolidColorBrush(color), BorderBrush = Edge
            };
            AutomationProperties.SetName(chip, swatch);
            chip.Click += (_, _) => { (hue, saturation, value) = ToHsv(color); Show(); };
            swatches.Children.Add(chip);
        }
        content.Children.Add(swatches);

        void Show(bool fromHex = false)
        {
            updating = true;
            current = FromHsv(hue, saturation, value);
            preview.Background = new SolidColorBrush(current);
            hueFill.Color = FromHsv(hue, 1, 1);
            Canvas.SetLeft(ring, saturation * fieldWidth - 8);
            Canvas.SetTop(ring, (1 - value) * fieldHeight - 8);
            Canvas.SetLeft(knob, hue / 360 * fieldWidth - 4);
            if (!fromHex) hex.Text = $"#{current.R:X2}{current.G:X2}{current.B:X2}";
            updating = false;
        }

        void Track(UIElement surface, Action<Point> apply)
        {
            surface.MouseLeftButtonDown += (_, args) => { surface.CaptureMouse(); apply(args.GetPosition(surface)); Show(); };
            surface.MouseMove += (_, args) =>
            {
                if (!surface.IsMouseCaptured) return;
                apply(args.GetPosition(surface));
                Show();
            };
            surface.MouseLeftButtonUp += (_, _) => surface.ReleaseMouseCapture();
        }
        Track(field, point =>
        {
            saturation = Math.Clamp(point.X / fieldWidth, 0, 1);
            value = 1 - Math.Clamp(point.Y / fieldHeight, 0, 1);
        });
        Track(strip, point => hue = Math.Clamp(point.X / fieldWidth, 0, 1) * 359.999);
        hex.TextChanged += (_, _) =>
        {
            if (updating || ThemeColors.NormalizeHex(hex.Text.Trim().StartsWith('#') ? hex.Text.Trim() : "#" + hex.Text.Trim()) is not { } typed) return;
            (hue, saturation, value) = ToHsv(ThemeColors.Parse(typed));
            Show(fromHex: true);
        };

        Show();
        var dialog = ActionDialog(title, content, "Use color", "", primaryIsDefault: true, owner: owner, bodyHeight: 460);
        return dialog.ShowDialog() == true ? current : null;
    }

    static ControlTemplate ChipTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    static string ColorHex(Color color) => string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}");

    static (double Hue, double Saturation, double Value) ToHsv(Color color)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min;
        var hue = delta == 0 ? 0 : max == r ? 60 * ((g - b) / delta % 6) : max == g ? 60 * ((b - r) / delta + 2) : 60 * ((r - g) / delta + 4);
        if (hue < 0) hue += 360;
        return (hue, max == 0 ? 0 : delta / max, max);
    }

    static Color FromHsv(double hue, double saturation, double value)
    {
        var chroma = value * saturation;
        var x = chroma * (1 - Math.Abs(hue / 60 % 2 - 1));
        var m = value - chroma;
        var (r, g, b) = (hue % 360) switch
        {
            < 60 => (chroma, x, 0.0), < 120 => (x, chroma, 0.0), < 180 => (0.0, chroma, x),
            < 240 => (0.0, x, chroma), < 300 => (x, 0.0, chroma), _ => (chroma, 0.0, x)
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}
