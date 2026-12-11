using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

internal static class NavigationArtwork
{
    sealed record Symbol(string Tone, string Face, string Details = "", string AccentFace = "");

    // Large, closed silhouettes retain their identity at the 18 to 23 DIP sizes used by browser controls.
    static readonly Dictionary<string, Symbol> Symbols = new()
    {
        ["\uE80F"] = new("#E89F61", "M 4,11 L 12,4 L 20,11 V 21 H 4 Z", "M 9,21 V 14 H 15 V 21", "M 2,11 L 12,2.5 L 22,11 L 20.5,13 L 12,6 L 3.5,13 Z"),
        ["\uE734"] = new("#EBC263", "M 12,2.5 L 15,8.4 L 21.8,9.5 L 17,14.3 L 18.1,21.1 L 12,18 L 6,21.1 L 7,14.3 L 2.2,9.5 L 9,8.4 Z", "M 12,6 L 14,10 L 18.3,10.8"),
        ["\uE823"] = new("#72B9E8", "M 12,3 A 9,9 0 1 0 21,12 A 9,9 0 0 0 12,3 Z", "M 12,6.5 V 12 L 16,14.5 M 12,18.5 H 12.1", "M 3,9 L 1,12.5 L 5.5,12 Z"),
        ["\uE8EC"] = new("#9BCC86", "M 2.5,12 L 12,3 H 21 V 12 L 11.5,21.5 Z", "M 15.5,7.1 A 1.4,1.4 0 1 1 15.4,7.1 Z M 7,13 L 11,17"),
        ["\uEDA2"] = new("#73BDE0", "M 2.5,4 H 21.5 V 16.5 H 2.5 Z M 10,16.5 H 14 V 20 H 18 V 22 H 6 V 20 H 10 Z", "M 5,7 H 18.5 M 5,9.5 H 11 M 17,14 H 19"),
        ["\uE713"] = new("#E6AB65", "M 10,2 H 14 L 14.7,5 L 17,6.2 L 19.7,5.1 L 21.8,8.7 L 19.4,10.6 V 13.4 L 21.8,15.3 L 19.7,18.9 L 17,17.8 L 14.7,19 L 14,22 H 10 L 9.3,19 L 7,17.8 L 4.3,18.9 L 2.2,15.3 L 4.6,13.4 V 10.6 L 2.2,8.7 L 4.3,5.1 L 7,6.2 L 9.3,5 Z", "M 12,8 A 4,4 0 1 1 11.99,8 Z"),
        ["\uE9E9"] = new("#7DAADD", "M 2.5,4 H 21.5 V 20 H 2.5 Z", "M 6,8.5 H 18 M 6,12 H 18 M 6,15.5 H 18", "M 8,7 H 11 V 10 H 8 Z M 13,10.5 H 16 V 13.5 H 13 Z M 9,14 H 12 V 17 H 9 Z"),
        ["\uE9D9"] = new("#6EC4AD", "M 2.5,4 H 21.5 V 20 H 2.5 Z", "M 3.5,8 H 20.5 M 6,16 L 9,12 L 12,15 L 16,10.5 L 19,13 M 6,6 H 8"),
        ["\uE782"] = new("#7BB7EA", "M 3,4.5 L 10.8,3.5 V 10.8 H 3 Z M 12.3,3.3 L 21,2.2 V 10.8 H 12.3 Z M 3,12.3 H 10.8 V 20.2 L 3,19.3 Z M 12.3,12.3 H 21 V 21.8 L 12.3,20.5 Z", "M 5,6 H 8 M 14.5,5 L 18.5,4.5 M 5,14.4 H 8 M 14.5,14.4 H 18.5"),
        ["\uE968"] = new("#9CA9E4", "M 8,2.5 H 16 V 9.5 H 8 Z M 2,15 H 10 V 21.5 H 2 Z M 14,15 H 22 V 21.5 H 14 Z", "M 12,10 V 12 H 6 V 15 M 12,12 H 18 V 15 M 10,5 H 14 M 4,18 H 8 M 16,18 H 20"),
        ["\uE774"] = new("#76BD9D", "M 12,2.5 A 9.5,9.5 0 1 1 11.99,2.5 Z", "M 3,12 H 21 M 12,3.3 C 7,7 7,17 12,20.7 C 17,17 17,7 12,3.3 M 5.5,6.7 Q 12,10 18.5,6.7 M 5.5,17.3 Q 12,14 18.5,17.3"),
        ["\uE749"] = new("#86BDC0", "M 3,8 H 21 V 18 H 18 V 22 H 6 V 18 H 3 Z", "M 6,8 V 3 H 18 V 8 M 6,15 H 18 V 18 M 9,18 H 15 M 16,11 H 18", "M 6,4 H 18 V 7.5 H 6 Z"),
        ["\uE74D"] = new("#DA9198", "M 5,6 H 19 L 17.5,21 H 6.5 Z", "M 3,6 H 21 M 9,5 V 3 H 15 V 5 M 9.5,9 V 17.5 M 14.5,9 V 17.5"),
        ["\uEA39"] = new("#DA9198", "M 5,6 H 19 L 17.5,21 H 6.5 Z", "M 3,6 H 21 M 9,5 V 3 H 15 V 5 M 9,11 L 15,17 M 15,11 L 9,17"),
        ["\uE8F1"] = new("#CB9DDC", "M 3,4 H 7 V 20 H 3 Z M 9,4 H 13 V 20 H 9 Z M 14,5 L 18,4 L 22,19 L 18,20 Z", "M 4,7 H 6 M 10,16 H 12 M 16,8 L 18,7.5"),
        ["\uE700"] = new("#86BAEB", "M 2.5,4 H 21.5 V 20 H 2.5 Z", "M 9,4.5 V 19.5 M 5,8 H 7 M 5,11 H 7 M 5,14 H 7 M 12,9 H 18 M 12,13 H 18"),
        ["\uE72B"] = new("#8DACEB", "M 2,12 L 10,4 V 9 H 21 V 15 H 10 V 20 Z", "M 5,12 L 8.5,8.5 M 11,10.5 H 18.5"),
        ["\uE72A"] = new("#8DACEB", "M 22,12 L 14,4 V 9 H 3 V 15 H 14 V 20 Z", "M 19,12 L 15.5,8.5 M 5,10.5 H 13"),
        ["\uE74A"] = new("#91CDB3", "M 12,2 L 20,10 H 15 V 21 H 9 V 10 H 4 Z", "M 8.5,8 L 12,4.8 M 11,11 V 18.5"),
        ["\uE72C"] = new("#83CABB", "M 20.5,3 V 10 H 13 L 15.7,7.5 A 6.2,6.2 0 1 0 18,13 H 22 A 10,10 0 1 1 18.5,5 Z", "M 6,12 A 6,6 0 0 1 12,6"),
        ["\uE710"] = new("#8ACDB1", "M 9,3.5 H 15 V 9 H 20.5 V 15 H 15 V 20.5 H 9 V 15 H 3.5 V 9 H 9 Z", "M 11.2,6 V 11.2 H 6"),
        ["\uE721"] = new("#8DBEE7", "M 10,2.5 A 7.5,7.5 0 1 0 14.5,16 L 19.5,21.5 L 22,19 L 16.5,14 A 7.5,7.5 0 0 0 10,2.5 Z", "M 5.5,10 A 4.5,4.5 0 0 1 14.5,10 A 4.5,4.5 0 0 1 5.5,10 Z"),
        ["\uE8C8"] = new("#9BBCFF", "M 3,3 H 14 V 7 H 8 V 17 H 3 Z M 10,8 H 18 L 21,11 V 21 H 10 Z", "M 18,8 V 11 H 21 M 13,14 H 18 M 13,17 H 18"),
        ["\uE77F"] = new("#A9C6FF", "M 5,4 H 19 V 21 H 5 Z", "M 8,10 H 16 M 8,13 H 16 M 8,16 H 14", "M 8,4 V 2.5 H 16 V 7 H 8 Z"),
        ["\uE8AC"] = new("#C6A5FF", "M 3,6 H 17 V 18 H 3 Z M 12,15.5 L 18.5,5.5 L 21.5,7.5 L 14.5,17.5 L 11.5,18.5 Z", "M 6,10 H 12 M 6,13 H 9 M 16.5,9 L 18.5,10.5"),
        // Batch rename: a stack of names with a pencil, so it is not mistaken for single Rename.
        ["\uE932"] = new("#E6AB65", "M 3,3 H 15 V 8 H 3 Z M 3,9.5 H 13 V 14.5 H 3 Z M 3,16 H 11 V 21 H 3 Z M 13.5,18 L 19,9.5 L 21.8,11.3 L 16.3,19.8 L 13,21 Z", "M 5,5.5 H 11 M 5,12 H 9.5 M 5,18.5 H 8 M 17.3,12.3 L 19.6,13.8"),
        ["\uE7C0"] = new("#84DCCE", "M 3,7 H 11 V 3 L 20.5,12 L 11,21 V 17 H 3 Z", "M 5.5,9.5 H 13.5 M 13.5,9 L 17,12"),
        ["\uE71B"] = new("#FFD089", "M 7,6 L 10,3 C 15,-.5 20,4 16.5,8.5 L 13,12 L 11,10 L 14.5,6.5 C 16,4.5 13.5,3.1 12,4.7 L 9,8 Z M 17,18 L 14,21 C 9,24.5 4,20 7.5,15.5 L 11,12 L 13,14 L 9.5,17.5 C 8,19.5 10.5,20.9 12,19.3 L 15,16 Z", "M 9,15 L 15,9"),
        ["\uE8CB"] = new("#78C6B6", "M 3,7 L 7,3 L 11,7 H 9 V 16 H 5 V 7 Z M 13,17 H 15 V 8 H 19 V 17 H 21 L 17,21 Z", "M 5.5,7 H 8 M 16,16 H 18.5"),
        ["\uE80A"] = new("#B3A3E9", "M 3,3 H 10.5 V 10.5 H 3 Z M 13.5,3 H 21 V 10.5 H 13.5 Z M 3,13.5 H 10.5 V 21 H 3 Z M 13.5,13.5 H 21 V 21 H 13.5 Z", "M 5,5 H 8.5 M 15.5,5 H 19 M 5,15.5 H 8.5 M 15.5,15.5 H 19"),
        ["\uE95F"] = new("#8AB4E8", "M 2.5,4 H 21.5 V 20 H 2.5 Z", "M 13,4.5 V 19.5 M 5.5,8.5 H 10 M 5.5,12 H 10 M 5.5,15.5 H 10 M 15.5,14.5 L 18,11 L 20,14.5 Z"),
        ["\uE712"] = new("#AEA6DB", "M 5,9 A 3,3 0 1 1 4.99,9 Z M 12,9 A 3,3 0 1 1 11.99,9 Z M 19,9 A 3,3 0 1 1 18.99,9 Z", "M 4,11 H 5.5 M 11,11 H 12.5 M 18,11 H 19.5"),
        ["\uE711"] = new("#E49CA4", "M 5,3 L 12,10 L 19,3 L 21,5 L 14,12 L 21,19 L 19,21 L 12,14 L 5,21 L 3,19 L 10,12 L 3,5 Z", "M 5,5 L 11,11 M 14,14 L 19,19"),
        ["\uE838"] = new("#AE9CDB", "M 2.5,4 H 21.5 V 20 H 2.5 Z", "M 3,8 H 21 M 10,8 V 20 M 5.5,6 H 8 M 13,12 H 18 M 13,15.5 H 18")
    };

    static readonly Dictionary<string, (string Tone, string Mark)> KnownFolders = new()
    {
        ["\uE7F4"] = ("#65BCE4", "M 7,10 H 17 V 15.5 H 7 Z M 12,15.5 V 17.5 M 9.5,17.5 H 14.5"),
        ["\uE8FC"] = ("#65BCE4", "M 7,10 H 17 V 15.5 H 7 Z M 12,15.5 V 17.5 M 9.5,17.5 H 14.5"),
        ["\uE896"] = ("#65CDB2", "M 12,9.6 V 16 M 9,13 L 12,16 L 15,13 M 8,18.3 H 16"),
        ["\uE8A5"] = ("#91AFE5", "M 8.5,9.5 H 13.5 L 15.5,11.5 V 18.5 H 8.5 Z M 10.5,13.5 H 13.5 M 10.5,16 H 13.5"),
        ["\uEB9F"] = ("#72BFD9", "M 7,10 H 17 V 18.3 H 7 Z M 8,17 L 11,13.5 L 13,15.5 L 14.5,14 L 16,16 M 14.5,12 H 15"),
        ["\uEC4F"] = ("#DC9C89", "M 11.5,16 V 10 L 16,9.5 V 12 L 11.5,12.5 M 11.5,16 A 1.7,1.35 0 1 1 8.1,16 A 1.7,1.35 0 0 1 11.5,16 Z"),
        ["\uE8D6"] = ("#DC9C89", "M 11.5,16 V 10 L 16,9.5 V 12 L 11.5,12.5 M 11.5,16 A 1.7,1.35 0 1 1 8.1,16 A 1.7,1.35 0 0 1 11.5,16 Z"),
        ["\uE714"] = ("#B6A2E8", "M 7,10 H 17 V 18.3 H 7 Z M 10.5,12 L 14.7,14.3 L 10.5,16.5 Z M 7.5,12 H 8.5 M 15.5,12 H 16.5 M 7.5,16 H 8.5 M 15.5,16 H 16.5")
    };
    static readonly string[] FolderColors = ["#E8B76E", "#97B6E9", "#B8A0DD", "#89BFAD", "#DF9F89", "#B5C88A", "#DCA9C8"];
    static readonly (string[] Keywords, string Tone, string Detail)[] FolderPurposes =
    [
        (["steam", "game", "playstation", "xbox"], "#B29ADC", "M 8,11 H 16 Q 18,11 18.5,14.5 L 18,17.2 L 15.7,15.5 H 8.3 L 6,17.2 L 5.5,14.5 Q 6,11 8,11 Z M 8,13.1 H 10 M 9,12.1 V 14.1 M 15.5,13 H 15.6"),
        (["project", "code", "developer", "github", "workspace", "source"], "#80C3AF", "M 9,11.5 L 6,14 L 9,16.5 M 15,11.5 L 18,14 L 15,16.5 M 13.5,10.5 L 10.5,17.5"),
        (["backup", "recovery", "archive"], "#DAB384", "M 7,12 H 17 V 18 H 7 Z M 6.5,10 H 17.5 V 12 H 6.5 Z M 10.5,14.8 H 13.5"),
        (["program", "software", "applications", "utilities"], "#91AAD9", "M 8,10.5 H 11 V 13.5 H 8 Z M 13,10.5 H 16 V 13.5 H 13 Z M 8,15.5 H 11 V 18.5 H 8 Z M 13,15.5 H 16 V 18.5 H 13 Z"),
        (["photos", "images", "screenshots"], "#72BFD9", KnownFolders["\uEB9F"].Mark),
        (["movies", "videos", "films"], "#B6A2E8", KnownFolders["\uE714"].Mark),
        (["music", "audio", "playlist"], "#DC9C89", KnownFolders["\uEC4F"].Mark),
        (["documents", "books", "reports"], "#91AFE5", KnownFolders["\uE8A5"].Mark),
        (["download"], "#65CDB2", KnownFolders["\uE896"].Mark)
    ];
    static readonly string[] DriveColors = ["#83AFE1", "#79BEB0", "#B6A6E2", "#91B6C8", "#D1AD84"];
    static readonly Dictionary<(string, Color), DrawingImage> Cache = new();

    internal static Color ColorFor(string glyph) => ThemeColors.Parse(Symbols.TryGetValue(glyph, out var symbol) ? symbol.Tone : glyph switch
    {
        "\uE73E" or "\uE768" => "#86C9A9",
        "\uE70F" or "\uE790" or "\uE8A9" or "\uE946" => "#BEA4E4",
        "\uE8B7" or "\uE7B8" or "\uE896" => "#E7B472",
        "\uE72D" or "\uE777" or "\uE895" => "#82C4BC",
        "\uE71A" or "\uE775" => "#E398A5",
        _ => "#9BB9E4"
    });

    internal static ArtworkImage Command(string glyph, double size, Color? tone = null) => Picture(glyph, size, tone ?? ColorFor(glyph),
        dc =>
        {
            if (Symbols.TryGetValue(glyph, out var symbol))
                DrawSymbol(dc, symbol, tone ?? ColorFor(glyph));
            else DrawGlyph(dc, glyph, tone ?? ColorFor(glyph));
        });

    internal static ArtworkImage ThemeCommand(string glyph, double size, Brush? color)
    {
        var art = Command(glyph, size, (color as SolidColorBrush)?.Color);
        art.FollowCommandTheme(glyph, color);
        return art;
    }

    internal static ArtworkImage Place(string glyph, string path, double size, bool folder, bool drive)
    {
        if (drive)
        {
            var tone = ThemeColors.Parse(glyph switch
            {
                "\uE782" => "#73B4EF", "\uE968" => "#B9AAE9", "\uE88E" => "#80C6A2", "\uE958" => "#DEB58D",
                _ => DriveColors[PathIndex(path, DriveColors.Length)]
            });
            return Picture("drive:" + glyph, size, tone, dc => DrawDrive(dc, glyph, tone));
        }
        if (!folder)
        {
            var tone = ColorFor(glyph);
            return Picture("file:" + glyph, size, tone, dc => DrawSymbol(dc,
                new Symbol("", "M 5,2.5 H 14.5 L 19.5,7.5 V 21.5 H 5 Z", "M 14.5,3 V 7.5 H 19 M 8,12 H 16.5 M 8,15 H 16.5 M 8,18 H 14"), tone));
        }
        if (KnownFolders.TryGetValue(glyph, out var known))
        {
            var tone = ThemeColors.Parse(known.Tone);
            return Picture("known:" + glyph, size, tone, dc => DrawFolder(dc, tone, known.Mark));
        }
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var folderTone = ThemeColors.Parse(FolderColors[PathIndex(path, FolderColors.Length)]);
        foreach (var (keywords, color, detail) in FolderPurposes)
        {
            if (!Array.Exists(keywords, word => name.Contains(word, StringComparison.OrdinalIgnoreCase))) continue;
            var tone = Tint(ThemeColors.Parse(color), folderTone, .32);
            return Picture("purpose:" + detail, size, tone, dc => DrawFolder(dc, tone, detail));
        }
        return Picture("folder", size, folderTone, dc => DrawFolder(dc, folderTone, "M 5.5,10.5 H 17.5"));
    }

    static int PathIndex(string path, int count)
    {
        uint hash = 2166136261;
        foreach (var character in Path.TrimEndingDirectorySeparator(path))
            hash = unchecked((hash ^ char.ToUpperInvariant(character)) * 16777619);
        return (int)(hash % count);
    }

    static ArtworkImage Picture(string key, double size, Color tone, Action<DrawingContext> draw)
    {
        var image = new ArtworkImage { Width = size, Height = size, Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        image.SetArtwork(Drawing(key, tone, draw), tone);
        return image;
    }

    static DrawingImage Drawing(string key, Color tone, Action<DrawingContext> draw)
    {
        if (!Cache.TryGetValue((key, tone), out var source))
        {
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 24, 24));
                draw(dc);
            }
            source = new DrawingImage(drawing);
            source.Freeze();
            if (Cache.Count < 256) Cache[(key, tone)] = source;
        }
        return source;
    }

    static void DrawSymbol(DrawingContext dc, Symbol symbol, Color tone)
    {
        dc.DrawGeometry(Material(tone), Outline(tone), Geometry.Parse(symbol.Face));
        if (symbol.AccentFace.Length > 0)
            dc.DrawGeometry(IconAccent.Brush(Tint(tone, Colors.White, .58)), Outline(tone, .6), Geometry.Parse(symbol.AccentFace));
        Detail(dc, tone, symbol.Details);
    }

    static void DrawFolder(DrawingContext dc, Color tone, string detail)
    {
        dc.DrawGeometry(Material(Tint(tone, Colors.Black, .18)), Outline(tone),
            Geometry.Parse("M 2,19 V 5 C 2,4 3,3.5 4,3.5 H 9 L 11.5,6 H 20 Q 22,6 22,8 V 19 Z"));
        dc.DrawGeometry(Material(tone), Outline(tone),
            Geometry.Parse("M 2,9.5 C 2,8.7 2.7,8.3 4,8.3 H 20 Q 22,8.3 22,10 V 19.5 Q 22,21 20,21 H 4 Q 2,21 2,19.5 Z"));
        Detail(dc, tone, detail);
    }

    static void DrawDrive(DrawingContext dc, string glyph, Color tone)
    {
        if (glyph == "\uE958")
        {
            dc.DrawEllipse(Material(tone), Outline(tone), new Point(12, 11.5), 9, 9);
            dc.DrawEllipse(Brushes.WhiteSmoke, Outline(tone, .7), new Point(12, 11.5), 2.5, 2.5);
            Detail(dc, tone, "M 6,6.5 L 9.5,10 M 14.5,13 L 18,17");
            return;
        }
        if (glyph == "\uE88E")
        {
            DrawSymbol(dc, new Symbol("", "M 8,8 H 16 V 21 H 8 Z M 9.5,3 H 14.5 V 8 H 9.5 Z", "M 10.5,14 H 13.5 M 11,5 H 11.1 M 13,5 H 13.1"), tone);
            return;
        }
        dc.DrawGeometry(Material(tone), Outline(tone), Geometry.Parse("M 2.5,12 L 6,6 H 18 L 21.5,12 V 18 Q 21.5,20 19.5,20 H 4.5 Q 2.5,20 2.5,18 Z"));
        dc.DrawGeometry(IconAccent.Brush(Tint(tone, Colors.Black, .44)), Outline(tone), Geometry.Parse("M 2.5,12 H 21.5 V 18 Q 21.5,20 19.5,20 H 4.5 Q 2.5,20 2.5,18 Z"));
        Detail(dc, tone, "M 5.5,16.7 H 9 M 18.2,16.7 H 18.3");
        if (glyph == "\uE782")
            dc.DrawGeometry(IconAccent.Brush(Tint(tone, Colors.White, .61)), null,
                Geometry.Parse("M 11.5,4 H 15 V 7.5 H 11.5 Z M 16,4 H 19.5 V 7.5 H 16 Z M 11.5,8.5 H 15 V 12 H 11.5 Z M 16,8.5 H 19.5 V 12 H 16 Z"));
        else if (glyph == "\uE968") Detail(dc, tone, "M 8,9 H 16 M 12,7 V 11");
    }

    static void DrawGlyph(DrawingContext dc, string glyph, Color tone, bool monochrome = false)
    {
        var formatted = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe MDL2 Assets"), 16, Brushes.White, 1);
        var geometry = formatted.BuildGeometry(new Point(0, 0));
        if (geometry.Bounds.IsEmpty) return;
        var bounds = geometry.Bounds;
        dc.PushTransform(new TranslateTransform(12 - bounds.Left - bounds.Width / 2, 12 - bounds.Top - bounds.Height / 2));
        dc.DrawGeometry(monochrome ? IconAccent.Brush(tone) : Material(tone), monochrome ? null : Outline(tone, .85), geometry);
        dc.Pop();
    }

    static Color Tint(Color tone, Color shade, double amount) => FylrWindow.Blend(tone, shade, amount, 255);
    static Brush Material(Color tone) => new LinearGradientBrush(Tint(tone, Colors.White, .30), Tint(tone, Colors.Black, .22), 90);
    static Pen Outline(Color tone, double size = .85) => new(IconAccent.Brush(Tint(tone, Colors.Black, .50)), size) { LineJoin = PenLineJoin.Round };

    static void Detail(DrawingContext dc, Color tone, string path)
    {
        if (path.Length == 0) return;
        var geometry = Geometry.Parse(path);
        dc.DrawGeometry(null, new Pen(IconAccent.Brush(Tint(tone, Colors.Black, .45)), 2) { LineJoin = PenLineJoin.Round }, geometry);
        dc.DrawGeometry(null, new Pen(IconAccent.Brush(Tint(tone, Colors.White, .82)), 1.12) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geometry);
    }

    internal sealed class ArtworkImage : Image
    {
        static readonly DependencyProperty UseMonochromeProperty = DependencyProperty.Register(nameof(UseMonochrome), typeof(bool),
            typeof(ArtworkImage), new PropertyMetadata(false, (sender, _) => ((ArtworkImage)sender).Redraw()));
        static readonly DependencyProperty MonochromeInkProperty = DependencyProperty.Register(nameof(MonochromeInk), typeof(Brush),
            typeof(ArtworkImage), new PropertyMetadata(null, (sender, _) => ((ArtworkImage)sender).Redraw()));
        string? command;
        ImageSource? artwork;
        Color artworkAccent;

        internal bool UseMonochrome => (bool)GetValue(UseMonochromeProperty);
        Brush? MonochromeInk => (Brush?)GetValue(MonochromeInkProperty);
        internal Color? ActiveAccent => UseMonochrome ? null : artworkAccent;
        internal event Action<Color?>? AccentChanged;

        internal void FollowCommandTheme(string glyph, Brush? color)
        {
            command = glyph;
            if (color == null) SetResourceReference(MonochromeInkProperty, "FylrButtonGlyph");
            else SetValue(MonochromeInkProperty, color);
            SetResourceReference(UseMonochromeProperty, "FylrMonochromeCommands");
        }

        internal void SetArtwork(ImageSource image, Color accent)
        {
            artwork = image;
            artworkAccent = accent;
            IconAccent.Set(this, accent);
            Redraw();
        }

        void Redraw()
        {
            if (UseMonochrome && command is { } glyph)
            {
                var tone = SystemParameters.HighContrast ? SystemColors.WindowTextColor :
                    (MonochromeInk as SolidColorBrush)?.Color ?? SystemColors.WindowTextColor;
                Source = Drawing("mono:" + glyph, tone, dc => DrawGlyph(dc, glyph, tone, monochrome: true));
            }
            else Source = artwork;
            AccentChanged?.Invoke(ActiveAccent);
        }
    }
}
