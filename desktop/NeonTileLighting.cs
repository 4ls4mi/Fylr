using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Fylr;

sealed partial class FylrWindow
{
    // Vector light follows the actual folder tab or paper fold. Shared drawings have no
    // animation clocks or per-tile blur surfaces, including in large icon views.
    sealed partial class NeonTileLighting : FrameworkElement
    {
        readonly string style;
        readonly bool folder;
        bool nativeLogo;
        Color? logoAccent;
        int level;
        static readonly Dictionary<(string Style, bool Folder, int Level), DrawingGroup> Cache = new();
        static readonly Dictionary<(string Style, bool Label, Color Tone), DropShadowEffect> Shadows = new();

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

        internal void UseLogo(Color? tone = null)
        {
            nativeLogo = true;
            logoAccent = tone;
            InvalidateVisual();
        }

        internal DropShadowEffect? HoverShadow(bool label)
        {
            if (level == 0 || (!label && !nativeLogo) || SystemParameters.HighContrast) return null;
            var tone = logoAccent ?? LightColors(style).A;
            if (Shadows.TryGetValue((style, label, tone), out var existing)) return existing;
            var shadow = new DropShadowEffect
            {
                Color = tone, ShadowDepth = 0,
                BlurRadius = label ? 2 : TileStyles.IsAfterglowVariant(style) ? 15 : 10, Opacity = label ? .40 : .74,
                RenderingBias = RenderingBias.Performance
            };
            shadow.Freeze();
            if (Shadows.Count > 192) Shadows.Clear();
            return Shadows[(style, label, tone)] = shadow;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (nativeLogo || SystemParameters.HighContrast || ActualWidth <= 0 || ActualHeight <= 0) return;
            if (WholeAppPresets.IsModern(style) && style != WholeAppPresets.Chromatic) return;
            var shape = TileSilhouette(style, folder);
            var bounds = shape.Bounds;
            double xScale = ActualWidth / bounds.Width, yScale = ActualHeight / bounds.Height;
            dc.PushTransform(new MatrixTransform(xScale, 0, 0, yScale, -bounds.X * xScale, -bounds.Y * yScale));
            if (!Cache.TryGetValue((style, folder, level), out var drawing))
                Cache[(style, folder, level)] = drawing = TileStyles.IsAfterglowVariant(style)
                    ? DrawAfterglowLighting(style, level, shape)
                    : TileStyles.IsOriginalDirection(style) ? DrawDirectionLighting(style, folder, level, shape)
                    : MakeDrawing(style, folder, level, shape);
            dc.DrawDrawing(drawing);
            dc.Pop();
        }

        static (Color A, Color B) LightColors(string style)
        {
            if (TileStyles.IsAfterglowVariant(style))
            {
                var (a, b, _) = AfterglowFamily.Colors(style);
                return (a, b);
            }
            return style switch
            {
                TileStyles.Signal => (Color.FromRgb(179, 253, 23), Color.FromRgb(226, 255, 127)),
                TileStyles.Afterglow => (Color.FromRgb(255, 65, 147), Color.FromRgb(255, 184, 153)),
                TileStyles.Frostline => (Color.FromRgb(99, 193, 255), Color.FromRgb(206, 247, 255)),
                TileStyles.InkAndEnamel => (Color.FromRgb(255, 171, 65), Color.FromRgb(255, 86, 52)),
                TileStyles.SmokedViolet => (Color.FromRgb(189, 113, 255), Color.FromRgb(83, 214, 255)),
                _ => (Color.FromRgb(45, 255, 222), Color.FromRgb(83, 220, 255))
            };
        }

        static Color Alpha(Color color, byte opacity) => Color.FromArgb(opacity, color.R, color.G, color.B);

        static LinearGradientBrush Beam(Color a, Color b, byte opacity) =>
            new(Alpha(a, opacity), Alpha(b, opacity), new Point(0, .1), new Point(1, .84));

        static Pen Stroke(Brush brush, double width) => new(brush, width)
        {
            LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        };

        static Geometry Corners(bool folder, bool extended)
        {
            // The first elbow hugs the raised tab. Preserving the blank lengths between
            // the corners makes this state legible even with a colorful custom cover.
            if (!folder) return ArtworkGeometry(extended
                ? "M 4,24 V 11 Q 4,3 11,3 H 30 M 73,11 L 90,28 V 40 M 90,73 V 89 Q 90,97 82,97 H 68 M 25,97 H 11 Q 4,97 4,90 V 77"
                : "M 4,17 V 11 Q 4,3 11,3 H 17 M 80,18 L 90,28 V 33 M 90,84 V 89 Q 90,97 82,97 H 77 M 17,97 H 11 Q 4,97 4,90 V 84");
            return ArtworkGeometry(extended
                ? "M 2,33 V 16 Q 2,8 10,8 H 29 M 76,18 H 89 Q 98,18 98,27 V 41 M 98,75 V 87 Q 98,96 89,96 H 75 M 24,96 H 11 Q 2,96 2,87 V 75"
                : "M 2,19 V 16 Q 2,8 10,8 H 16 M 84,18 H 89 Q 98,18 98,27 V 32 M 98,84 V 87 Q 98,96 89,96 H 83 M 16,96 H 11 Q 2,96 2,87 V 83");
        }

        static void Pool(DrawingContext dc, Rect bounds, Color color, Point origin, byte opacity, double radius)
        {
            var wash = new RadialGradientBrush(Alpha(color, opacity), Alpha(color, 0))
            {
                GradientOrigin = origin, Center = origin, RadiusX = radius, RadiusY = radius * .8
            };
            dc.DrawRectangle(wash, null, bounds);
        }

        static DrawingGroup MakeDrawing(string style, bool folder, int level, Geometry shape)
        {
            var group = new DrawingGroup();
            bool active = level > 0, hovered = level is 1 or 3;
            bool corner = style == TileStyles.InkAndEnamel, prism = style == TileStyles.SmokedViolet;
            var (a, b) = LightColors(style);
            var path = corner ? Corners(folder, hovered) : shape;
            var bounds = shape.Bounds;
            using (var dc = group.Open())
            {
                if (active)
                {
                    dc.PushClip(shape);
                    Pool(dc, bounds, a, new Point(prism ? 0 : .13, .18), hovered ? (byte)100 : (byte)60, .73);
                    if (prism || corner) Pool(dc, bounds, b, new Point(.99, .78), 84, .58);
                    dc.Pop();
                }
                // A narrow white-hot filament against colored penumbrae reads at 100% scale.
                // Painted pens also behave consistently on WPF's software renderer.
                if (active)
                {
                    dc.DrawGeometry(null, Stroke(Beam(a, b, 20), hovered ? 9.7 : 6.2), path);
                    dc.DrawGeometry(null, Stroke(Beam(a, b, 45), hovered ? 5.6 : 3.8), path);
                }
                dc.DrawGeometry(null, Stroke(Beam(a, b, active ? (byte)198 : (byte)57), active ? 2.95 : 2.05), path);
                var coreA = active ? Blend(a, Colors.White, .67, 255) : a;
                var coreB = active ? Blend(b, Colors.White, .66, 255) : b;
                dc.DrawGeometry(null, Stroke(Beam(coreA, coreB, active ? (byte)255 : (byte)164),
                    corner ? active ? 1.8 : .96 : active ? 1.18 : .7), path);
                if (level >= 2)
                {
                    // A separate projection below the artwork distinguishes selection from hover.
                    double middle = bounds.Left + bounds.Width / 2, y = bounds.Bottom + 2.0;
                    dc.DrawLine(Stroke(Beam(a, b, 255), 1.75), new Point(middle - 10, y), new Point(middle + 10, y));
                }
            }
            group.Freeze();
            return group;
        }
    }
}
