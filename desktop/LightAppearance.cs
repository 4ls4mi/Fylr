using System;
using System.Windows;
using System.Windows.Media;

namespace Fylr;

// Fylr's colours were drawn for dark surfaces. On a light appearance (Porcelain Orbit, or Follow Windows while Windows
// is light) the pastel action tones and light text need a deeper shade to stay readable. Dark appearances are untouched.
static class LightAppearance
{
    internal static bool Active => !SystemParameters.HighContrast &&
        (WindowsAppearance.Active ? WindowsAppearance.Light : ModernDesign.Active && ModernDesign.Light);

    // The same hue, deep enough to read as a glyph or label on a white surface.
    internal static Color Deepen(Color color)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var lightness = (max + min) / 2;
        var chroma = max - min;
        if (chroma < .04) return lightness > .42 ? Color.FromArgb(color.A, 96, 102, 112) : color;
        var saturation = chroma / (1 - Math.Abs(2 * lightness - 1));
        var hue = max == r ? ((g - b) / chroma + 6) % 6 : max == g ? (b - r) / chroma + 2 : (r - g) / chroma + 4;
        // Yellows and greens look brighter than blues at the same lightness, so they go a little deeper.
        var limit = hue is > .7 and < 3.2 ? .33 : .40;
        if (lightness <= limit) return color;
        lightness = limit;
        saturation = Math.Clamp(saturation, .55, .82);
        var c = (1 - Math.Abs(2 * lightness - 1)) * saturation;
        var x = c * (1 - Math.Abs(hue % 2 - 1));
        var m = lightness - c / 2;
        var (r1, g1, b1) = hue < 1 ? (c, x, 0d) : hue < 2 ? (x, c, 0d) : hue < 3 ? (0d, c, x) : hue < 4 ? (0d, x, c) : hue < 5 ? (x, 0d, c) : (c, 0d, x);
        return Color.FromArgb(color.A, Channel(r1 + m), Channel(g1 + m), Channel(b1 + m));

        static byte Channel(double value) => (byte)Math.Clamp(Math.Round(value * 255), 0, 255);
    }

    internal static Color Tone(Color color) => Active ? Deepen(color) : color;

    internal static string Tone(string hex)
    {
        if (!Active) return hex;
        var color = Deepen(ThemeColors.Parse(hex));
        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }
}
