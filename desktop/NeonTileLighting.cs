using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Fylr;

sealed partial class FylrWindow
{
    // Vector light follows the actual folder tab or paper fold. Shared drawings have no
    // animation clocks or per-tile blur surfaces, including in large icon views.
    sealed class NeonTileLighting : FrameworkElement
    {
        readonly string style;
        readonly bool folder;
        bool nativeLogo;
        int level;
        static readonly Dictionary<(string Style, bool Folder, int Level), DrawingGroup> Cache = new();
        static readonly Dictionary<(string Style, bool Label), DropShadowEffect> Shadows = new();

        internal NeonTileLighting(string style, bool folder)
        {
            this.style = style;
            this.folder = folder;
            IsHitTestVisible = false;
        }

        internal void SetLevel(int newLevel)
        {
            if (level == newLevel) return;
            level = newLevel;
            InvalidateVisual();
        }

        internal void UseLogo()
        {
            nativeLogo = true;
            InvalidateVisual();
        }

        internal DropShadowEffect? HoverShadow(bool label)
        {
            if (level == 0 || (!label && !nativeLogo) || SystemParameters.HighContrast) return null;
            if (Shadows.TryGetValue((style, label), out var existing)) return existing;
            var shadow = new DropShadowEffect
            {
                Color = LightColors(style).A, ShadowDepth = 0,
                BlurRadius = label ? 2 : 10, Opacity = label ? .40 : .92,
                RenderingBias = RenderingBias.Performance
            };
            shadow.Freeze();
            return Shadows[(style, label)] = shadow;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (nativeLogo || SystemParameters.HighContrast || ActualWidth <= 0 || ActualHeight <= 0) return;
            var shape = TileSilhouette(style, folder);
            var bounds = shape.Bounds;
            double xScale = ActualWidth / bounds.Width, yScale = ActualHeight / bounds.Height;
            dc.PushTransform(new MatrixTransform(xScale, 0, 0, yScale, -bounds.X * xScale, -bounds.Y * yScale));
            if (!Cache.TryGetValue((style, folder, level), out var drawing))
                Cache[(style, folder, level)] = drawing = MakeDrawing(style, folder, level, shape);
            dc.DrawDrawing(drawing);
            dc.Pop();
        }

        static (Color A, Color B) LightColors(string style) => style switch
        {
            TileStyles.InkAndEnamel => (Color.FromRgb(179, 253, 23), Color.FromRgb(226, 255, 127)),
            TileStyles.SmokedViolet => (Color.FromRgb(255, 65, 147), Color.FromRgb(255, 184, 153)),
            _ => (Color.FromRgb(99, 193, 255), Color.FromRgb(206, 247, 255))
        };

        static Color Alpha(Color color, byte opacity) => Color.FromArgb(opacity, color.R, color.G, color.B);

        static Pen Stroke(Brush brush, double width) => new(brush, width)
        {
            LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        };

        static Brush Beam(Color a, Color b, byte opacity, bool upright = false)
        {
            var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = upright ? new Point(.15, 1) : new Point(1, .12) };
            gradient.GradientStops.Add(new GradientStop(Alpha(a, (byte)(opacity * .65)), 0));
            gradient.GradientStops.Add(new GradientStop(Alpha(a, opacity), .23));
            gradient.GradientStops.Add(new GradientStop(Alpha(b, opacity), .65));
            gradient.GradientStops.Add(new GradientStop(Alpha(a, (byte)(opacity * .50)), 1));
            return gradient;
        }

        static void Wash(DrawingContext dc, Geometry shape, Color color, Point focus, double xRadius, double yRadius, byte strength)
        {
            var fill = new RadialGradientBrush(Alpha(color, strength), Alpha(color, 0))
            {
                GradientOrigin = focus, Center = focus, RadiusX = xRadius, RadiusY = yRadius
            };
            dc.DrawGeometry(fill, null, shape);
        }

        static Geometry LightPath(string style, bool folder)
        {
            if (style == TileStyles.InkAndEnamel)
                return ArtworkGeometry(folder ? "M 3.5,84 V 18 L 8,13.5" : "M 5.8,86 V 17 L 10,12.8");
            if (style == TileStyles.SmokedViolet)
                return ArtworkGeometry(folder
                    ? "M 2.8,78 Q 3.2,95.5 22,95.5 H 77 Q 96,95.5 97.7,78"
                    : "M 4.6,78 Q 5.4,96.6 25,96.6 H 69 Q 89,96.6 89.6,78");
            return ArtworkGeometry(folder ? "M 2.7,39 Q 3,29 14,29 H 77 Q 89,29 97.2,22.5"
                : "M 4.8,16 V 11 Q 4.8,3.8 12,3.8 H 64.5 L 88.8,27.4");
        }

        static DrawingGroup MakeDrawing(string style, bool folder, int level, Geometry shape)
        {
            var group = new DrawingGroup();
            bool active = level > 0, hover = level is 1 or 3;
            bool signal = style == TileStyles.InkAndEnamel, afterglow = style == TileStyles.SmokedViolet;
            var (a,b) = LightColors(style);
            var path = LightPath(style, folder);
            var bounds = shape.Bounds;
            using (var dc = group.Open())
            {
                if (afterglow)
                    Wash(dc, shape, a, new Point(.60, 1.05), .83, hover ? .48 : .31, active ? (byte)158 : (byte)62);
                else if (signal)
                    Wash(dc, shape, a, new Point(.025, .46), hover ? .32 : .17, .77, active ? (byte)110 : (byte)30);
                else
                    Wash(dc, shape, a, new Point(.55, folder ? .23 : .035), .83, hover ? .37 : .19, active ? (byte)98 : (byte)43);

                if (active)
                {
                    dc.DrawGeometry(null, Stroke(Beam(a,b,afterglow ? (byte)21 : (byte)16, signal), afterglow ? 12 : 8), path);
                    dc.DrawGeometry(null, Stroke(Beam(a,b,56,signal), afterglow ? 6.5 : signal ? 5 : 3.6), path);
                    dc.DrawGeometry(null, Stroke(Beam(a,b,194,signal), afterglow ? 2.8 : signal ? 2.8 : 1.9), path);
                }
                var hotA = active ? Blend(a, Colors.White, .44, 255) : a;
                var hotB = active ? Blend(b, Colors.White, .71, 255) : b;
                dc.DrawGeometry(null, Stroke(Beam(hotA,hotB,active ? (byte)255 : (byte)179,signal),
                    signal ? active ? 1.65 : 1.15 : active ? 1.12 : .8), path);

                if (signal)
                {
                    double origin = folder ? 7 : 9;
                    for (int i=0; i<8; i++)
                    {
                        double y = 24 + i * 6.2;
                        double length = i % 3 == 0 ? 4.8 : 2.6;
                        dc.DrawLine(Stroke(new SolidColorBrush(Alpha(b, active ? (byte)208 : (byte)102)), .82),
                            new Point(origin, y), new Point(origin + length, y));
                    }
                }
                else if (!afterglow && active)
                {
                    // The upper tab catches the light above the transparent front lip.
                    var glint = ArtworkGeometry(folder ? "M 9,9.8 H 29 Q 33,9.8 36,13 L 41.5,17.8 H 66"
                        : "M 65.8,7.5 V 21.7 Q 65.8,28.2 72,28.2 H 86");
                    dc.DrawGeometry(null, Stroke(Beam(b,a,177), .70), glint);
                }
                if (level >= 2)
                {
                    double middle = bounds.Left + bounds.Width / 2, y = bounds.Bottom + 2.5;
                    dc.DrawLine(Stroke(Beam(a,b,255), 1.4), new Point(middle-9,y), new Point(middle+9,y));
                }
            }
            group.Freeze();
            return group;
        }
    }
}
