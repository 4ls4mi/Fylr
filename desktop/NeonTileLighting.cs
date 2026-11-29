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
        static readonly Dictionary<(string Style, bool Palette, bool Folder, int Level), DrawingGroup> Cache = new();
        static readonly Dictionary<(string Style, bool Palette, bool Label), DropShadowEffect> Shadows = new();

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
            if (Shadows.TryGetValue((style, AfterglowFamily.Alternate, label), out var existing)) return existing;
            var shadow = new DropShadowEffect
            {
                Color = AfterglowFamily.Colors(style).A, ShadowDepth = 0,
                BlurRadius = label ? 2 : 15, Opacity = label ? .40 : .92,
                RenderingBias = RenderingBias.Performance
            };
            shadow.Freeze();
            return Shadows[(style, AfterglowFamily.Alternate, label)] = shadow;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (nativeLogo || SystemParameters.HighContrast || ActualWidth <= 0 || ActualHeight <= 0) return;
            var shape = TileSilhouette(style, folder);
            var bounds = shape.Bounds;
            double xScale = ActualWidth / bounds.Width, yScale = ActualHeight / bounds.Height;
            dc.PushTransform(new MatrixTransform(xScale, 0, 0, yScale, -bounds.X * xScale, -bounds.Y * yScale));
            if (!Cache.TryGetValue((style, AfterglowFamily.Alternate, folder, level), out var drawing))
                Cache[(style, AfterglowFamily.Alternate, folder, level)] = drawing = MakeDrawing(style, folder, level, shape);
            dc.DrawDrawing(drawing);
            dc.Pop();
        }

        static Color Alpha(Color color, byte opacity) => Color.FromArgb(opacity, color.R, color.G, color.B);

        static Pen Stroke(Brush brush, double width) => new(brush, width)
        {
            LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        };

        static Brush Beam(Color a, Color b, byte opacity)
        {
            var gradient = new LinearGradientBrush { StartPoint = new Point(0, .45), EndPoint = new Point(1, .55) };
            gradient.GradientStops.Add(new GradientStop(Alpha(a, opacity), 0));
            gradient.GradientStops.Add(new GradientStop(Alpha(Blend(a, b, .42, 255), opacity), .55));
            gradient.GradientStops.Add(new GradientStop(Alpha(b, opacity), 1));
            return gradient;
        }

        static void Pool(DrawingContext dc, Geometry shape, Color color, Point center, double radiusX, double radiusY, byte energy)
        {
            var brush = new RadialGradientBrush
            {
                GradientOrigin = center, Center = center, RadiusX = radiusX, RadiusY = radiusY
            };
            brush.GradientStops.Add(new GradientStop(Alpha(color, energy), 0));
            brush.GradientStops.Add(new GradientStop(Alpha(color, (byte)(energy * .66)), .33));
            brush.GradientStops.Add(new GradientStop(Alpha(color, (byte)(energy * .22)), .71));
            brush.GradientStops.Add(new GradientStop(Alpha(color, 0), 1));
            dc.DrawGeometry(brush, null, shape);
        }

        // A saturated spread, tube and white-hot center share each curve. The wide strokes
        // can spill beyond the face; the interior light pools stay on the folder or folded paper.
        static void Tube(DrawingContext dc, Geometry path, Color a, Color b, Color core, bool hover, bool selected, double scale=1)
        {
            double width = hover ? 1.0 : selected ? .86 : .67;
            byte energy(byte atRest, byte lit) => hover ? lit : selected ? (byte)((atRest + 2 * lit) / 3) : atRest;
            void Band(double size, Brush brush) => dc.DrawGeometry(null, Stroke(brush, size * width * scale), path);
            Band(20, Beam(a, b, energy(10, 21)));
            Band(14, Beam(a, b, energy(17, 39)));
            Band(9, Beam(a, b, energy(32, 65)));
            Band(5.7, Beam(a, b, energy(76, 151)));
            Band(3.25, Beam(a, b, energy(202, 255)));
            Band(1.22, Beam(Blend(a, core, .58, 255), Blend(b, core, .87, 255), energy(232, 255)));
        }

        static readonly Geometry Arc = ArtworkGeometry("M 0.9,72 C 0.9,89.5 8,99 22,99 H 78 C 92,99 99.1,90 99.1,72");
        static readonly Geometry EchoOuter = ArtworkGeometry("M 0.9,77 C 1,92 8,99.1 22,99.1 H 78 C 92,99.1 99,92 99.1,77");
        static readonly Geometry EchoInner = ArtworkGeometry("M 5.3,76.5 C 5.3,87 12,91.8 24,91.8 H 76 C 88,91.8 94.7,87 94.7,76.5");
        static readonly Geometry FlareLeft = ArtworkGeometry("M 0.9,65 C 0.9,88 6.5,98.8 22,98.8 H 32");
        static readonly Geometry FlareRight = ArtworkGeometry("M 68,98.8 H 78 C 93.5,98.8 99.1,88 99.1,65");
        static readonly Geometry FlareGlintLeft = ArtworkGeometry("M 2.8,85.6 Q 5,93.3 12.5,96.6");
        static readonly Geometry FlareGlintRight = ArtworkGeometry("M 87.5,96.6 Q 95,93.3 97.2,85.6");

        static DrawingGroup MakeDrawing(string style, bool folder, int level, Geometry shape)
        {
            var group = new DrawingGroup();
            bool hover = level is 1 or 3, selected = level >= 2;
            byte energy(byte atRest, byte lit) => hover ? lit : selected ? (byte)((atRest + 2 * lit) / 3) : atRest;
            bool echo = style == TileStyles.InkAndEnamel, flare = style == TileStyles.SmokedViolet;
            var (a, b, core) = AfterglowFamily.Colors(style);
            var bounds = shape.Bounds;
            using (var dc = group.Open())
            {
                if (flare)
                {
                    Pool(dc, shape, a, new Point(.065, .87), hover ? .52 : .35, hover ? .48 : .32, energy(133, 240));
                    Pool(dc, shape, b, new Point(.94, .87), hover ? .52 : .35, hover ? .48 : .32, energy(133, 240));
                }
                else
                {
                    Pool(dc, shape, a, new Point(.20, 1.03), .71, hover ? .57 : .37, energy(95, 224));
                    Pool(dc, shape, b, new Point(.83, .98), .70, hover ? .58 : .36, energy(98, 215));
                }

                // Draw the same lower-edge profile relative to each silhouette's actual bounds.
                dc.PushTransform(new MatrixTransform(bounds.Width / 100, 0, 0, bounds.Height / 100, bounds.X, bounds.Y));
                if (flare)
                {
                    Tube(dc, FlareLeft, a, Blend(a,b,.28,255), core, hover, selected, 1.10);
                    Tube(dc, FlareRight, Blend(b,a,.19,255), b, core, hover, selected, 1.10);
                    var glint = Stroke(new SolidColorBrush(Alpha(core, energy(174, 255))), hover ? 1.44 : .72);
                    dc.DrawGeometry(null, glint, FlareGlintLeft);
                    dc.DrawGeometry(null, glint, FlareGlintRight);
                }
                else if (echo)
                {
                    Tube(dc, EchoOuter, a, b, core, hover, selected);
                    Tube(dc, EchoInner, b, a, core, hover, selected, .67);
                }
                else Tube(dc, Arc, a, b, core, hover, selected, 1.14);

                if (selected)
                    dc.DrawLine(Stroke(new SolidColorBrush(Alpha(core, 240)), 1.3), new Point(43, 103), new Point(57, 103));
                dc.Pop();
            }
            group.Freeze();
            return group;
        }
    }
}
