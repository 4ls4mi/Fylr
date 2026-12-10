using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

// Drives the real Fylr window through its file actions: copy and paste, selecting the new item, undo and redo,
// move and undo, and delete to the Recycle Bin and restore. Run on an interactive Windows desktop:
//   dotnet run --project tests/FileActionsSmoke
// Replace / Skip prompts are shown by Windows itself and are not part of this test.
static partial class Program
{
    const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Type Browser = Assembly.Load("Fylr.Desktop").GetType("Fylr.FylrWindow", true)!;

    static object? Call(object target, string name, params object?[] args)
    {
        var methods = target.GetType().GetMethods(F).Where(method => method.Name == name).ToArray();
        var method = methods.FirstOrDefault(candidate => candidate.GetParameters().Length == args.Length) ??
            methods.First(candidate => candidate.GetParameters().Skip(args.Length).All(parameter => parameter.IsOptional));
        return method.Invoke(target, args.Concat(method.GetParameters().Skip(args.Length).Select(parameter => parameter.DefaultValue)).ToArray());
    }

    static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    static void Until(Func<bool> condition, string message, int seconds = 20)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            Pump(100);
            if (condition()) return;
        }
        throw new InvalidOperationException("Timed out: " + message);
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }

    static void VerifyQuickVisibility(Window window)
    {
        using var fixture = new VisibilityFixture();
        var path = fixture.Folder.FullName;
        var file = Path.Combine(path, "document.txt");
        var executable = Path.Combine(path, "example.exe");
        var link = Path.Combine(path, "example.lnk");
        var directory = fixture.Folder.CreateSubdirectory("Test folder").FullName;
        var child = Path.Combine(directory, "child.txt");
        File.WriteAllText(file, "fixture");
        File.WriteAllBytes(executable, []);
        File.WriteAllText(child, "child");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        var shortcut = ((dynamic)shell).CreateShortcut(link);
        shortcut.TargetPath = executable;
        shortcut.Save();

        var prefs = Browser.GetField("prefs", F)!.GetValue(window)!;
        prefs.GetType().GetProperty("Hidden")!.SetValue(prefs, false);
        var tabs = (System.Collections.IList)Browser.GetField("tabs", F)!.GetValue(window)!;
        var active = tabs[0]!;
        active.GetType().GetField("Location", F)!.SetValue(active, path);
        Call(window, "BuildFrame");
        Call(window, "RenderAll");

        var selection = (HashSet<string>)Browser.GetField("selection", F)!.GetValue(window)!;
        var refresher = 0;
        ContextMenu OpenMenu(string item, string[]? targets = null)
        {
            Func<string, string[]>? list = targets == null ? null : _ => targets;
            var menu = (ContextMenu)Call(window, "ItemMenu", item, list, null, null, (Action)(() => refresher++))!;
            menu.ApplyTemplate();
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            return menu;
        }
        void Choose(string item, string label, string[]? targets = null)
        {
            int before = refresher;
            OpenMenu(item, targets).Items.OfType<MenuItem>().Single(action => Equals(action.Header, label))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Until(() => refresher > before, "visibility action completes");
        }
        static bool Hidden(string item) => File.GetAttributes(item).HasFlag(FileAttributes.Hidden);

        Choose(link, "Hide");
        Check(Hidden(link) && !Hidden(executable), "Hide changes the shortcut itself and leaves its app visible.");
        Choose(link, "Unhide");
        Check(!Hidden(link), "The same context menu offers Unhide for a hidden shortcut.");

        string[] items = [file, directory, executable];
        selection.UnionWith(items);
        Choose(file, "Hide", items);
        Check(items.All(Hidden) && !Hidden(child) && File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly),
            "One Hide command handles a file, folder, and app while preserving other attributes and folder contents.");
        Check(!items.Any(selection.Contains), "Hidden items are cleared from the active selection.");
        var listing = (System.Collections.IEnumerable)Browser.GetField("visible", F)!.GetValue(window)!;
        var listed = listing.Cast<object>().Select(item => (string)item.GetType().GetProperty("Path")!.GetValue(item)!).ToArray();
        Check(items.All(item => !listed.Contains(item)), "Hidden items disappear while Show hidden items is disabled.");
        prefs.GetType().GetProperty("Hidden")!.SetValue(prefs, true);
        Call(window, "RenderContent");
        listing = (System.Collections.IEnumerable)Browser.GetField("visible", F)!.GetValue(window)!;
        Check(items.All(item => listing.Cast<object>().Any(entry =>
                Equals(entry.GetType().GetProperty("Path")!.GetValue(entry), item) &&
                (bool)entry.GetType().GetProperty("Hidden")!.GetValue(entry)!)),
            "Show hidden items reveals the items with their hidden appearance state.");
        Choose(file, "Unhide", items);
        Check(items.All(item => !Hidden(item)) && File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly),
            "Unhide clears only the Hidden attribute across the selection.");
        Choose(file, "Hide", [Path.Combine(path, "gone.txt"), file]);
        Check(Hidden(file), "A vanished selection member does not block Hide for the remaining items.");
        var rootMenu = OpenMenu(Path.GetPathRoot(path)!);
        Check(!rootMenu.Items.OfType<MenuItem>().Any(item => item.Header is "Hide" or "Unhide"), "Volume roots have no Hide or Unhide action.");
    }

    sealed class VisibilityFixture : IDisposable
    {
        internal DirectoryInfo Folder { get; } = Directory.CreateTempSubdirectory("Fylr-hide-");
        public void Dispose()
        {
            foreach (var item in Folder.EnumerateFiles("*", SearchOption.AllDirectories))
                item.Attributes &= ~FileAttributes.ReadOnly;
            Folder.Delete(recursive: true);
        }
    }

    static void VerifyItemAppearance(Window window)
    {
        const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        var folder = Directory.CreateTempSubdirectory("Fylr-item-appearance-");
        var hiddenFolder = folder.CreateSubdirectory("Hidden folder");
        var regularFolder = folder.CreateSubdirectory("Regular folder");
        var hiddenFile = Path.Combine(folder.FullName, "Hidden file.txt");
        var regularFile = Path.Combine(folder.FullName, "Regular file.txt");
        try
        {
            File.WriteAllText(hiddenFile, "hidden");
            File.WriteAllText(regularFile, "regular");
            File.SetAttributes(hiddenFile, File.GetAttributes(hiddenFile) | FileAttributes.Hidden);
            hiddenFolder.Attributes |= FileAttributes.Hidden | FileAttributes.System;

            var fileEntry = Browser.GetMethod("ReadFileEntry", Static)!;
            var hidden = fileEntry.ReturnType.GetProperty("Hidden")!;
            var visibilityType = Browser.Assembly.GetType("Fylr.ExplorerFileVisibility", true)!;
            object Visibility(bool hidden, bool system) => Activator.CreateInstance(visibilityType, hidden, system)!;
            object? Entry(string path, object visibility) => fileEntry.Invoke(null, [path, Path.GetFileName(path), visibility]);
            Check(Entry(hiddenFile, Visibility(false, false)) == null && Entry(hiddenFolder.FullName, Visibility(true, false)) == null,
                "regular and protected hidden items retain independent visibility settings");
            var entries = new[]
            {
                (Entry(hiddenFile, Visibility(true, false))!, Entry(regularFile, Visibility(false, false))!),
                (Entry(hiddenFolder.FullName, Visibility(false, true))!, Entry(regularFolder.FullName, Visibility(false, false))!)
            };
            Check(entries.All(pair => (bool)hidden.GetValue(pair.Item1)! && !(bool)hidden.GetValue(pair.Item2)!),
                "file entries carry the filesystem hidden attribute for files and folders");

            var findName = Browser.GetMethod("FindNameLabel", Static)!;
            var views = (string[])Browser.GetField("Views", Static)!.GetValue(null)!;
            var paintSelection = Browser.GetMethod("PaintSelectionState", Static)!;
            foreach (var layout in views)
            {
                foreach (var (hiddenEntry, regularEntry) in entries)
                {
                    var hiddenTile = (Border)Call(window, "FileTileVisual", hiddenEntry, layout, false)!;
                    var regularTile = (Border)Call(window, "FileTileVisual", regularEntry, layout, false)!;
                    var hiddenName = (TextBlock)findName.Invoke(null, [hiddenTile])!;
                    var regularName = (TextBlock)findName.Invoke(null, [regularTile])!;
                    if (!SystemParameters.HighContrast)
                    {
                        var gray = ((SolidColorBrush)hiddenName.Foreground).Color;
                        if (gray.R != gray.G || gray.R != gray.B || gray == ((SolidColorBrush)regularName.Foreground).Color ||
                            !Visuals(hiddenTile).Any(element => element.Opacity == .66) || Visuals(regularTile).Any(element => element.Opacity == .66))
                            throw new InvalidOperationException($"Hidden item presentation was lost in {layout}.");
                    }
                    paintSelection.Invoke(null, [hiddenTile, true, false]);
                    if (hiddenTile.Opacity != 1 || hiddenName.Opacity != 1 || hiddenTile.Background == null)
                        throw new InvalidOperationException($"Hidden item selection or its name was faded in {layout}.");
                }
            }
            Check(true, "all eight file layouts keep hidden artwork faded and names and selection readable");

            // Since 0.3.80 the protection commands live in the shorter menu's "Hide & lock" submenu, so look through submenus too.
            static IEnumerable<MenuItem> AllItems(ItemsControl root) =>
                root.Items.OfType<MenuItem>().SelectMany(item => new[] { item }.Concat(AllItems(item)));
            foreach (var path in new[] { hiddenFile, hiddenFolder.FullName })
            {
                var menu = (ContextMenu)Call(window, "ItemMenu", path)!;
                menu.ApplyTemplate();
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
                var commands = menu.Items.OfType<MenuItem>().ToArray();
                Check(commands.Count(item => Equals(item.Header, "Properties")) == 1 &&
                      commands.Single(item => Equals(item.Header, "More options")).Items.OfType<MenuItem>()
                          .All(item => !((string)item.Header).Contains("Properties", StringComparison.OrdinalIgnoreCase)),
                    $"Properties is a direct context command for {(Directory.Exists(path) ? "folders" : "files")}");
                var everything = AllItems(menu).ToArray();
                Check(everything.Count(item => Equals(item.Header, "Protect copy with password…")) == 1,
                    $"Copy protection stays available for {(Directory.Exists(path) ? "folders" : "files")}");
                Check(everything.Count(item => Equals(item.Header, "Lock with password…")) == 1,
                    $"In-place locking stays available for {(Directory.Exists(path) ? "folders" : "files")}");
            }

            var protectedPath = Path.Combine(folder.FullName, "sample.fylrlock");
            File.WriteAllBytes(protectedPath, []);
            var protectedMenu = (ContextMenu)Call(window, "ItemMenu", protectedPath)!;
            protectedMenu.ApplyTemplate();
            protectedMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            Check(AllItems(protectedMenu).Any(item => Equals(item.Header, "Unlock with password…")),
                "Protected copies show an Unlock command.");
            var fileLock = Browser.Assembly.GetType("Fylr.ProtectedFiles", true)!.GetMethod("LockInPlace", Static)!;
            fileLock.Invoke(null, [regularFile, "test file password", default(System.Threading.CancellationToken)]);
            var lockedMenu = (ContextMenu)Call(window, "ItemMenu", regularFile)!;
            lockedMenu.ApplyTemplate();
            lockedMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            Check(AllItems(lockedMenu).Any(item => Equals(item.Header, "Unlock with password…")) &&
                !AllItems(lockedMenu).Any(item => Equals(item.Header, "Lock with password…")),
                "An in-place lock keeps its original extension and offers Unlock.");

            var app = Path.Combine(folder.FullName, "test.exe");
            File.WriteAllBytes(app, []);
            var appMenu = (ContextMenu)Call(window, "ItemMenu", app)!;
            appMenu.ApplyTemplate();
            appMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            Check(AllItems(appMenu).Any(item => Equals(item.Header, "Require password to launch in Fylr…")),
                "Executables show the Fylr launch password command.");
            var storePath = Path.Combine(folder.FullName, "app-locks.json");
            var storeType = Browser.Assembly.GetType("Fylr.AppLaunchLocks", true)!;
            object MakeStore() => Activator.CreateInstance(storeType, storePath)!;
            const string secret = "test app password";
            Call(MakeStore(), "Enable", app, secret);
            var digest = Call(MakeStore(), "Get", app.ToUpperInvariant())!;
            Check(!File.ReadAllText(storePath).Contains(secret, StringComparison.Ordinal) &&
                (bool)Call(digest, "Matches", secret)! && !(bool)Call(digest, "Matches", "incorrect")!,
                "The app lock persists a salted hash and verifies passwords across instances.");
            Check(!(bool)Call(MakeStore(), "Remove", app, "incorrect")! && Call(MakeStore(), "Get", app) != null &&
                (bool)Call(MakeStore(), "Remove", app, secret)! && Call(MakeStore(), "Get", app) == null,
                "Removing an app lock requires the existing password.");
        }
        finally
        {
            if (File.Exists(hiddenFile)) File.SetAttributes(hiddenFile, FileAttributes.Normal);
            hiddenFolder.Attributes &= ~(FileAttributes.Hidden | FileAttributes.System);
            folder.Delete(recursive: true);
        }

        static IEnumerable<FrameworkElement> Visuals(DependencyObject element)
        {
            if (element is FrameworkElement visual) yield return visual;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
                foreach (var child in Visuals(VisualTreeHelper.GetChild(element, i))) yield return child;
        }
    }

    static void VerifyWindowsIconGrid(Window window, Application app)
    {
        const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        var preferences = Browser.GetField("prefs", F)!.GetValue(window)!;
        preferences.GetType().GetProperty("UseWindowsAppearance")!.SetValue(preferences, true);
        preferences.GetType().GetProperty("ShowFileNameExtensions")!.SetValue(preferences, true);
        var typography = Browser.Assembly.GetType("Fylr.AppTypography", true)!.GetMethod("Apply", Static)!;
        var entry = Browser.Assembly.GetType("Fylr.FileEntry", true)!;
        var shortName = "Photos.jpg";
        var longName = "Screenshot captured before the very last version of a long filename was saved.png";
        var continuousName = new string('W', 95);
        object Entry(string name, bool folder)
        {
            var path = Path.Combine(Path.GetTempPath(), name);
            var item = Activator.CreateInstance(entry, [path, name, folder, 16971L, DateTime.UnixEpoch, folder ? "File folder" : "Image"])!;
            if (folder) entry.GetProperty("Hidden")!.SetValue(item, true);
            return item;
        }
        var fixtureArtwork = new DrawingImage(new GeometryDrawing(Brushes.Gray, null,
            new RectangleGeometry(new Rect(0, 0, 16, 16))));

        foreach (var textScale in new[] { 100, 125 })
        {
            preferences.GetType().GetProperty("FontScale")!.SetValue(preferences, textScale);
            typography.Invoke(null, [textScale, app.Resources]);
            foreach (var layout in new[] { "Medium icons", "Large icons", "Extra large icons" })
            {
                var first = (Border)Call(window, "FileTileVisual", Entry(shortName, false), layout, false)!;
                var second = (Border)Call(window, "FileTileVisual", Entry(longName, false), layout, false)!;
                var third = (Border)Call(window, "FileTileVisual", Entry(continuousName, true), layout, false)!;
                foreach (var tile in new[] { first, second, third })
                    ((Image)((Grid)tile.Child).Children[0]).Source = fixtureArtwork;
                var width = 2 * (first.Width + first.Margin.Left + first.Margin.Right) + 1;
                var wrap = new WrapPanel();
                wrap.Children.Add(first);
                wrap.Children.Add(second);
                wrap.Children.Add(third);
                wrap.Measure(new Size(width, double.PositiveInfinity));
                wrap.Arrange(new Rect(0, 0, width, wrap.DesiredSize.Height));
                var a = Measure(first);
                var b = Measure(second);
                var c = Measure(third);
                if (first.Width < 118 || first.ActualHeight != second.ActualHeight || second.ActualHeight != third.ActualHeight ||
                    a.IconY != b.IconY || a.CaptionY != b.CaptionY || a.MetadataY != b.MetadataY ||
                    Math.Abs(c.IconY - a.IconY - first.DesiredSize.Height) > 1 ||
                    first.ActualHeight > a.IconSize + 81 ||
                    b.Caption.ActualWidth < second.Width - 14 || b.Caption.ActualHeight > b.Caption.LineHeight * 2 ||
                    c.Caption.ActualHeight > c.Caption.LineHeight * 2 || b.Caption.TextTrimming != TextTrimming.CharacterEllipsis ||
                    b.Caption.Text != longName || c.Caption.Text != continuousName ||
                    (!SystemParameters.HighContrast && ((Image)((Grid)third.Child).Children[0]).Opacity != .66) ||
                    AutomationProperties.GetName(second) != longName || (second.ToolTip as string)?.StartsWith(longName + Environment.NewLine) != true)
                    throw new InvalidOperationException($"The {layout} grid lost fixed row geometry, two-line names or accessibility at {textScale}% text. " +
                        $"Tile width {first.Width}; heights {first.ActualHeight}, {second.ActualHeight}, {third.ActualHeight}; " +
                        $"icon tops {a.IconY}, {b.IconY}, {c.IconY}; icon height {a.IconSize}; row height {first.DesiredSize.Height}; " +
                        $"caption tops {a.CaptionY}, {b.CaptionY}; metadata tops {a.MetadataY}, {b.MetadataY}; " +
                        $"caption widths and heights {b.Caption.ActualWidth}x{b.Caption.ActualHeight}, {c.Caption.ActualWidth}x{c.Caption.ActualHeight}; " +
                        $"filename and accessibility matches {b.Caption.Text == longName}, {c.Caption.Text == continuousName}, {AutomationProperties.GetName(second) == longName}.");
            }
        }
        Check(true, "Windows icon grids align artwork, names and size rows at 100% and 125% text and expose full filenames");

        (double IconY, double IconSize, double CaptionY, double MetadataY, TextBlock Caption) Measure(Border tile)
        {
            var grid = (Grid)tile.Child;
            var icon = (FrameworkElement)grid.Children[0];
            var name = (TextBlock)grid.Children[1];
            var metadata = (TextBlock)grid.Children[2];
            var wrap = (WrapPanel)VisualTreeHelper.GetParent(tile);
            double Top(FrameworkElement element) => element.TranslatePoint(new Point(0, 0), wrap).Y;
            return (Top(icon), icon.ActualHeight, Top(name), Top(metadata), name);
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml") });
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var window = (Window)Browser.GetConstructors(F).Single(constructor => constructor.GetParameters().Length == 4).Invoke(["file-actions-smoke", true, null, false]);
        if (args is ["--item-appearance"])
        {
            VerifyItemAppearance(window);
            return 0;
        }
        if (args is ["--icon-grid"])
        {
            VerifyWindowsIconGrid(window, application);
            return 0;
        }
        if (args is ["--visibility"])
        {
            VerifyQuickVisibility(window);
            return 0;
        }
        if (args is ["--item-properties"])
        {
            VerifyItemProperties(window);
            return 0;
        }
        if (args is ["--batch-rename", var batchWork, ..])
        {
            try { VerifyBatchRename(window, batchWork, args.Length > 2 ? args[2] : null); }
            finally { window.Close(); application.Shutdown(); }
            return 0;
        }
        if (args is ["--drive-cards"])
        {
            VerifyDriveCards(window, application);
            return 0;
        }
        Call(window, "BuildFrame");
        Call(window, "InitializeViewportWork");
        Call(window, "RenderAll");
        window.Left = -20000;
        window.Top = 0;
        window.Width = 1200;
        window.Height = 800;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;

        var root = Path.Combine(Path.GetTempPath(), "Fylr-actions-smoke-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var destination = Path.Combine(root, "destination");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(source, "one.txt"), "one");
        File.WriteAllText(Path.Combine(source, "two.txt"), "two");
        File.WriteAllText(Path.Combine(source, "three.txt"), "three");
        try
        {
            window.Show();
            Pump(300);
            string Location() => (string)Browser.GetProperty("Location", F)!.GetValue(window)!;
            object Settings() => Browser.GetField("prefs", F)!.GetValue(window)!;
            var listing = (System.Windows.Controls.ScrollViewer)Browser.GetField("scroll", F)!.GetValue(window)!;
            var drawn = (Dictionary<string, System.Windows.Controls.Border>)Browser.GetField("drawnItems", F)!.GetValue(window)!;
            System.Windows.Controls.Button? Disclosure(string id) => ((System.Windows.Controls.Panel)listing.Content).Children
                .OfType<System.Windows.Controls.Button>().FirstOrDefault(control => System.Windows.Automation.AutomationProperties.GetAutomationId(control) == id);
            Check(Location() == "@this-pc" && Disclosure("ThisPcDrives") != null && Disclosure("HomeQuickAccess") == null,
                "This PC opens by default as the separate drives page");
            Check(drawn.Count > 0 && drawn.Keys.All(path => path == Path.GetPathRoot(path)), "This PC lists drive roots only");
            var capacityColor = Browser.GetMethod("DriveCapacityColor", BindingFlags.NonPublic | BindingFlags.Static)!;
            System.Windows.Media.Color CapacityColor(double usage) => (System.Windows.Media.Color)capacityColor.Invoke(null, [usage])!;
            Check(CapacityColor(.5) == CapacityColor(.84) && CapacityColor(.84) != CapacityColor(.85) &&
                CapacityColor(.85) == CapacityColor(.94) && CapacityColor(.94) != CapacityColor(.95),
                "drive capacity colors change at 85 and 95 percent regardless of drive identity");
            Disclosure("ThisPcDrives")!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(drawn.Count == 0 && !(bool)Settings().GetType().GetProperty("ThisPcDrivesExpanded")!.GetValue(Settings())!,
                "collapsing This PC hides drives and persists the disclosure state");
            Call(window, "Navigate", "@home");
            Check(Disclosure("HomeQuickAccess") != null && Disclosure("HomeFavouritesAndShared") != null && Disclosure("ThisPcDrives") == null,
                "Home has Quick access and Favourites & shared sections");
            Check(Settings().GetType().GetProperty("QuickAccessFolders")!.GetValue(Settings()) == null,
                "reading default Quick access folders leaves user preferences untouched");
            Call(window, "ToggleQuickAccessFolder", source);
            Check((bool)Call(window, "IsQuickAccessFolder", source)!, "a pinned directory appears in Quick access");
            Call(window, "ToggleQuickAccessFolder", source);
            Check(!(bool)Call(window, "IsQuickAccessFolder", source)!, "unpinning removes a directory from Quick access");
            Call(window, "OpenFolderInBackgroundTab", destination);
            Check(Location() == "@home", "opening a folder in a background tab preserves the active location");
            Call(window, "DuplicateTab", 1);
            Check(Location() == destination, "duplicating a background tab opens the same folder in its own tab");
            Call(window, "Navigate", "@this-pc");
            Check(drawn.Count == 0, "returning to This PC retains the collapsed drive group");
            Disclosure("ThisPcDrives")!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Call(window, "Navigate", destination);
            Pump(500);
            HashSet<string> Selected() => new((HashSet<string>)Browser.GetField("selection", F)!.GetValue(window)!, StringComparer.OrdinalIgnoreCase);
            var busy = Browser.Assembly.GetType("Fylr.UndoHistory")!.GetProperty("Busy", BindingFlags.NonPublic | BindingFlags.Static)!;
            var operation = (System.Threading.SemaphoreSlim)Browser.GetField("fileActions", F)!.GetValue(window)!;
            bool HistoryReady() => !(bool)busy.GetValue(null)! && operation.CurrentCount != 0;

            var dropEffect = Browser.GetMethod("DropEffect", BindingFlags.NonPublic | BindingFlags.Static)!;
            var linkSource = Path.Combine(source, "three.txt");
            DragDropEffects Effect(DragDropKeyStates modifiers, DragDropEffects allowed) =>
                (DragDropEffects)dropEffect.Invoke(null, [new[] { linkSource }, destination, modifiers, allowed])!;
            const DragDropEffects allEffects = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;
            Check(Effect(DragDropKeyStates.AltKey, allEffects) == DragDropEffects.Link, "Alt drag requests a shortcut");
            Check(Effect(DragDropKeyStates.ControlKey | DragDropKeyStates.ShiftKey, allEffects) == DragDropEffects.Link,
                "Ctrl+Shift drag requests a shortcut");
            Check(Effect(DragDropKeyStates.AltKey, DragDropEffects.Move) == DragDropEffects.None,
                "a link-only gesture cannot move the source");
            Call(window, "CreateLinks", new[] { linkSource }, destination);
            Check(Directory.GetFiles(destination, "*.lnk").Length == 1 && File.ReadAllText(linkSource) == "three",
                "dropping as a shortcut writes a link and preserves the source");
            Check((bool)Call(window, "FitDetailsColumns")!, "Details view sizes columns to displayed content");
            Call(window, "ToggleExplorerPane", true);
            Check((bool)Browser.GetField("showExplorerDetails", F)!.GetValue(window)!, "the right pane switches to file details");
            Call(window, "ToggleExplorerPane", false);
            Check(!(bool)Browser.GetField("showExplorerDetails", F)!.GetValue(window)!, "the preview pane replaces the details pane");
            Call(window, "ToggleExplorerPane", false);
            Check((bool)Call(window, "RevealExplorerLocation", destination)!, "the folder tree reveals the current path");
            var sortFolder = Path.Combine(root, "sorting");
            Directory.CreateDirectory(sortFolder);
            File.WriteAllText(Path.Combine(sortFolder, "File10.txt"), "ten");
            File.WriteAllText(Path.Combine(sortFolder, "File2.txt"), "two");
            Call(window, "Navigate", sortFolder);
            Check(drawn.Keys.Select(Path.GetFileName).SequenceEqual(["File2.txt", "File10.txt"]), "the name column sorts numeric runs in order");
            Action refresh = () => Call(window, "RenderContent", true, true);
            Call(window, "SetSort", "Name", true, refresh);
            Check(drawn.Keys.Select(Path.GetFileName).SequenceEqual(["File10.txt", "File2.txt"]), "descending order reverses the name column");
            Call(window, "SetBrowserView", "Small icons");
            Call(window, "SetGroup", "Size", refresh);
            var settings = Settings();
            var settingsType = settings.GetType();
            var views = settingsType.GetProperty("ExplorerFolderViews")!;
            string CurrentView() => (string)Browser.GetProperty("CurrentView", F)!.GetValue(window)!;
            string CurrentGroup()
            {
                var profile = Browser.GetProperty("CurrentExplorerView", F)!.GetValue(window)!;
                return (string)profile.GetType().GetProperty("Group")!.GetValue(profile)!;
            }
            Call(window, "Navigate", destination);
            Check(CurrentView() == "Details" && CurrentGroup() == "None", "a customized view does not change another folder");
            var serialized = System.Text.Json.JsonSerializer.Serialize(settings, settingsType);
            views.SetValue(settings, views.GetValue(System.Text.Json.JsonSerializer.Deserialize(serialized, settingsType)));
            Call(window, "Navigate", sortFolder + Path.DirectorySeparatorChar);
            Check(CurrentView() == "Small icons" && CurrentGroup() == "Size" &&
                drawn.Keys.Select(Path.GetFileName).SequenceEqual(["File10.txt", "File2.txt"]),
                "folder layout, grouping and sort round trip in preferences and recognize an alternate trailing separator");

            var visibilityFolder = Path.Combine(root, "visibility");
            Directory.CreateDirectory(visibilityFolder);
            foreach (var (name, attributes) in new[] { ("visible.txt", FileAttributes.Normal), ("ordinary.txt", FileAttributes.Hidden),
                         ("protected.txt", FileAttributes.Hidden | FileAttributes.System) })
            {
                var fixture = Path.Combine(visibilityFolder, name);
                File.WriteAllText(fixture, name);
                File.SetAttributes(fixture, attributes);
            }
            Call(window, "Navigate", visibilityFolder);
            Check(drawn.Keys.Select(Path.GetFileName).SequenceEqual(["visible.txt"]), "default listing hides ordinary and protected hidden files");
            settingsType.GetProperty("Hidden")!.SetValue(settings, true);
            refresh();
            Check(drawn.Keys.Select(Path.GetFileName).SequenceEqual(["ordinary.txt", "visible.txt"]), "showing hidden files leaves protected operating system files hidden");
            settingsType.GetProperty("ShowProtectedSystemFiles")!.SetValue(settings, true);
            refresh();
            Check(drawn.Keys.Select(Path.GetFileName).SequenceEqual(["ordinary.txt", "protected.txt", "visible.txt"]), "protected operating system files can be shown independently");
            settingsType.GetProperty("Hidden")!.SetValue(settings, false);
            refresh();
            Check(drawn.Keys.Select(Path.GetFileName).SequenceEqual(["protected.txt", "visible.txt"]), "ordinary hidden files can be hidden while protected ones are visible");
            settingsType.GetProperty("ShowProtectedSystemFiles")!.SetValue(settings, false);
            Check((string)Call(window, "HiddenExtension", "Sample.lnk")! == ".lnk" &&
                (string)Call(window, "HiddenExtension", "Sample.txt")! == "", "shortcut extension honors its Shell registration even when other extensions are shown");
            Call(window, "Navigate", destination);

            // Copy and paste, then the new file is selected for the user.
            Call(window, "Stage", new[] { Path.Combine(source, "one.txt") }, false);
            Call(window, "Paste", destination);
            var copied = Path.Combine(destination, "one.txt");
            Until(() => File.Exists(copied), "the copy did not arrive");
            Until(() => Selected().Contains(copied) && HistoryReady(), "the pasted file was not selected");
            Check(File.Exists(Path.Combine(source, "one.txt")), "copy keeps the original");
            Check(Selected().SetEquals([copied]), "the pasted file is the selection");

            // Undo removes the copy; redo copies it again.
            Call(window, "UndoOrRedo", false);
            Until(() => !File.Exists(copied) && HistoryReady(), "undo did not remove the copy");
            Check(File.Exists(Path.Combine(source, "one.txt")), "undo of a copy leaves the original alone");
            Call(window, "UndoOrRedo", true);
            Until(() => File.Exists(copied) && HistoryReady(), "redo did not copy again");
            Check(true, "redo copies it again");

            // Move and undo.
            var two = Path.Combine(source, "two.txt");
            Call(window, "Stage", new[] { two }, true);
            Call(window, "Paste", destination);
            Until(() => File.Exists(Path.Combine(destination, "two.txt")) && !File.Exists(two) && HistoryReady(), "the move did not finish");
            Check(true, "move relocates the file");
            Call(window, "UndoOrRedo", false);
            Until(() => File.Exists(two) && !File.Exists(Path.Combine(destination, "two.txt")) && HistoryReady(), "undo did not move it back");
            Check(File.ReadAllText(two) == "two", "undo of a move puts the file back in its folder");

            // Delete to the Recycle Bin and restore.
            Call(window, "Remove", new[] { copied }, true, null);
            Until(() => !File.Exists(copied) && HistoryReady(), "the file was not deleted");
            Check(true, "delete moves the file to the Recycle Bin");
            Call(window, "UndoOrRedo", false);
            Until(() => File.Exists(copied) && HistoryReady(), "undo did not restore the deleted file");
            Check(File.ReadAllText(copied) == "one", "undo of a delete restores the file with its contents");

            // Fylr's own copy engine: conflicts, folders, speed and permanent delete.
            var asm = Assembly.Load("Fylr.Desktop");
            var engine = asm.GetType("Fylr.FileTransferEngine", true)!;
            var hostType = asm.GetType("Fylr.TransferHost", true)!;
            var requestType = asm.GetType("Fylr.TransferRequest", true)!;
            var kindType = asm.GetType("Fylr.TransferKind", true)!;
            var answerType = asm.GetType("Fylr.ConflictAnswer", true)!;
            var choiceType = asm.GetType("Fylr.ConflictChoice", true)!;
            object Host(string choice)
            {
                var h = Activator.CreateInstance(hostType)!;
                var answer = Activator.CreateInstance(answerType, Enum.Parse(choiceType, choice), true)!;
                var conflictField = hostType.GetField("Conflict")!;
                var delegateType = conflictField.FieldType;
                var parameter = System.Linq.Expressions.Expression.Parameter(delegateType.GetGenericArguments()[0]);
                var lambda = System.Linq.Expressions.Expression.Lambda(delegateType, System.Linq.Expressions.Expression.Constant(answer), parameter).Compile();
                conflictField.SetValue(h, lambda);
                return h;
            }
            object Run(object h, string kind, string dest, params string[] sources)
            {
                var list = Array.CreateInstance(requestType, sources.Length);
                for (var i = 0; i < sources.Length; i++) list.SetValue(Activator.CreateInstance(requestType, sources[i], null), i);
                return engine.GetMethod("Transfer", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(null, [h, list, dest, Enum.Parse(kindType, kind)])!;
            }
            bool Completed(object outcome) => (bool)outcome.GetType().GetProperty("Completed")!.GetValue(outcome)!;
            var big = Path.Combine(root, "enginesrc");
            Directory.CreateDirectory(Path.Combine(big, "sub", "deep"));
            for (var i = 0; i < 1500; i++) File.WriteAllText(Path.Combine(big, "sub", $"f{i}.txt"), "x" + i);
            File.WriteAllText(Path.Combine(big, "sub", "deep", "same.txt"), "new");
            File.WriteAllBytes(Path.Combine(big, "large.bin"), new byte[60_000_000]);
            var dest = Path.Combine(root, "enginedst");
            Directory.CreateDirectory(Path.Combine(dest, "enginesrc", "sub", "deep"));
            File.WriteAllText(Path.Combine(dest, "enginesrc", "sub", "deep", "same.txt"), "old");
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Check(Completed(Run(Host("Replace"), "Copy", dest, big)), "engine copies a folder tree and finishes");
            Console.WriteLine($"  engine copied 1,500 small files and 60 MB in {timer.ElapsedMilliseconds} ms");
            Check(File.ReadAllText(Path.Combine(dest, "enginesrc", "sub", "deep", "same.txt")) == "new", "Replace overwrites the existing file");
            Check(File.Exists(Path.Combine(dest, "enginesrc", "sub", "f1499.txt")) && new FileInfo(Path.Combine(dest, "enginesrc", "large.bin")).Length == 60_000_000, "every file arrived intact");
            File.WriteAllText(Path.Combine(big, "sub", "deep", "same.txt"), "third");
            Run(Host("KeepBoth"), "Copy", dest, big);
            Check(File.ReadAllText(Path.Combine(dest, "enginesrc", "sub", "deep", "same (2).txt")) == "third" && File.ReadAllText(Path.Combine(dest, "enginesrc", "sub", "deep", "same.txt")) == "new", "Keep both adds a numbered copy");
            File.WriteAllText(Path.Combine(big, "sub", "deep", "same.txt"), "fourth");
            Run(Host("Skip"), "Copy", dest, big);
            Check(File.ReadAllText(Path.Combine(dest, "enginesrc", "sub", "deep", "same.txt")) == "new", "Skip leaves the existing file");
            var moved = Path.Combine(root, "enginemove");
            Directory.CreateDirectory(moved);
            timer.Restart();
            Check(Completed(Run(Host("Replace"), "Move", moved, big)) && !Directory.Exists(big) && File.Exists(Path.Combine(moved, "enginesrc", "large.bin")), "move on one drive relocates the whole folder");
            Console.WriteLine($"  engine moved the folder in {timer.ElapsedMilliseconds} ms");
            var removeMethod = engine.GetMethod("Delete", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            removeMethod.Invoke(null, [Activator.CreateInstance(hostType), new[] { Path.Combine(moved, "enginesrc") }]);
            Check(!Directory.Exists(Path.Combine(moved, "enginesrc")), "permanent delete removes the folder");

            // A slow copy opens Fylr's own progress window, then closes it and selects the result.
            var slowSource = Path.Combine(root, "slow"); Directory.CreateDirectory(slowSource);
            for (var i = 0; i < 4000; i++) File.WriteAllText(Path.Combine(slowSource, "slow" + i + ".txt"), new string((char)97, 2000));
            var slowTarget = Path.Combine(root, "slowdst"); Directory.CreateDirectory(slowTarget);
            Call(window, "Navigate", slowTarget);
            Pump(500);
            Call(window, "Transfer", new[] { slowSource }, slowTarget, false, false, null);
            var seen = false;
            var title = "";
            var until = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < until && !(Directory.Exists(Path.Combine(slowTarget, "slow")) && Directory.GetFiles(Path.Combine(slowTarget, "slow")).Length == 4000 && !seen == false && Application.Current.Windows.OfType<Window>().Count(w => w.Title.StartsWith("Copying")) == 0))
            {
                Pump(100);
                var progress = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Title.StartsWith("Copying"));
                if (progress != null) { seen = true; title = progress.Title; }
            }
            Check(seen, "the progress window opened for a slow copy (" + title + ")");
            Check(Application.Current.Windows.OfType<Window>().All(w => !w.Title.StartsWith("Copying")), "the progress window closed afterwards");

            // Inline rename: the name under the file becomes a box; Enter saves with no dialog.
            var renameRoot = Path.Combine(root, "renaming"); Directory.CreateDirectory(renameRoot);
            var longName = Path.Combine(renameRoot, "a_really_long_file_name_that_must_stay_fully_visible_in_every_view.txt");
            File.WriteAllText(longName, "r");
            Call(window, "Navigate", renameRoot);
            Pump(1500);
            Call(window, "Rename", longName, null);
            Pump(300);
            System.Windows.Controls.TextBox? editor = null;
            static IEnumerable<DependencyObject> Walk(DependencyObject o) { yield return o; for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i++) foreach (var c in Walk(System.Windows.Media.VisualTreeHelper.GetChild(o, i))) yield return c; }
            editor = Walk(window).OfType<System.Windows.Controls.TextBox>().FirstOrDefault(t => System.Windows.Automation.AutomationProperties.GetName(t) == "New name");
            Check(editor != null, "rename opens an editable name in place");
            editor!.Text = "short.txt";
            editor.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor)!, 0, System.Windows.Input.Key.Enter) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
            Until(() => File.Exists(Path.Combine(renameRoot, "short.txt")), "Enter did not save the new name");
            Check(!File.Exists(longName), "the old name is gone after the in-place rename");

            // Batch rename: the naming engine, then a swap (a to b, b to a) in two steps and its undo.
            {
                var nested = Browser.GetNestedTypes(BindingFlags.NonPublic);
                var ruleType = nested.Single(type => type.Name == "RenameRule");
                var ruleKindType = nested.Single(type => type.Name == "RuleKind");
                var itemType = nested.Single(type => type.Name == "BatchItem");
                object Rule(string kind, Action<object> set) { var rule = Activator.CreateInstance(ruleType)!; ruleType.GetField("Kind")!.SetValue(rule, Enum.Parse(ruleKindType, kind)); set(rule); return rule; }
                void Set(object rule, string field, object value) => ruleType.GetField(field)!.SetValue(rule, value);
                var itemList = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(itemType))!;
                foreach (var (stem, ext) in new[] { ("IMG 001", ".JPG"), ("holiday  photo", ".jpg"), ("Report (final) v2", ".docx") })
                    itemList.Add(Activator.CreateInstance(itemType, @"C:\x\" + stem + ext, @"C:\x", stem, ext, false, new DateTime(2026, 3, 9), new DateTime(2026, 1, 2), 10L)!);
                var ruleList = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(ruleType))!;
                ruleList.Add(Rule("Remove", rule => { Set(rule, "Mode", 5); }));
                ruleList.Add(Rule("Clean", rule => { Set(rule, "F1", true); Set(rule, "Mode", 1); }));
                ruleList.Add(Rule("Case", rule => { Set(rule, "Mode", 0); Set(rule, "F1", true); }));
                ruleList.Add(Rule("Date", rule => { Set(rule, "A", "yyyyMMdd"); Set(rule, "B", "_"); Set(rule, "I1", 1); }));
                var names = (string[])Browser.GetMethod("BatchNames", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [itemList, ruleList, false, 0])!;
                Check(names[0] == "img_001_20260309.jpg" && names[1] == "holiday_photo_20260309.jpg" && names[2] == "report_v2_20260309.docx", "batch rules combine: remove brackets, clean spaces, lower case, add date (" + string.Join(" | ", names) + ")");
                var template = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(ruleType))!;
                template.Add(Rule("Template", rule => { Set(rule, "A", "Trip {n:3} {name}"); Set(rule, "I1", 7); Set(rule, "I2", 5); Set(rule, "I3", 1); }));
                var numbered = (string[])Browser.GetMethod("BatchNames", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [itemList, template, false, 0])!;
                Check(numbered[0] == "Trip 007 IMG 001.JPG" && numbered[2] == "Trip 017 Report (final) v2.docx", "a name template numbers the items from 7 in steps of 5");

                var swap = Path.Combine(root, "swap"); Directory.CreateDirectory(swap);
                var x = Path.Combine(swap, "x.txt"); var y = Path.Combine(swap, "y.txt"); var z = Path.Combine(swap, "z.txt");
                File.WriteAllText(x, "was x"); File.WriteAllText(y, "was y"); File.WriteAllText(z, "was z");
                var plan = new List<(string From, string Parent, string To)> { (x, swap, y), (y, swap, x), (z, swap, Path.Combine(swap, "z2.txt")) };
                Call(window, "ApplyBatchRename", plan);
                Until(() => File.Exists(Path.Combine(swap, "z2.txt")), "batch rename did not finish");
                Check(File.ReadAllText(x) == "was y" && File.ReadAllText(y) == "was x" && File.Exists(Path.Combine(swap, "z2.txt")) && !File.Exists(z), "batch rename swaps two names and renames a third without losing anything");
                Call(window, "UndoOrRedo", false);
                Until(() => File.Exists(z), "undo did not restore the batch rename");
                Check(File.ReadAllText(x) == "was x" && File.ReadAllText(y) == "was y" && !File.Exists(Path.Combine(swap, "z2.txt")), "one undo restores every name from the batch");
                Call(window, "OpenBatchRename", (object)new[] { x, y, z });
                Pump(600);
                var batchWindow = Application.Current.Windows.OfType<Window>().FirstOrDefault(candidate => candidate.Title.StartsWith("Batch rename"));
                Check(batchWindow != null, "the batch rename window opens");
                if (Environment.GetEnvironmentVariable("FYLR_BATCH_SHOT") is { Length: > 0 } shot)
                {
                    batchWindow!.Left = 0; batchWindow.Top = 0; batchWindow.UpdateLayout(); Pump(300);
                    var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)batchWindow.ActualWidth, (int)batchWindow.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bitmap.Render(batchWindow);
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                    using var stream = File.Create(shot);
                    encoder.Save(stream);
                }
                batchWindow!.Close();
            }

            // Nothing left to undo past the start of this test's own history is fine; the history is bounded.
            Console.WriteLine("PASS: file action checks completed.");
            return 0;
        }
        finally
        {
            window.Close();
            try { Directory.Delete(root, true); } catch (IOException) { }
            application.Shutdown();
        }
    }
}
