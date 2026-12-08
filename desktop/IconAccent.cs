using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fylr;

// Keep the state color tied to the artwork, including artwork populated after
// a tile has entered the viewport. Extraction is cached by image identity.
internal static class IconAccent
{
    sealed record Sample(Color? Color);
    static readonly ConditionalWeakTable<ImageSource, Sample> ColorsBySource = new();
    static readonly DependencyProperty AccentProperty = DependencyProperty.RegisterAttached("Accent",
        typeof(Color?), typeof(IconAccent), new PropertyMetadata(null, OnAccentChanged));
    static readonly RoutedEvent Changed = EventManager.RegisterRoutedEvent("IconAccentChanged",
        RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(IconAccent));

    internal static void Set(DependencyObject element, Color color) => element.SetValue(AccentProperty, color);

    internal static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    internal static Color ForImage(ImageSource? source, Color fallback) =>
        source == null ? fallback : ColorsBySource.GetValue(source, static value => new Sample(Read(value))).Color ?? fallback;

    internal static Color ForVisual(FrameworkElement visual, Color fallback) =>
        FindArtworkColor(visual, fallback) ?? fallback;

    internal static void Observe(FrameworkElement owner, FrameworkElement artwork, Color fallback, Action<Color> update)
    {
        Color? current = null;
        owner.AddHandler(Changed, new RoutedEventHandler((_, _) => Refresh()));
        Refresh();

        void Refresh()
        {
            var next = ForVisual(artwork, fallback);
            if (current == next) return;
            current = next;
            update(next);
        }
    }

    static void OnAccentChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is UIElement visual) visual.RaiseEvent(new RoutedEventArgs(Changed));
    }

    static Color? FindArtworkColor(FrameworkElement visual, Color fallback)
    {
        if (visual.GetValue(AccentProperty) is Color accent) return accent;
        if (visual is Image { Source: { } image }) return ForImage(image, fallback);
        if (visual is TextBlock { Foreground: SolidColorBrush solid } glyph &&
            (glyph.FontFamily.Source.Contains("Symbol", StringComparison.OrdinalIgnoreCase) ||
             glyph.FontFamily.Source.Contains("Fluent", StringComparison.OrdinalIgnoreCase) ||
             glyph.FontFamily.Source.Contains("MDL2", StringComparison.OrdinalIgnoreCase))) return solid.Color;
        if (visual is Decorator { Child: FrameworkElement child }) return FindArtworkColor(child, fallback);
        if (visual is Viewbox { Child: FrameworkElement scaled }) return FindArtworkColor(scaled, fallback);
        if (visual is Panel panel)
            foreach (var childElement in panel.Children)
                if (childElement is FrameworkElement element && FindArtworkColor(element, fallback) is { } color) return color;
        return null;
    }

    static Color? Read(ImageSource source)
    {
        const int side = 24, buckets = 24;
        if (!(source.Width > 0 && source.Height > 0)) return null;
        var size = Math.Max(source.Width, source.Height);
        var width = Math.Max(1, source.Width / size * side);
        var height = Math.Max(1, source.Height / size * side);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
            drawing.DrawImage(source, new Rect((side - width) / 2, (side - height) / 2, width, height));
        var bitmap = new RenderTargetBitmap(side, side, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var buffer = new byte[side * side * 4];
        bitmap.CopyPixels(buffer, side * 4, 0);
        Span<double> weight = stackalloc double[buckets];
        Span<double> red = stackalloc double[buckets], green = stackalloc double[buckets], blue = stackalloc double[buckets];
        weight.Clear(); red.Clear(); green.Clear(); blue.Clear();
        for (int i = 0; i < buffer.Length; i += 4)
        {
            var alpha = buffer[i + 3];
            if (alpha < 62) continue;
            var r = buffer[i + 2] / (double)alpha;
            var g = buffer[i + 1] / (double)alpha;
            var b = buffer[i] / (double)alpha;
            var brightest = Math.Max(r, Math.Max(g, b));
            var difference = brightest - Math.Min(r, Math.Min(g, b));
            if (brightest < .16 || difference < .12) continue;
            var hue = brightest == r ? (g - b) / difference : brightest == g ? 2 + (b - r) / difference : 4 + (r - g) / difference;
            var bucket = ((int)Math.Round((hue + 6) * buckets / 6)) % buckets;
            var contribution = difference * Math.Sqrt(brightest) * alpha;
            weight[bucket] += contribution;
            red[bucket] += contribution * r;
            green[bucket] += contribution * g;
            blue[bucket] += contribution * b;
        }
        int winning = -1;
        var winningWeight = 0d;
        for (var i = 0; i < buckets; i++)
        {
            var combined = weight[i] + .55 * (weight[(i + buckets - 1) % buckets] + weight[(i + 1) % buckets]);
            if (combined > winningWeight) (winning, winningWeight) = (i, combined);
        }
        if (winning < 0 || winningWeight < 90) return null;
        var previous = (winning + buckets - 1) % buckets;
        var next = (winning + 1) % buckets;
        var total = weight[winning] + weight[previous] + weight[next];
        var channels = new[] { (red[winning] + red[previous] + red[next]) / total,
            (green[winning] + green[previous] + green[next]) / total, (blue[winning] + blue[previous] + blue[next]) / total };
        var gain = Math.Max(1, .68 / Math.Max(channels[0], Math.Max(channels[1], channels[2])));
        return Color.FromRgb(Channel(channels[0]), Channel(channels[1]), Channel(channels[2]));

        byte Channel(double value) => (byte)Math.Clamp(Math.Round(value * gain * 255), 0, 255);
    }

    internal static SolidColorBrush Fill(Color color, bool selected) =>
        Brush(Color.FromArgb(selected ? (byte)103 : (byte)69, color.R, color.G, color.B));
}
