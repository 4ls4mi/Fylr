using System.Windows;
using System.Windows.Media;

namespace Fylr;

internal static class ControlPanelCategoryArtwork
{
    sealed record Mark(string Body, string Accent, string Line, string Light, string Shade, string Secondary);

    static readonly Mark Security = new(
        "M 32,4 C 39,9 47,12 56,13 L 54,34 C 53,46 45,55 32,61 C 19,55 11,46 10,34 L 8,13 C 17,12 25,9 32,4 Z",
        "M 32,9 C 38,13 45,15 51,17 L 49,33 C 48,43 42,50 32,55 Z",
        "M 22,33 L 29,40 L 43,24",
        "#6AF4BF", "#0E8A94", "#0C6F85");

    static readonly Mark Network = new(
        "M 31,8 A 23,23 0 1 1 31,54 A 23,23 0 1 1 31,8 Z",
        "M 43,33 L 58,39 V 55 L 42,60 L 34,54 V 41 Z",
        "M 13,24 H 47 M 12,38 H 34 M 31,9 C 20,18 16,42 30,53 M 31,9 C 39,15 44,25 43,33 M 41,48 L 46,52 L 53,45",
        "#81E3FF", "#3761CB", "#34B785");

    static readonly Mark Hardware = new(
        "M 7,11 H 48 Q 52,11 52,15 V 43 Q 52,47 48,47 H 7 Q 3,47 3,43 V 15 Q 3,11 7,11 Z M 19,49 H 36 L 40,55 H 15 Z",
        "M 45,30 H 57 Q 61,30 61,34 V 55 Q 61,59 57,59 H 45 Q 41,59 41,55 V 34 Q 41,30 45,30 Z",
        "M 10,18 H 44 M 12,34 H 16 L 22,24 L 27,36 L 31,29 H 37 M 47,37 H 55 M 47,44 H 55 M 51,52 H 51.5",
        "#9EBCFF", "#5453BF", "#CB68E9");

    static readonly Mark Programs = new(
        "M 32,6 L 56,18 V 44 L 32,59 L 8,44 V 18 Z",
        "M 32,33 L 56,19 V 44 L 32,59 Z M 18,13 L 42,26 V 37 L 36,40 V 28 L 12,16 Z",
        "M 9,19 L 32,33 L 55,19 M 32,33 V 56 M 43,26 V 33 M 15,42 L 22,46",
        "#FFCF8C", "#BA672E", "#EB8D42");

    static readonly Mark Accounts = new(
        "M 23,6 A 12,12 0 1 1 23,30 A 12,12 0 1 1 23,6 Z M 5,55 V 47 C 5,38 12,33 23,33 C 34,33 41,38 41,47 V 55 Z",
        "M 46,13 A 9,9 0 1 1 46,31 A 9,9 0 1 1 46,13 Z M 43,36 C 55,35 61,41 61,50 V 55 H 46 V 47 Q 46,40 43,36 Z",
        "M 12,49 C 12,43 16,40 23,40 M 17,16 Q 19,12 23,12",
        "#6BE8EB", "#217DAD", "#7A65CD");

    static readonly Mark Appearance = new(
        "M 7,8 H 57 Q 61,8 61,12 V 43 Q 61,47 57,47 H 7 Q 3,47 3,43 V 12 Q 3,8 7,8 Z M 24,49 H 40 L 44,56 H 20 Z",
        "M 11,41 L 24,20 L 34,33 L 43,24 L 55,41 Z M 44,14 A 4,4 0 1 1 44,22 A 4,4 0 1 1 44,14 Z",
        "M 10,15 V 39 M 13,41 H 54 M 26,20 L 35,32 L 44,24",
        "#F8A7E6", "#8558C3", "#5FD8C5");

    static readonly Mark Clock = new(
        "M 26,9 A 22,22 0 1 1 26,53 A 22,22 0 1 1 26,9 Z",
        "M 49,21 C 56,21 61,26 61,33 C 61,42 50,56 49,58 C 48,56 37,42 37,33 C 37,26 42,21 49,21 Z",
        "M 26,15 V 19 M 26,22 V 33 L 19,38 M 10,31 H 14 M 49,28 A 5,5 0 1 1 49,38 A 5,5 0 1 1 49,28 Z",
        "#FFF09B", "#D4782F", "#498FD7");

    static readonly Mark Access = new(
        "M 32,5 A 7,7 0 1 1 32,19 A 7,7 0 1 1 32,5 Z M 10,22 Q 10,18 15,19 L 28,25 H 36 L 49,19 Q 54,18 54,22 L 40,33 L 38,38 L 49,53 Q 50,58 44,58 L 32,46 L 20,58 Q 14,58 15,53 L 26,38 L 24,33 Z",
        "M 8,29 Q 4,32 4,38 Q 4,43 10,49 L 12,45 Q 7,40 8,35 L 11,33 Z M 56,29 Q 60,32 60,38 Q 60,43 54,49 L 52,45 Q 57,40 56,35 L 53,33 Z",
        "M 27,29 L 32,32 L 37,29 M 32,32 V 43 M 29,11 Q 30,9 32,9",
        "#AEC1FF", "#6352C1", "#5FE8B9");

    internal static ImageSource Create(int category)
    {
        var mark = category switch
        {
            5 => Security, 3 => Network, 2 => Hardware, 8 => Programs,
            9 => Accounts, 1 => Appearance, 6 => Clock, 7 => Access,
            _ => null
        };
        if (mark == null) return ControlPanelIcons.Create("ControlPanel");

        var highContrast = SystemParameters.HighContrast;
        Brush fill = highContrast ? SystemColors.WindowBrush :
            new LinearGradientBrush(ThemeColors.Parse(mark.Light), ThemeColors.Parse(mark.Shade), 40);
        var edge = highContrast ? SystemColors.WindowTextBrush : new SolidColorBrush(ThemeColors.Parse(mark.Shade));
        var accent = highContrast ? SystemColors.WindowBrush : new SolidColorBrush(ThemeColors.Parse(mark.Secondary));
        var detail = highContrast ? SystemColors.WindowTextBrush : Brushes.White;
        var art = new DrawingGroup();
        art.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 64, 64))));
        art.Children.Add(new GeometryDrawing(fill, RoundedStroke(edge, 1.3), Geometry.Parse(mark.Body)));
        art.Children.Add(new GeometryDrawing(accent, highContrast ? RoundedStroke(edge, 1) : null, Geometry.Parse(mark.Accent)));
        art.Children.Add(new GeometryDrawing(null, RoundedStroke(detail, 2), Geometry.Parse(mark.Line)));
        var image = new DrawingImage(art);
        image.Freeze();
        return image;
    }

    static Pen RoundedStroke(Brush brush, double width) =>
        new(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
}
