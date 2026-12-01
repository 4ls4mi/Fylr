using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Fylr;

internal static class ControlPanelIcons
{
    const string MicrosoftPrefix = "Microsoft.";
    static readonly RectangleGeometry Tile = new(new Rect(.75, .75, 30.5, 30.5), 8, 8);
    static readonly (string Fill, string Rim, string Main, string Detail)[] IconColors =
    [
        ("#322056", "#8B5DE6", "#CAAAFF", "#FAE6FF"),
        ("#123947", "#258990", "#60E7DB", "#E0FFFD"),
        ("#422445", "#BB5E96", "#FF9BCA", "#FFE3EF"),
        ("#44302B", "#BA7250", "#FFB579", "#FFEFD3"),
        ("#24355C", "#527ED8", "#90C8FF", "#DAEDFF"),
        ("#263B2B", "#579D69", "#A0EAA9", "#E9FFE7"),
        ("#432637", "#C15D73", "#FF97A8", "#FFDFE7"),
        ("#433825", "#B5974D", "#F8D982", "#FFF8E0")
    ];

    // Each symbol is drawn specifically for Fylr on the same 32-point canvas. The second path adds identifying details.
    static readonly Dictionary<string, (string Outline, string Detail)> Symbols = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Fylr.Navigation.Home"] = (
            "M 6,15 L 16,6 L 26,15 M 9,13 V 25 H 23 V 13",
            "M 13,25 V 18 H 19 V 25 M 12.5,14 H 19.5"),
        ["Fylr.Navigation.Favourites"] = (
            "M 16,6 L 19,12 L 26,13 L 21,18 L 22.2,25 L 16,21.5 L 9.8,25 L 11,18 L 6,13 L 13,12 Z",
            "M 14,15 L 16,17 L 19,14"),
        ["Fylr.Navigation.Recent"] = (
            "M 16,7 A 9,9 0 1 1 8.6,21 M 6,18 L 8,22 L 12,21",
            "M 16,11 V 16 L 20,18.5 M 13,7 H 15"),
        ["Fylr.Navigation.Tags"] = (
            "M 7,17 L 16,7 H 25 V 16 L 16,25 Z",
            "M 20,12 A 1.6,1.6 0 1 0 20,15.2 A 1.6,1.6 0 1 0 20,12 M 11,17 L 15,21"),
        ["Fylr.Navigation.Settings"] = (
            "M 8,10 H 24 M 8,16 H 24 M 8,22 H 24",
            "M 12,7 V 13 M 20,13 V 19 M 15,19 V 25"),
        ["Fylr.Navigation.Libraries"] = (
            "M 7,8 H 11 V 24 H 7 Z M 14,8 H 18 V 24 H 14 Z M 21,9 L 24,8 L 27,23 L 23.5,24 Z",
            "M 7,12 H 11 M 14,20 H 18 M 22,13 L 25,12"),
        ["Fylr.Navigation.Drive"] = (
            "M 9,8 H 23 L 26,17 V 23 H 6 V 17 Z M 6,17 H 26",
            "M 9,20 H 16 M 21,20 H 23"),
        ["Fylr.Navigation.Workspace"] = (
            "M 7,8 H 25 V 24 H 7 Z M 7,13 H 25 M 13,13 V 24",
            "M 10,10 H 11 M 14,10 H 15 M 16,17 H 21 M 16,20 H 23"),
        ["Fylr.RecycleBin"] = (
            "M 7,10 H 25 M 10,10 L 11.5,25 H 20.5 L 22,10 M 13,9 V 7 H 19 V 9",
            "M 14,14 V 21 M 18,14 V 21"),
        ["ControlPanel"] = (
            "M 7,8 H 25 V 25 H 7 Z M 10,13 H 22 M 10,20 H 22",
            "M 14,11 V 15 M 19,18 V 22"),
        ["ActionCenter"] = (
            "M 7,8 H 25 V 21 H 17 L 12,25 V 21 H 7 Z",
            "M 11,14 L 14.5,17.5 L 21,11 M 20,18 H 22"),
        ["AdministrativeTools"] = (
            "M 9,21 L 17,13 A 5,5 0 0 1 23,7 L 20,10 L 22,12 L 25,9 A 5,5 0 0 1 19,15 L 11,24 A 2,2 0 0 1 8,22 Z",
            "M 7,8 L 10,10 L 11,9 L 9,6 Z M 10.5,9.5 L 14,13 M 19,18 L 24,23"),
        ["AutoPlay"] = (
            "M 7,10 A 3,3 0 0 1 10,7 H 17 L 24,14 V 22 A 3,3 0 0 1 21,25 H 10 A 3,3 0 0 1 7,22 Z",
            "M 13,12 L 20,16 L 13,20 Z M 20,7 H 24 V 11"),
        ["BackupAndRestore"] = (
            "M 8,15 A 8,8 0 1 1 10,22 M 7,10 V 16 H 13",
            "M 13,13 L 17,11 L 21,13 L 17,15 Z M 13,13 V 18 L 17,20 L 21,18 V 13 M 17,15 V 20"),
        ["BitLockerDriveEncryption"] = (
            "M 16,22 H 8 A 2,2 0 0 1 6,20 V 12 L 9,7 H 21 L 24,12 V 15 M 6,15 H 15",
            "M 19,17 V 15 A 2.5,2.5 0 0 1 24,15 V 17 M 17,17 H 26 V 25 H 17 Z M 21.5,20 V 22"),
        ["ColorManagement"] = (
            "M 8,16 A 8,8 0 0 1 24,16 C 24,22 17,26 12,23 C 9,21 8,19 8,16 Z",
            "M 16,9 C 11,14 13,18 17,18 C 22,18 22,14 19,11 M 13,20 H 13.1 M 19,21 H 19.1 M 10.5,15 H 10.6"),
        ["CredentialManager"] = (
            "M 6,9 H 26 V 23 H 6 Z M 9,14 H 12 M 9,18 H 11",
            "M 20,13 A 2.5,2.5 0 1 0 20,18 A 2.5,2.5 0 1 0 20,13 M 18,17 L 15,20 H 13 M 15,20 V 22"),
        ["DateAndTime"] = (
            "M 7,10 H 22 V 16 M 7,10 V 24 H 15 M 10,7 V 12 M 19,7 V 12 M 7,15 H 15",
            "M 21,16 A 5,5 0 1 0 21,26 A 5,5 0 1 0 21,16 M 21,18.5 V 21 L 23,22"),
        ["DefaultPrograms"] = (
            "M 6.5,9 H 25.5 V 23 H 6.5 Z M 6.5,13 H 25.5",
            "M 9,11 H 9.1 M 12,11 H 12.1 M 12,18 L 15,21 L 21,15"),
        ["DeviceManager"] = (
            "M 10,10 H 22 V 22 H 10 Z M 13,7 V 10 M 19,7 V 10 M 13,22 V 25 M 19,22 V 25 M 7,13 H 10 M 7,19 H 10 M 22,13 H 25 M 22,19 H 25",
            "M 13.5,13.5 H 18.5 V 18.5 H 13.5 Z"),
        ["DevicesAndPrinters"] = (
            "M 10,13 V 7 H 22 V 13 M 10,22 H 6 V 13 H 26 V 22 H 22 M 10,19 H 22 V 25 H 10 Z",
            "M 9.5,16 H 11 M 14,22 H 18 M 18,10 H 20"),
        ["EaseOfAccessCenter"] = (
            "M 9,12 L 16,15 L 23,12 M 16,15 V 18 L 12,24 M 16,18 L 20,24",
            "M 16,7 A 2,2 0 1 0 16,11 A 2,2 0 1 0 16,7 M 7,20 L 9,22 M 25,20 L 23,22"),
        ["FileHistory"] = (
            "M 8,7 H 18 L 23,12 V 15 M 18,7 V 12 H 23 M 8,7 V 25 H 14",
            "M 22,17 A 4.5,4.5 0 1 0 22,26 A 4.5,4.5 0 1 0 22,17 M 22,19 V 21.5 H 24 M 11,13 H 14 M 11,17 H 15"),
        ["FolderOptions"] = (
            "M 6,11 V 8 H 13 L 16,11 H 25 V 24 H 6 Z",
            "M 10,15 H 21 M 10,20 H 21 M 13,13.5 V 16.5 M 18,18.5 V 21.5"),
        ["Fonts"] = (
            "M 7,23 L 13,9 L 19,23 M 9.5,18 H 16.5",
            "M 20,16 Q 23,14 25,16 V 23 M 25,19 H 22 A 2,2 0 0 0 22,23 H 25"),
        ["FontsAndTypography"] = (
            "M 8,9 H 20 M 14,9 V 23 M 10,23 H 18",
            "M 20,17 H 25 M 22.5,14 V 23"),
        ["IndexingOptions"] = (
            "M 7,8 H 20 V 12 M 7,8 V 23 H 12 M 10,12 H 15 M 10,16 H 12",
            "M 19,14 A 4.5,4.5 0 1 0 19,23 A 4.5,4.5 0 1 0 19,14 M 22.5,22 L 26,25.5"),
        ["InternetOptions"] = (
            "M 16,7 A 9,9 0 1 0 16,25 A 9,9 0 1 0 16,7 M 7,16 H 25",
            "M 16,7 C 10,11 10,21 16,25 M 16,7 C 22,11 22,21 16,25"),
        ["Keyboard"] = (
            "M 6,10 H 26 V 22 H 6 Z",
            "M 9,14 H 10 M 13,14 H 14 M 17,14 H 18 M 21,14 H 22 M 9,18 H 10 M 13,18 H 19 M 22,18 H 23"),
        ["MobilityCenter"] = (
            "M 8,8 H 24 V 19 H 8 Z M 8,19 L 6,23 H 26 L 24,19",
            "M 11,15 L 14,13 L 17,15 L 21,11 M 14,21 H 18"),
        ["Mouse"] = (
            "M 10,13 A 6,6 0 0 1 22,13 V 20 A 6,6 0 0 1 10,20 Z M 10,15 H 22 M 16,8 V 15",
            "M 16,10 V 12 M 24,10 L 26,8 M 25,13 H 27"),
        ["NetworkAndSharingCenter"] = (
            "M 16,12 V 17 M 9,21 V 17 H 23 V 21",
            "M 13,6.5 H 19 V 12 H 13 Z M 6,21 H 12 V 26 H 6 Z M 20,21 H 26 V 26 H 20 Z"),
        ["Fylr.TaskManager"] = (
            "M 6,8 H 26 V 24 H 6 Z M 6,12 H 26",
            "M 9,21 L 12,17 L 15,19 L 19,14 L 23,18"),
        ["Fylr.NetworkConnections"] = (
            "M 6,10 H 26 V 22 H 6 Z M 9,7 H 23 M 10,25 H 22",
            "M 10,14 H 13 M 16,14 H 19 M 10,18 H 22"),
        ["Fylr.AdvancedSharingSettings"] = (
            "M 7,9 H 25 V 23 H 7 Z M 11,13 H 21 M 11,19 H 21",
            "M 16,11 V 15 M 13,17 L 11,19 L 13,21 M 19,17 L 21,19 L 19,21"),
        ["Fylr.MediaStreamingOptions"] = (
            "M 7,8 H 25 V 22 H 7 Z M 11,25 H 21",
            "M 14,12 L 20,15 L 14,18 Z"),
        ["Fylr.InternetOptions"] = (
            "M 16,6 A 10,10 0 1 0 16,26 A 10,10 0 1 0 16,6 M 7,16 H 25",
            "M 16,7 C 11,12 11,20 16,25 M 16,7 C 21,12 21,20 16,25"),
        ["Fylr.WindowsDefenderFirewall"] = (
            "M 16,6 L 25,10 V 17 C 25,22 20,25 16,27 C 12,25 7,22 7,17 V 10 Z",
            "M 11,16 H 21 M 16,11 V 21"),
        ["Fylr.PowerOptions"] = (
            "M 7,10 H 23 V 22 H 7 Z M 23,13 H 26 V 19 H 23",
            "M 16,12 L 12.5,17 H 17.5 L 14,20"),
        ["NotificationAreaIcons"] = (
            "M 7,10 H 25 V 23 H 7 Z M 7,19 H 25",
            "M 18,21 H 18.2 M 21,21 H 21.2 M 23,21 H 23.2 M 18,13 L 21,16 L 24,13"),
        ["PenAndTouch"] = (
            "M 10,18 L 21,7 L 25,11 L 14,22 L 9,23 Z M 19,9 L 23,13",
            "M 6,17 Q 6,12 11,12 M 6,22 Q 3.5,21 4,18 M 15,25 Q 19,23 24,25"),
        ["Personalization"] = (
            "M 7,8 H 25 V 21 H 7 Z M 13,25 H 19 M 16,21 V 25",
            "M 8,18 L 13,13 L 17,16 L 22,11 L 24,14 M 12,11 H 12.1"),
        ["PhoneAndModem"] = (
            "M 12,8 H 17 L 19,12 L 16,15 L 19,18 L 22,15 L 26,17 V 22 C 21,27 7,13 12,8 Z",
            "M 8,9 Q 4,14 9,19 M 6,7 Q 1.5,12 4,19"),
        ["PowerOptions"] = (
            "M 7,10 H 23 V 22 H 7 Z M 23,13 H 26 V 19 H 23",
            "M 16,12 L 12.5,17 H 17.5 L 14,20"),
        ["ProgramsAndFeatures"] = (
            "M 7,11 L 16,6 L 25,11 V 21 L 16,26 L 7,21 Z M 7,11 L 16,16 L 25,11 M 16,16 V 26",
            "M 11.5,8.5 L 20.5,13.5 V 17 L 23,15.5"),
        ["Fylr.WindowsFeatures"] = (
            "M 7,8 H 25 V 24 H 7 Z M 7,13 H 25 M 16,13 V 24",
            "M 10,18 H 13 M 11.5,16.5 V 19.5 M 19,18 H 22 M 9.5,10.5 H 9.6"),
        ["Recovery"] = (
            "M 7,12 A 9,9 0 1 1 8,22 M 6,8 V 13 H 11",
            "M 13,17 H 21 M 17,13 V 21"),
        ["RegionAndLanguage"] = (
            "M 8,23 V 8 M 8,9 C 11,6 15,12 20,9 V 17 C 15,20 11,14 8,17",
            "M 17,22 H 24 M 20.5,18.5 V 25.5 M 24,12 H 26 M 25,11 V 13"),
        ["RemoteAppAndDesktopConnections"] = (
            "M 6,8 H 21 V 19 H 6 Z M 9,23 H 15 M 12,19 V 23 M 17,15 H 26 V 24 H 17 Z",
            "M 11,13 H 17 M 15,11 L 17,13 L 15,15 M 21,19 H 23"),
        ["SecurityAndMaintenance"] = (
            "M 16,6 L 24,9 V 16 C 24,21 20,24 16,26 C 12,24 8,21 8,16 V 9 Z",
            "M 12,16 L 15,19 L 20,13"),
        ["Sound"] = (
            "M 7,13 H 11 L 16,8 V 24 L 11,19 H 7 Z",
            "M 20,12 Q 25,16 20,20 M 23,9 Q 30,16 23,23"),
        ["SpeechRecognition"] = (
            "M 16,7 A 3,3 0 0 1 19,10 V 16 A 3,3 0 0 1 13,16 V 10 A 3,3 0 0 1 16,7 Z M 10,15 V 16 A 6,6 0 0 0 22,16 V 15 M 16,22 V 25 M 12,25 H 20",
            "M 23,10 H 26 M 24.5,8.5 V 11.5"),
        ["StorageSpaces"] = (
            "M 9,9 C 9,5 23,5 23,9 C 23,13 9,13 9,9 Z M 9,9 V 23 C 9,27 23,27 23,23 V 9",
            "M 9,14 C 9,18 23,18 23,14 M 9,18.5 C 9,22.5 23,22.5 23,18.5"),
        ["SyncCenter"] = (
            "M 8,14 A 8,8 0 0 1 23,11 M 20,11.5 L 24,12 L 24.5,8 M 24,18 A 8,8 0 0 1 9,21 M 12,20.5 L 8,20 L 7.5,24",
            "M 13,16 H 19"),
        ["System"] = (
            "M 7,8 H 25 V 21 H 7 Z M 12,25 H 20 M 16,21 V 25",
            "M 9.5,15 H 12 L 14,11 L 16,17 L 18,14 H 22.5"),
        ["TabletPCSettings"] = (
            "M 7,8 H 25 V 24 H 7 Z M 22,8 V 24 M 23.5,16 H 23.6",
            "M 12,19 L 17,14 L 15,12 L 10,17 V 19 Z M 17,19 H 19"),
        ["Taskbar"] = (
            "M 6,8 H 26 V 24 H 6 Z M 6,19 H 26",
            "M 9,21.5 H 10 M 13,21.5 H 14 M 17,21.5 H 18 M 23,21.5 H 23.5"),
        ["TextToSpeech"] = (
            "M 6,8 H 22 V 20 H 15 L 11,24 V 20 H 6 Z",
            "M 9,12 H 17 M 13,12 V 17 M 25,12 Q 29,14 25,17"),
        ["Troubleshooting"] = (
            "M 16,6 L 26,23 H 6 Z",
            "M 13,14 Q 14,11 17,12 Q 20,13 18,15 L 16,17 M 16,20 H 16.1"),
        ["UserAccounts"] = (
            "M 14.5,8 A 4,4 0 1 0 14.5,16 A 4,4 0 1 0 14.5,8 M 7,24 C 7,18 22,18 22,24 Z",
            "M 21,8 Q 25,9 24,13 Q 23,15 21,15 M 23,19 Q 26,20 26,22"),
        ["WindowsDefenderFirewall"] = (
            "M 7,9 H 25 V 23 H 7 Z M 7,14 H 25 M 7,19 H 25",
            "M 12,9 V 14 M 19,9 V 14 M 15,14 V 19 M 21,14 V 19 M 12,19 V 23 M 19,19 V 23"),
        ["WindowsFirewall"] = (
            "M 7,9 H 25 V 23 H 7 Z M 7,14 H 25 M 7,19 H 25",
            "M 13,9 V 14 M 19,9 V 14 M 10,14 V 19 M 16,14 V 19 M 22,14 V 19 M 13,19 V 23 M 19,19 V 23"),
        ["WindowsUpdate"] = (
            "M 6,9 H 26 V 22 H 6 Z M 12,26 H 20 M 16,22 V 26",
            "M 12,16 A 4,4 0 0 1 19,13 M 19,11 V 14 H 16 M 20,15 A 4,4 0 0 1 13,18 M 13,20 V 17 H 16"),
        ["WorkFolders"] = (
            "M 6,11 V 8 H 13 L 16,11 H 25 V 24 H 6 Z",
            "M 11,16 H 21 V 21 H 11 Z M 14,16 V 14 H 18 V 16 M 16,18 V 19"),
    };

    internal static ImageSource SidebarMark(string id, Color main, Color secondary)
    {
        var symbol = Symbols[id];
        var outline = Geometry.Parse(symbol.Outline);
        var detail = Geometry.Parse(symbol.Detail);
        var neon = new SolidColorBrush(main);
        var reflected = new LinearGradientBrush(Colors.White, secondary, 80);
        var halo = new SolidColorBrush(Color.FromArgb(52, main.R, main.G, main.B));
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(3, 3, 26, 26));
            dc.DrawGeometry(null, Stroke(halo, 5.8), outline);
            dc.DrawGeometry(null, Stroke(neon, 2), outline);
            dc.DrawGeometry(null, Stroke(reflected, 1.7), detail);
        }
        drawing.Freeze();
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }

    internal static ImageSource Create(string appletId) => CreateVariant(appletId, appletId);

    internal static ImageSource CreateVariant(string appletId, string paletteKey)
    {
        var highContrast = SystemParameters.HighContrast;
        uint hash = 2166136261u;
        foreach (var character in paletteKey) hash = unchecked((hash ^ char.ToUpperInvariant(character)) * 16777619u);
        var palette = IconColors[hash % (uint)IconColors.Length];
        var fill = highContrast ? SystemColors.WindowBrush : ThemeColors.IconBrush("#342B49", palette.Fill);
        var rim = highContrast ? SystemColors.WindowTextBrush : ThemeColors.IconBrush("#584872", palette.Rim);
        var outline = highContrast ? SystemColors.WindowTextBrush : ThemeColors.IconBrush("#CDADFF", palette.Main);
        var detail = highContrast ? SystemColors.WindowTextBrush : ThemeColors.IconBrush("#F0E9FB", palette.Detail);

        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(fill, Stroke(rim, 1), Tile));
        var artwork = appletId.StartsWith(MicrosoftPrefix, StringComparison.OrdinalIgnoreCase) ? appletId[MicrosoftPrefix.Length..] : appletId;
        if (Symbols.TryGetValue(artwork, out var symbol))
        {
            drawing.Children.Add(new GeometryDrawing(null, Stroke(outline, 1.7), Geometry.Parse(symbol.Outline)));
            drawing.Children.Add(new GeometryDrawing(null, Stroke(detail, 1.55), Geometry.Parse(symbol.Detail)));
        }
        else
        {
            var name = appletId[(appletId.LastIndexOf('.') + 1)..];
            var initials = AppletInitials(name);
            var lettering = new FormattedText(initials, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                11, detail, 1);
            drawing.Children.Add(new GeometryDrawing(detail, null,
                lettering.BuildGeometry(new Point((32 - lettering.Width) / 2, (32 - lettering.Height) / 2))));
        }

        return new DrawingImage(drawing);
    }

    static Pen Stroke(Brush brush, double width) => new(brush, width)
    {
        StartLineCap = PenLineCap.Round,
        EndLineCap = PenLineCap.Round,
        LineJoin = PenLineJoin.Round
    };

    static string AppletInitials(string name)
    {
        var first = '\0';
        var next = '\0';
        for (var index = 0; index < name.Length; index++)
        {
            var letter = name[index];
            if (!char.IsAsciiLetterOrDigit(letter)) continue;
            if (first == '\0')
            {
                first = char.ToUpperInvariant(letter);
            }
            else
            {
                var previous = name[index - 1];
                var startsWord = !char.IsAsciiLetterOrDigit(previous) || (char.IsAsciiLetterLower(previous) && char.IsAsciiLetterUpper(letter));
                if (startsWord) return new string([first, char.ToUpperInvariant(letter)]);
                if (next == '\0') next = char.ToUpperInvariant(letter);
            }
        }
        if (first == '\0') return "CP";
        return next == '\0' ? first.ToString() : new string([first, next]);
    }
}
