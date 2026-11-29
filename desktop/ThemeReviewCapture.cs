using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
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
    bool reviewInteractions;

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
        reviewInteractions = args.Contains("--review-interactions");
#if !FYLR_REVIEW_BASELINE
        if (Option("--review-sounds=") is { } soundDirectory) ExportFeedbackWaves(soundDirectory);
#endif
        reviewDeleteDialog = Option("--review-dialog=") == "delete";
        reviewContextMenu = Option("--review-dialog=") == "menu";
        AfterglowFamily.Alternate = style is "tide" or "solar" or "jade";
        prefs.TileStyle = style switch
        {
            "rose" or "tide" or "before" => TileStyles.MintGlass,
            "violet" or "solar" => TileStyles.InkAndEnamel,
            "polar" or "jade" => TileStyles.SmokedViolet,
            _ => throw new ArgumentException("Unknown review style.")
        };
        prefs.ShowHomeBanner = false;
        prefs.Directories = false;
        prefs.ControlPanelView = "Category";
        string[] names = ["Games", "Projects", "Fylr.exe", "session.rig"];
        prefs.Favorites = names.Select(name => Path.Combine(reviewFixture, name)).ToList();
        prefs.Recent = new[] { "notes.txt", "Audio" }.Select(name => Path.Combine(reviewFixture, name)).ToList();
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

#if !FYLR_REVIEW_BASELINE
    void CaptureReviewInteractions(string output)
    {
        const string suffix = "-grid-rest.png";
        if (!output.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || reviewFixture == null ||
            !StringComparer.OrdinalIgnoreCase.Equals(reviewFixture, Location))
            throw new InvalidOperationException("Interactive captures require the isolated grid fixture.");
        var prefix = output[..^suffix.Length];
        var games = drawnItems[Path.Combine(reviewFixture, "Games")];
        var file = drawnItems[Path.Combine(reviewFixture, "session.rig")];
        var refresh = ReviewButton(root, "Refresh (F5)");
        var favourites = ReviewButton(sidebar, "Favourites");
        var targets = new Dictionary<string, object>();
        (string Key, string Scene, FrameworkElement Owner, Action<bool> Hover)[] states =
        [
            ("games", "grid-hover", games, active => PaintSelection(games, Path.Combine(reviewFixture, "Games"), active)),
            ("file", "file-hover", file, active => PaintSelection(file, Path.Combine(reviewFixture, "session.rig"), active)),
            ("button", "button-hover", refresh, active => NeonChrome.SetPreviewHover(refresh, active)),
            ("sidebar", "sidebar-hover", favourites, active => NeonChrome.SetPreviewHover(favourites, active))
        ];
        foreach (var (key, _, owner, _) in states)
        {
            var rect = owner.TransformToAncestor(root).TransformBounds(new Rect(owner.RenderSize));
            if (!owner.IsVisible || rect.Width < 1 || rect.Height < 1 ||
                rect.Left < 0 || rect.Top < 0 || rect.Right > root.ActualWidth || rect.Bottom > root.ActualHeight)
                throw new InvalidOperationException($"The {key} hotspot is outside the visible window: {rect}.");
            targets[key] = new { x = rect.X, y = rect.Y, width = rect.Width, height = rect.Height };
        }
        SaveWindowScreenshot(output);
        File.WriteAllText(prefix + "-targets.json", JsonSerializer.Serialize(new
        {
            width = (int)Math.Ceiling(root.ActualWidth), height = (int)Math.Ceiling(root.ActualHeight), targets
        }));
        // Use one untouched fixture window for all frames. Let each real hover transition settle.
        var position = 0;
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(350) };
        timer.Tick += (_, _) =>
        {
            try
            {
                root.UpdateLayout();
                SaveWindowScreenshot(prefix + "-" + states[position].Scene + ".png");
                states[position].Hover(false);
                if (++position < states.Length)
                    states[position].Hover(true);
                else
                {
                    timer.Stop();
                    Application.Current.Shutdown();
                }
            }
            catch (Exception error)
            {
                timer.Stop();
                Console.Error.WriteLine(error);
                Application.Current.Shutdown(1);
            }
        };
        states[position].Hover(true);
        timer.Start();
    }

    void CaptureHomeDisclosure(string output)
    {
        if (reviewFixture == null || Location != Home || !output.EndsWith("-home.png"))
            throw new InvalidOperationException("Expected an isolated Home view.");
        var note = Path.Combine(reviewFixture, "notes.txt");
        Button Toggle() => ReviewDescendants(root).OfType<Button>().Single(button =>
            AutomationProperties.GetAutomationId(button) == "HomeRecentActivity");
        void InvokeToggle()
        {
            var button = Toggle();
            var peer = new ButtonAutomationPeer(button);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!).Invoke();
        }
        void Check(bool open)
        {
            var state = AutomationProperties.GetItemStatus(Toggle());
            if (!state.Equals(open ? "Expanded" : "Collapsed", StringComparison.OrdinalIgnoreCase) || drawnItems.ContainsKey(note) != open)
                throw new InvalidOperationException($"Recent activity state differs from expected {open}, status {state}.");
        }
        Check(false);
        SaveWindowScreenshot(output);
        var rect = Toggle().TransformToAncestor(root).TransformBounds(new Rect(Toggle().RenderSize));
        File.WriteAllText(output[..^4] + "-bounds.json", JsonSerializer.Serialize(new {x=rect.X, y=rect.Y, width=rect.Width, height=rect.Height}));
        InvokeToggle();
        bool captured = false;
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(120) };
        var deadline = Environment.TickCount64 + 12_000;
        timer.Tick += (_, _) =>
        {
            try
            {
                if (Environment.TickCount64 > deadline) throw new TimeoutException("Recent activity did not settle.");
                root.UpdateLayout();
                if (viewportWork.Count != 0 || viewportWorkActive != 0 || viewportWorkDispatch != null || ReviewSizesPending()) return;
                Check(!captured);
                if (!captured)
                {
                    SaveWindowScreenshot(output[..^4] + "-open.png");
                    captured = true;
                    InvokeToggle();
                }
                else
                {
                    timer.Stop();
                    Application.Current.Shutdown();
                }
            }
            catch (Exception error) { timer.Stop(); Console.Error.WriteLine(error); Application.Current.Shutdown(1); }
        };
        timer.Start();
    }

    static Button ReviewButton(DependencyObject parent, string label) =>
        ReviewDescendants(parent).OfType<Button>().FirstOrDefault(button =>
            button.IsVisible && AutomationProperties.GetName(button) == label) ??
            throw new InvalidOperationException($"Missing review button: {label}.");

    static IEnumerable<DependencyObject> ReviewDescendants(DependencyObject current)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(current); index++)
        {
            var child = VisualTreeHelper.GetChild(current, index);
            yield return child;
            foreach (var next in ReviewDescendants(child)) yield return next;
        }
    }

#endif

    void ApplyReviewHover()
    {
        if (reviewFixture == null || reviewHover == null) return;
        var path = Path.Combine(reviewFixture, reviewHover);
        if (!drawnItems.TryGetValue(path, out var panel))
            throw new InvalidOperationException("The requested hover target is absent from the view.");
        PaintSelection(panel, path, true);
    }
}
