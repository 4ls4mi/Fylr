using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Fylr;

internal static class PartitionLightingSmoke
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static void Run()
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml")
        });
        var finishPixels = new HashSet<string>(StringComparer.Ordinal);
        var trackLayouts = new HashSet<(double Height, Thickness Inset)>();
        foreach (var preset in PartitionStyles.Choices)
        {
            var rail = FylrWindow.CreateDriveCapacityRail(100, 26, 5, true, preset.Id, Brushes.Black, highContrast: false);
            var finish = Fill(rail);
            Check(Grid.GetRow(finish) == 1 && Grid.GetColumn(finish) == 0 && Grid.GetColumnSpan(finish) == 1 &&
                rail.ColumnDefinitions[0].Width == new GridLength(.74, GridUnitType.Star),
                preset.Label + " preserves the actual horizontal used width");
            var reflected = rail.Children.OfType<Grid>().Single();
            var falloff = (LinearGradientBrush)reflected.Background;
            Check(reflected.ClipToBounds && Grid.GetColumnSpan(reflected) == 1 &&
                rail.RowDefinitions[0].Height.Value <= 7 && falloff.GradientStops[0].Color.A == 0,
                preset.Label + " confines reflected light to the used edge");
            finishPixels.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Render(rail))));
            var housing = Housing(rail);
            var usedWidth = finish.ActualWidth;
            Check(rail.RowDefinitions[1].ActualHeight > 0 && Math.Abs(usedWidth - housing.ActualWidth * .74) <= 1,
                preset.Label + " keeps the measured used proportion after insetting the track");
            trackLayouts.Add((rail.RowDefinitions[1].ActualHeight, rail.Margin));
        }
        Check(finishPixels.Count == PartitionStyles.Choices.Count, "all partition presets render distinct horizontal finishes");
        Check(trackLayouts.Count == PartitionStyles.Choices.Count, "all preset meters differ in height or track placement within the tile");

        var twin = Arranged(PartitionStyles.TwinRail);
        var twinTrack = Housing(twin);
        Check(twinTrack.Clip.FillContains(new Point(13, twinTrack.ActualHeight * .2)) &&
            !twinTrack.Clip.FillContains(new Point(13, twinTrack.ActualHeight * .53)) &&
            twinTrack.Clip.FillContains(new Point(13, twinTrack.ActualHeight * .8)),
            "Twin Rail uses two physical horizontal rails separated by a gap");
        var segments = Housing(Arranged(PartitionStyles.Pulse));
        Check(segments.Clip.FillContains(new Point(6, 3)) && !segments.Clip.FillContains(new Point(10, 3)) &&
            segments.Clip.FillContains(new Point(15, 3)), "Pulse has separated blocks in both the track and fill");
        var halo = Housing(Arranged(PartitionStyles.Halo));
        Check(!halo.Clip.FillContains(new Point(0.2, 0.2)) && halo.Clip.FillContains(new Point(8, 2)),
            "Halo cuts the track into a rounded pill");
        var recess = Arranged(PartitionStyles.Afterglow);
        Check(Fill(recess).Clip.Bounds.Height < Housing(recess).Clip.Bounds.Height,
            "Afterglow recesses the filled portion vertically inside the housing");
        var empty = Arranged(PartitionStyles.TwinRail, free: 100);
        Check(Housing(empty).Clip != null && empty.Children.Count == 1, "empty partitions keep their rail shape without a fill");

        Color BaseColor(long free, string style) =>
            ((LinearGradientBrush)Fill(FylrWindow.CreateDriveCapacityRail(100, free, 5, true, style, Brushes.Black, false)).Background)
                .GradientStops[2].Color;
        var blue = BaseColor(25, PartitionStyles.Pulse);
        var red = BaseColor(2, PartitionStyles.Pulse);
        Check(blue.B > blue.R && red.R > red.B && blue == BaseColor(25, PartitionStyles.Halo) && red == BaseColor(2, PartitionStyles.Halo),
            "changing the finish preserves normal and critical capacity colors");
        var highContrast = FylrWindow.CreateDriveCapacityRail(100, 26, 5, true, PartitionStyles.TwinRail, Brushes.Black, highContrast: true);
        Check(highContrast.RowDefinitions[0].Height.Value == 0 && Fill(highContrast).Background is SolidColorBrush contrast &&
            contrast.Color == SystemColors.HighlightColor, "high contrast retains the solid system-color meter");
        Check(FylrWindow.CreateDriveCapacityRail(0, 0, 5, true, PartitionStyles.Pulse, Brushes.Black, false).Children.Count == 1 &&
            FylrWindow.CreateDriveCapacityRail(100, 100, 5, true, PartitionStyles.Pulse, Brushes.Black, false).Children.Count == 1,
            "an unavailable or empty drive has no artificial used fill or reflection");

        var type = typeof(FylrWindow);
        var window = (FylrWindow)type.GetConstructors(Instance).Single(ctor => ctor.GetParameters().Length == 4)
            .Invoke(["partition-lighting-smoke", true, null, false]);
        VerifyCards(application, window);
        // Use a synthetic page with no drive widgets. This exercises the real setting
        // and gallery without opening a window, changing preferences on disk, or reading a user file.
        var tab = ((IList)type.GetField("tabs", Instance)!.GetValue(window)!)[0]!;
        tab.GetType().GetField("Location", Instance)!.SetValue(tab, "@recent");
        var prefs = (Preferences)type.GetField("prefs", Instance)!.GetValue(window)!;
        var build = type.GetMethod("DriveCapacityBar", Instance)!;
        var set = type.GetMethod("SetPartitionStyle", Instance)!;
        var options = type.GetMethod("PartitionStyleOptions", Instance)!;
        prefs.VividHighlights = false;
        set.Invoke(window, [PartitionStyles.TwinRail]);
        var customRail = Rail();
        Check(prefs.PartitionStyle == PartitionStyles.TwinRail && SelectedOption() == "D · Twin Rail" &&
            (SystemParameters.HighContrast || customRail.RowDefinitions[0].Height.Value == 5),
            "a deliberate Fylr finish applies with vivid file artwork turned off");
        prefs.UseWindowsAppearance = true;
        Check(SelectedOption() == "Windows default" && Rail().RowDefinitions[0].Height.Value == 0,
            "Windows appearance defaults to the plain meter");
        set.Invoke(window, [PartitionStyles.Beacon]);
        Check(prefs.WindowsPartitionStyle == PartitionStyles.Beacon && prefs.PartitionStyle == PartitionStyles.TwinRail &&
            SelectedOption() == "E · Beacon" && (SystemParameters.HighContrast || Rail().RowDefinitions[0].Height.Value == 6),
            "an explicit Windows choice applies independently to live capacity rails and the gallery");
        var restored = JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(prefs))!;
        Check(restored.WindowsPartitionStyle == PartitionStyles.Beacon && restored.PartitionStyle == PartitionStyles.TwinRail,
            "the separate appearance preferences survive serialization");
        set.Invoke(window, [null]);
        Check(prefs.WindowsPartitionStyle == null && Rail().RowDefinitions[0].Height.Value == 0 && SelectedOption() == "Windows default",
            "choosing Windows default restores the plain meter");
        prefs.UseWindowsAppearance = false;
        Check(SelectedOption() == "D · Twin Rail", "leaving Windows appearance restores the saved Fylr finish");

        Grid Rail() => (Grid)build.Invoke(window, [100L, 26L, 5d, true])!;
        string SelectedOption()
        {
            var gallery = (DependencyObject)options.Invoke(window, null)!;
            return AutomationProperties.GetName(Descendants(gallery).OfType<RadioButton>().Single(button => button.IsChecked == true));
        }
        Grid Arranged(string id, long free = 26)
        {
            var rail = FylrWindow.CreateDriveCapacityRail(100, free, 5, true, id, Brushes.Black, highContrast: false);
            Render(rail);
            return rail;
        }
    }

    static Border Fill(Grid rail) => rail.Children.OfType<Border>().Single(border => Grid.GetColumnSpan(border) == 1);
    static Border Housing(Grid rail) => rail.Children.OfType<Border>().Single(border => Grid.GetColumnSpan(border) == 2);

    static void VerifyCards(Application app, FylrWindow window)
    {
        var type = typeof(FylrWindow);
        var frame = type.GetMethod("CreateDriveCardFrame", Instance)!;
        var options = type.GetMethod("PartitionStyleOptions", Instance)!;
        var paint = type.GetMethod("PaintDriveCapacityCard", BindingFlags.Static | BindingFlags.NonPublic)!;
        var prefs = (Preferences)type.GetField("prefs", Instance)!.GetValue(window)!;
        prefs.UseWindowsAppearance = false;
        app.Resources["HomeDriveFill"] = new SolidColorBrush(Color.FromRgb(35, 38, 45));
        app.Resources["FylrItemHover"] = Brushes.SlateGray;
        app.Resources["FylrItemHoverEdge"] = Brushes.LightSteelBlue;
        app.Resources["FylrItemSelected"] = Brushes.SteelBlue;
        app.Resources["FylrItemSelectedEdge"] = Brushes.LightSkyBlue;

        Border Card(string? style, bool highContrast = false)
        {
            var content = new DockPanel();
            var rail = FylrWindow.CreateDriveCapacityRail(100, 26, 5, true, style, Brushes.Gray, highContrast);
            DockPanel.SetDock(rail, Dock.Bottom);
            content.Children.Add(rail);
            content.Children.Add(new TextBlock { Text = "Local Disk (C:)", Foreground = Brushes.White, Margin = new Thickness(17, 15, 20, 0) });
            return (Border)frame.Invoke(window, [content, style, highContrast])!;
        }

        var cards = PartitionStyles.Choices.ToDictionary(preset => preset.Label, preset => Card(preset.Id));
        const int width = 180, height = 65;
        var samples = cards.Select(pair => (pair.Key, Pixels: Render(pair.Value, new Size(width, height)).Take(width * 46 * 4).ToArray())).ToArray();
        for (var i = 0; i < samples.Length; i++)
        for (var j = i + 1; j < samples.Length; j++)
        {
            var a = samples[i];
            var b = samples[j];
            var changed = 0;
            for (var pixel = 0; pixel < a.Pixels.Length; pixel += 4)
                if (Math.Abs(a.Pixels[pixel] - b.Pixels[pixel]) + Math.Abs(a.Pixels[pixel + 1] - b.Pixels[pixel + 1]) +
                    Math.Abs(a.Pixels[pixel + 2] - b.Pixels[pixel + 2]) >= 12) changed++;
            if (changed < width * 46 * .07)
                throw new InvalidOperationException(a.Key + " appears too similar to " + b.Key + " above the capacity bar (" + changed + " pixels).");
        }
        Check(cards.Values.Select(card => card.CornerRadius).Distinct().Count() >= 7 &&
            cards.Values.Select(card => card.BorderThickness).Distinct().Count() >= 3,
            "all partition choices differ across the card surface, with distinct corner and border treatments");

        var gallery = (DependencyObject)options.Invoke(window, null)!;
        var previews = Descendants(gallery).OfType<RadioButton>().ToDictionary(
            option => AutomationProperties.GetName(option),
            option => Descendants((DependencyObject)option.Content).OfType<Border>().First());
        Check(SystemParameters.HighContrast || cards.All(pair =>
            previews[pair.Key].CornerRadius == pair.Value.CornerRadius && previews[pair.Key].BorderThickness == pair.Value.BorderThickness),
            "settings previews use the live drive-card geometry");

        var selected = cards["D · Twin Rail"];
        var surface = (Grid)selected.Child;
        var coat = surface.Background;
        var idleEdge = selected.BorderBrush;
        var wash = surface.Children.OfType<Border>().Single();
        paint.Invoke(null, [selected, false, true]);
        Check(ReferenceEquals(surface.Background, coat) && ReferenceEquals(wash.Background, Brushes.SlateGray) &&
            wash.Opacity is > 0 and < 1 && ReferenceEquals(selected.BorderBrush, Brushes.LightSteelBlue),
            "hover adds the menu colors without covering the partition finish");
        var hoverOpacity = wash.Opacity;
        paint.Invoke(null, [selected, true, true]);
        Check(ReferenceEquals(surface.Background, coat) && ReferenceEquals(wash.Background, Brushes.SteelBlue) &&
            wash.Opacity > hoverOpacity && wash.Opacity < 1 && ReferenceEquals(selected.BorderBrush, Brushes.LightSkyBlue),
            "selection keeps the same card finish and takes priority over hover");
        paint.Invoke(null, [selected, false, false]);
        Check(wash.Background == null && ReferenceEquals(selected.BorderBrush, idleEdge), "leaving restores the preset's original border");

        var native = Card(null);
        var contrast = Card(PartitionStyles.Halo, highContrast: true);
        Check(native.Child is DockPanel && native.CornerRadius == new CornerRadius(8) &&
            contrast.Child is DockPanel && contrast.CornerRadius == native.CornerRadius &&
            contrast.Background == SystemColors.WindowBrush && contrast.BorderBrush == SystemColors.WindowTextBrush,
            "Windows default and high contrast keep a plain drive-card surface");
    }

    static byte[] Render(Grid rail) => Render(rail, new Size(160, rail.Height + rail.Margin.Top + rail.Margin.Bottom));

    static byte[] Render(FrameworkElement element, Size size)
    {
        element.Measure(size);
        element.Arrange(new Rect(size));
        element.UpdateLayout();
        var image = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(element);
        var stride = image.PixelWidth * 4;
        var pixels = new byte[stride * image.PixelHeight];
        image.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var element in Descendants(child)) yield return element;
    }

    static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("PASS: " + description);
    }
}
