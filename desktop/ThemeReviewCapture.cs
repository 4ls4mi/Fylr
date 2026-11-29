using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    // The review workflow supplies an isolated fixture to the existing screenshot entry point.
    // Ordinary launches, including normal screenshots without review flags, keep their preferences.
    string? reviewFixture;
    string? reviewHover;
    bool reviewDeleteDialog;
    bool reviewContextMenu;

    void ConfigureReviewCapture()
    {
        if (!visualTest) return;
        var args = Environment.GetCommandLineArgs();
        string? Option(string key) => args.FirstOrDefault(s => s.StartsWith(key, StringComparison.Ordinal))?[key.Length..];
        var style = Option("--review-style=");
        if (style == null) return;
        var fixture = Environment.GetEnvironmentVariable("FYLR_REVIEW_FIXTURE");
        if (string.IsNullOrWhiteSpace(fixture) || !Path.IsPathFullyQualified(fixture) || !Directory.Exists(fixture))
            throw new ArgumentException("Expected an existing review fixture directory.");
        reviewFixture = Path.GetFullPath(fixture);
        reviewHover = Option("--review-hover=");
#if !FYLR_REVIEW_BASELINE
        if (Option("--review-sounds=") is { } soundDirectory) ExportFeedbackWaves(soundDirectory);
#endif
        reviewDeleteDialog = Option("--review-dialog=") == "delete";
        reviewContextMenu = Option("--review-dialog=") == "menu";
        prefs.TileStyle = style switch
        {
            "mint" or "before" => TileStyles.MintGlass,
            "enamel" => TileStyles.InkAndEnamel,
            "violet" => TileStyles.SmokedViolet,
            _ => throw new ArgumentException("Unknown review style.")
        };
        prefs.ShowHomeBanner = false;
        prefs.Directories = false;
        prefs.ControlPanelView = "Category";
        string[] names = ["Games", "Projects", "Fylr.exe", "session.rig"];
        prefs.Favorites = names.Select(name => Path.Combine(reviewFixture, name)).ToList();
        prefs.Recent.Clear();
        prefs.Layouts[Home] = "Tiles";
        prefs.Layouts["folders"] = "Tiles";
    }

    void SeedReviewDrives()
    {
        if (reviewFixture == null) return;
        drives.Clear();
        driveSpace.Clear();
        driveTitles.Clear();
        var storage = Path.GetPathRoot(reviewFixture)!;
        var system = storage.Equals(@"C:\", StringComparison.OrdinalIgnoreCase) ? @"D:\" : @"C:\";
        Add(system, "System", 953, 85.8);
        Add(storage, "Storage", 931.5, 667.3);
        void Add(string path, string name, double total, double free)
        {
            var drive = new DriveInfo(path);
            drives.Add(drive);
            driveTitles[drive.Name] = name;
            const double gb = 1024d * 1024 * 1024;
            // The temporary fixture owns the statistics for the whole life of this capture process.
            driveSpace[drive.Name] = (long.MaxValue, (long)(total * gb), (long)(free * gb));
        }
    }

    void CaptureReviewContextMenu(string output)
    {
        if (reviewFixture == null || !drawnItems.TryGetValue(Path.Combine(reviewFixture, "session.rig"), out var tile) ||
            tile.ContextMenu is not { } menu) throw new InvalidOperationException("Missing file context menu.");
        menu.Placement = PlacementMode.RelativePoint;
        menu.PlacementTarget = tile;
        menu.IsOpen = true;
        // ContextMenu is a WPF popup with its own window. Wait for its actual template to populate.
        var end = Environment.TickCount64 + 4_000;
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            menu.UpdateLayout();
            if (Environment.TickCount64 < end && (menu.Items.Count == 0 || menu.ActualWidth < 1 || menu.ActualHeight < 1)) return;
            timer.Stop();
            try
            {
                if (menu.Items.Count == 0 || menu.ActualWidth < 1 || menu.ActualHeight < 1)
                    throw new InvalidOperationException("The native file menu did not open.");
                var image = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth),
                    (int)Math.Ceiling(menu.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                image.Render(menu);
                using var stream = File.Create(output);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                png.Save(stream);
                menu.IsOpen = false;
                Application.Current.Shutdown();
            }
            catch (Exception error) { Console.Error.WriteLine(error); Application.Current.Shutdown(1); }
        };
        timer.Start();
    }

    bool ReviewSizesPending()
    {
        if (reviewFixture == null || reviewDeleteDialog || reviewContextMenu) return false;
        foreach (var (path, panel) in drawnItems)
        {
            if (panel.DataContext is not FileEntry { Folder: true } entry ||
                !string.Equals(Path.GetDirectoryName(path), reviewFixture, StringComparison.OrdinalIgnoreCase) ||
                !panel.IsLoaded || !ItemIntersectsViewport(panel, scroll)) continue;
            if (!TryFolderMetrics(entry, out _)) return true;
        }
        return false;
    }

    void ApplyReviewHover()
    {
        if (reviewFixture == null || reviewHover == null) return;
        var path = Path.Combine(reviewFixture, reviewHover);
        if (!drawnItems.TryGetValue(path, out var panel))
            throw new InvalidOperationException("The requested hover target is absent from the view.");
        PaintSelection(panel, path, true);
    }
}
