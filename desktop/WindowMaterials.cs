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
}
