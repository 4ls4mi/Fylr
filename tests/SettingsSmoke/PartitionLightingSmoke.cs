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
        }
        Check(finishPixels.Count == PartitionStyles.Choices.Count, "all partition presets render distinct horizontal finishes");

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
    }

    static Border Fill(Grid rail) => rail.Children.OfType<Border>().Single(border => Grid.GetColumnSpan(border) == 1);

    static byte[] Render(Grid rail)
    {
        var size = new Size(160, rail.Height);
        rail.Measure(size);
        rail.Arrange(new Rect(size));
        var image = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(rail);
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
