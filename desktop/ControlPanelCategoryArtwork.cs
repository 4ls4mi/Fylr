using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Fylr;

internal static class ControlPanelCategoryArtwork
{
    // Three layers share the same 64-unit artboard. Each silhouette stays readable
    // both in the 62px category slot and in smaller location badges.
    sealed record Mark(string Outline, string Inset, string Detail);
    static readonly Dictionary<int, Mark> Marks = new()
    {
        [5] = new( // System and Security — a single folded shield
            "M32,5 Q42,12 55,14 L53,34 Q51,48 32,59 Q13,49 11,34 L9,14 Q22,12 32,5 Z",
            "M32,10 Q42,15 50,17 L48,34 Q46,44 32,53 Z",
            "M20,31 L28,39 L44,23"),
        [3] = new( // Network and Internet — globe and two linked endpoints
            "M30,7 A23,23 0 1 1 30,53 A23,23 0 1 1 30,7 Z",
            "M41,39 A6,6 0 1 1 41,51 A6,6 0 1 1 41,39 Z M54,49 A5,5 0 1 1 54,59 A5,5 0 1 1 54,49 Z",
            "M9,26 H51 M13,39 H36 M30,9 Q17,28 29,50 M31,9 Q39,19 39,31 M44,48 L50,52"),
        [2] = new( // Hardware and Sound — speaker cone and sound waves
            "M7,24 H17 L32,12 Q35,10 35,15 V50 Q35,54 31,51 L17,40 H7 Q5,40 5,37 V27 Q5,24 7,24 Z",
            "M18,24 L29,16 V47 L18,39 Z",
            "M42,23 Q50,32 42,41 M48,16 Q62,32 48,48 M54,10 Q72,32 54,54"),
        [8] = new( // Programs — an isometric install package
            "M32,5 L56,18 V44 L32,58 L8,44 V18 Z",
            "M32,32 L55,19 V43 L32,56 Z M19,12 L42,25 V34 L36,37 V28 L14,15 Z",
            "M9,19 L32,32 L55,19 M32,32 V55 M15,39 L22,43"),
        [9] = new( // User Accounts — two distinct profiles
            "M25,8 A10,10 0 1 1 25,28 A10,10 0 1 1 25,8 Z M7,53 V48 Q7,33 25,33 Q43,33 43,48 V53 Q43,55 40,55 H10 Q7,55 7,53 Z",
            "M44,15 A8,8 0 1 1 44,31 A8,8 0 1 1 44,15 Z M43,36 Q58,35 59,48 V52 H48 V47 Q48,41 43,36 Z",
            "M14,48 Q15,40 25,40 M20,17 Q21,13 25,13"),
        [1] = new( // Appearance and Personalization — a fanned set of color samples
            "M13,10 H26 Q29,10 29,13 V48 Q29,55 21,56 Q12,56 12,48 V13 Q12,10 13,10 Z M28,40 L49,32 H54 Q57,32 57,36 V50 Q57,53 53,53 H30 Z",
            "M29,30 L40,14 Q42,12 45,14 L53,20 Q56,22 54,25 L29,49 Z",
            "M17,20 H24 M17,28 H24 M20,48 H21 M39,22 L45,26 M35,29 L41,33 M46,43 H50"),
        [6] = new( // Clock and Region — dial with a location pin
            "M28,8 A21,21 0 1 1 28,50 A21,21 0 1 1 28,8 Z",
            "M47,28 Q58,28 58,38 Q58,45 47,57 Q36,45 36,38 Q36,28 47,28 Z",
            "M28,16 V29 L20,36 M12,29 H15 M28,11 V13 M47,34 A4,4 0 1 1 47,42 A4,4 0 1 1 47,34 Z"),
        [7] = new( // Ease of Access — outstretched person and enclosing arcs
            "M32,6 A6,6 0 1 1 32,18 A6,6 0 1 1 32,6 Z M15,22 Q13,19 16,18 L29,23 H35 L48,18 Q52,17 50,21 L39,30 L37,38 L46,51 Q48,55 44,56 L32,44 L21,56 Q16,56 18,52 L27,38 L25,30 Z",
            "M11,29 Q6,36 12,46 L9,48 Q1,37 8,26 Z M53,29 L56,26 Q63,37 55,48 L52,46 Q58,36 53,29 Z",
            "M28,28 L32,31 L36,28 M32,31 V39")
    };

    static readonly Dictionary<(int Category, string Style, bool Alternate), DrawingImage> Cache = new();

    static Color Mix(Color a, Color b, double weight) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * weight),
        (byte)(a.G + (b.G - a.G) * weight),
        (byte)(a.B + (b.B - a.B) * weight));

    internal static Color Accent(int category)
    {
        if (SystemParameters.HighContrast) return SystemColors.WindowTextColor;
        var (a, b, core) = AfterglowFamily.Colors(ThemeColors.FileStyle);
        var weight = category switch { 5 => .12, 9 => .8, 3 => .36, 2 => .68, 1 => .52, 6 => .62, 7 => .28, _ => .44 };
        return Mix(Mix(a, b, weight), core, .20);
    }

    internal static ImageSource Create(int category)
    {
        if (!Marks.TryGetValue(category, out var mark)) return ControlPanelIcons.Create("ControlPanel");
        var style = TileStyles.Normalize(ThemeColors.FileStyle);
        bool contrast = SystemParameters.HighContrast;
        if (!contrast && Cache.TryGetValue((category, style, AfterglowFamily.Alternate), out var cached)) return cached;

        var (a, b, core) = AfterglowFamily.Colors(style);
        var primary = Accent(category);
        var dark = Color.FromRgb(24, 25, 32);
        var fill = contrast ? SystemColors.WindowBrush : Gradient(Mix(dark, a, .32), dark, 80);
        var inset = contrast ? SystemColors.WindowBrush : Gradient(Mix(dark, b, .39), Mix(dark, a, .12), 68);
        Brush edge = contrast ? SystemColors.WindowTextBrush : new LinearGradientBrush(primary, core, 70);
        Brush detail = contrast ? SystemColors.WindowTextBrush : new LinearGradientBrush(core, b, 70);
        var contour = Geometry.Parse(mark.Outline);
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 64, 64));
            if (!contrast)
            {
                var glow = new SolidColorBrush(Color.FromArgb(55, a.R, a.G, a.B));
                dc.DrawGeometry(null, Stroke(glow, 8), contour);
            }
            dc.DrawGeometry(fill, Stroke(edge, 2.4), contour);
            dc.DrawGeometry(inset, Stroke(edge, contrast ? 1.8 : 1.15), Geometry.Parse(mark.Inset));
            dc.DrawGeometry(null, Stroke(detail, 2.4), Geometry.Parse(mark.Detail));
        }
        var image = new DrawingImage(group);
        image.Freeze();
        if (!contrast) Cache[(category, style, AfterglowFamily.Alternate)] = image;
        return image;
    }

    static Brush Gradient(Color light, Color shadow, double slope) =>
        new LinearGradientBrush(light, shadow, slope);

    static Pen Stroke(Brush brush, double width) =>
        new(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
}
