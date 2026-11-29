using System.Windows;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    static readonly Geometry FrostFolder = ArtworkGeometry("M 2,16 Q 2,9 9,9 H 29 Q 33,9 36,12 L 42,17 H 89 Q 98,17 98,26 V 88 Q 98,95 91,95 H 9 Q 2,95 2,88 Z");
    static readonly Geometry SignalFolder = ArtworkGeometry("M 2,13 L 8,7 H 28 L 37,16 H 90 L 98,24 V 83 L 85,96 H 9 L 2,89 Z");
    static readonly Geometry AfterglowFolder = ArtworkGeometry("M 2,23 Q 2,9 15,9 H 29 Q 34,9 40,16 L 44,20 H 83 Q 98,20 98,36 V 76 Q 98,96 77,96 H 22 Q 2,96 2,77 Z");
    static readonly Geometry FrostPaper = ArtworkGeometry("M 12,3 H 65 L 90,28 V 89 Q 90,97 82,97 H 12 Q 4,97 4,89 V 11 Q 4,3 12,3 Z");
    static readonly Geometry SignalPaper = ArtworkGeometry("M 4,10 L 11,3 H 65 L 90,28 V 84 L 77,97 H 11 L 4,90 Z");
    static readonly Geometry AfterglowPaper = ArtworkGeometry("M 17,3 H 65 L 90,28 V 76 Q 90,97 69,97 H 25 Q 4,97 4,76 V 16 Q 4,3 17,3 Z");
    static readonly Geometry FrostPocket = ArtworkGeometry("M 2,40 Q 2,29 13,29 H 77 Q 90,29 98,22 V 98 H 2 Z");
    static readonly Geometry SignalPocket = ArtworkGeometry("M 2,31 H 42 L 47,26 H 87 L 98,24 V 99 H 2 Z");
    static readonly Geometry AfterglowPocket = ArtworkGeometry("M 0,56 C 21,37 37,43 62,35 Q 82,30 99,25 V 98 H 0 Z");
    static readonly Geometry FrostFold = ArtworkGeometry("M 4,22 Q 28,29 57,21 L 66,17 V 25 Q 39,33 4,29 Z");
    static readonly Geometry SignalFold = ArtworkGeometry("M 10,6 H 16 V 90 L 11,95 L 6,89 V 11 Z");
    static readonly Geometry AfterglowEdge = ArtworkGeometry("M 0,77 C 24,70 55,96 99,61 V 99 H 0 Z");

    static readonly Geometry ArcPocket = ArtworkGeometry("M 0,54 C 19,37 44,43 64,35 Q 84,28 99,25 V 99 H 0 Z");
    static readonly Geometry EchoPocket = ArtworkGeometry("M 0,44 C 28,32 61,43 99,26 V 99 H 0 Z");
    static readonly Geometry FlarePocket = ArtworkGeometry("M 0,50 Q 25,31 50,39 Q 76,42 99,26 V 99 H 0 Z");
    static readonly Geometry ArcSill = ArtworkGeometry("M 0,75 C 23,77 63,96 100,59 V 99 H 0 Z");
    static readonly Geometry EchoSill = ArtworkGeometry("M 0,76 Q 49,93 99,71 V 99 H 0 Z");
    static readonly Geometry FlareSill = ArtworkGeometry("M 0,58 C 12,84 26,86 50,88 C 75,84 89,77 100,59 V 99 H 0 Z");

    static Geometry TileSilhouette(string style, bool folder)
    {
        if (TileStyles.IsAfterglowVariant(style)) return folder ? AfterglowFolder : AfterglowPaper;
        return style switch
        {
            TileStyles.Frostline => folder ? FrostFolder : FrostPaper,
            TileStyles.Signal => folder ? SignalFolder : SignalPaper,
            TileStyles.Afterglow => folder ? AfterglowFolder : AfterglowPaper,
            _ => folder ? style == TileStyles.InkAndEnamel ? InkFolder : SoftFolder : PaperShape
        };
    }

    static DrawingGroup DrawDirectionFace(string style, bool folder, bool alternate, Geometry silhouette)
    {
        var signal = style == TileStyles.Signal;
        var afterglow = style == TileStyles.Afterglow;
        var palette = TileStyles.Palette(style);
        var face = ThemeColors.Parse(palette.Face);
        var shadow = ThemeColors.Parse(palette.Shadow);
        var accent = ThemeColors.Parse(palette.Accent);
        var light = ThemeColors.Parse(palette.Highlight);
        var trim = ThemeColors.Parse(palette.Trim);
        if (alternate) face = Blend(face, light, .045, 255);
        var surface = new DrawingGroup { ClipGeometry = silhouette };
        using (var dc = surface.Open())
        {
            dc.DrawGeometry(new LinearGradientBrush(Blend(face, accent, .34, 255), shadow, 85), null, silhouette);
            var panel = new LinearGradientBrush { StartPoint = new Point(.18, 0), EndPoint = new Point(.72, 1) };
            panel.GradientStops.Add(new GradientStop(Blend(face, light, signal ? .035 : .13, 255), 0));
            panel.GradientStops.Add(new GradientStop(face, .40));
            panel.GradientStops.Add(new GradientStop(shadow, .90));
            panel.GradientStops.Add(new GradientStop(Blend(shadow, accent, afterglow ? .38 : .05, 255), 1));
            var front = folder ? signal ? SignalPocket : afterglow ? AfterglowPocket : FrostPocket : silhouette;
            dc.DrawGeometry(panel, new Pen(new SolidColorBrush(Blend(trim, light, .15, signal ? (byte)85 : (byte)130)), .65), front);

            if (signal)
            {
                dc.DrawGeometry(new SolidColorBrush(Blend(face, accent, .19, 190)), null, SignalFold);
            }
            else if (afterglow)
            {
                var bloom = new LinearGradientBrush(Colors.Transparent, Blend(accent, shadow, .20, 125), 90);
                dc.DrawGeometry(bloom, null, AfterglowEdge);
            }
            else if (!folder)
            {
                dc.DrawGeometry(new SolidColorBrush(Blend(accent, light, .23, 28)), null, FrostFold);
            }
            if (!folder)
            {
                dc.DrawGeometry(new LinearGradientBrush(Blend(face, light, .38, 255), face, 68),
                    new Pen(new SolidColorBrush(Blend(trim, light, .20, 177)), .75), PaperFold);
            }
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Blend(trim, light, .03, 168)), .85), silhouette);
        }
        return surface;
    }

    static DrawingGroup DrawAfterglowFace(string style, bool folder, bool alternate, Geometry silhouette)
    {
        string geometry = TileStyles.GeometryKey(style);
        bool echo = geometry == TileStyles.InkAndEnamel;
        bool flare = geometry == TileStyles.SmokedViolet;
        var (a, b, core) = AfterglowFamily.Colors(style);
        var graphite = Color.FromRgb(18, 19, 29);
        var face = Blend(graphite, a, alternate ? .20 : .17, 255);
        var shadow = Blend(Color.FromRgb(14, 14, 23), a, .075, 255);
        var back = Blend(face, a, .28, 255);
        var surface = new DrawingGroup { ClipGeometry = silhouette };
        using (var dc = surface.Open())
        {
            dc.DrawGeometry(new LinearGradientBrush(back, shadow, 84), null, silhouette);
            var panel = new LinearGradientBrush { StartPoint = new Point(.15, .04), EndPoint = new Point(.77, 1) };
            panel.GradientStops.Add(new GradientStop(Blend(face, core, .10, 255), 0));
            panel.GradientStops.Add(new GradientStop(face, .38));
            panel.GradientStops.Add(new GradientStop(shadow, .77));
            panel.GradientStops.Add(new GradientStop(Blend(shadow, b, .35, 255), 1));
            var pocket = echo ? EchoPocket : flare ? FlarePocket : ArcPocket;
            dc.DrawGeometry(panel, new Pen(new SolidColorBrush(Blend(a, core, .35, 90)), .65), folder ? pocket : silhouette);
            var sill = echo ? EchoSill : flare ? FlareSill : ArcSill;
            var reflection = new LinearGradientBrush(Blend(face, b, .16, 22), Blend(a, b, .42, 116), 90);
            dc.DrawGeometry(reflection, null, sill);
            if (!folder)
            {
                dc.DrawGeometry(new LinearGradientBrush(Blend(face, core, .34, 255), Blend(face, b, .08, 255), 70),
                    new Pen(new SolidColorBrush(Blend(a, core, .50, 175)), .75), PaperFold);
            }
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Blend(a, core, .23, 145)), .85), silhouette);
        }
        return surface;
    }
}
