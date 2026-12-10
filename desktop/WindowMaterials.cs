using System;
using System.Windows;
using System.Windows.Media;

namespace Fylr;

static class WindowMaterials
{
    internal static bool IsNew(string name) => name is "Carbon Satin" or "Midnight Glass" or "Ocean Glass" or "Copper Glass";
    internal static bool IsGlass(string name) => IsNew(name) && name != "Carbon Satin";
    internal static Brush Surface(string name, bool backdrop, bool card = false)
    {
        var baseColor = ThemeColors.Parse(name switch
        {
            "Midnight Glass" => card ? "#30324F" : "#1B1D33",
            "Ocean Glass" => card ? "#25464E" : "#142D36",
            "Copper Glass" => card ? "#493A32" : "#30231F",
            _ => card ? "#303238" : "#202126"
        });
        var bottom = baseColor;
        bottom.R = (byte)Math.Max(0,bottom.R-8);
        bottom.G = (byte)Math.Max(0,bottom.G-8);
        bottom.B = (byte)Math.Max(0,bottom.B-8);
        if (backdrop && IsGlass(name)) { baseColor.A=205; bottom.A=225; }
        return new LinearGradientBrush(baseColor,bottom,90);
    }

    internal static LinearGradientBrush Reflect(Color top, Color bottom, double intensity)
    {
        var reflected = Color.FromRgb(247, 249, 254);
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(.12, 1) };
        Add(0, reflected, .29);
        Add(.018, reflected, .135);
        Add(.051, reflected, .066);
        Add(.155, reflected, .018);
        Add(.52, reflected, 0);
        // The closing shade is drawn for dark surfaces. On a white (light design) surface it turned whole bars and
        // cards grey, so a light surface only gets a faint one.
        var lightSurface = Math.Min(top.R, Math.Min(top.G, top.B)) > 200 && Math.Min(bottom.R, Math.Min(bottom.G, bottom.B)) > 200;
        Add(1, Colors.Black, lightSurface ? .035 : .12);
        brush.Freeze();
        return brush;

        void Add(double position, Color light, double amount)
        {
            // An edge reflection changes the surface's color while keeping the tint's original opacity.
            var alpha = (byte)Math.Round(top.A + (bottom.A - top.A) * position);
            var body = FylrWindow.Blend(top, bottom, position, alpha);
            brush.GradientStops.Add(new GradientStop(FylrWindow.Blend(body, light, amount * intensity, alpha), position));
        }
    }
}
