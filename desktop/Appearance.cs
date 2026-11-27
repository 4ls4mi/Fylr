using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace Fylr;

sealed partial class FylrWindow
{
    StackPanel SettingsPage()
    {
        var page = PageBody();
        var startup = new StackPanel();
        var startWithWindows = Toggle("Start Fylr when I sign in to Windows", StartsWithWindows(), SetWindowsStartup);
        startWithWindows.Click += (_, _) => startWithWindows.IsChecked = StartsWithWindows();
        startup.Children.Add(startWithWindows);
        startup.Children.Add(Toggle("Start minimized in the system tray", prefs.StartInTray, value => prefs.StartInTray = value));
        page.Children.Add(SettingCard("Startup", "", startup));

        var folderLauncher = Path.Combine(InstallBin, "Fylr.exe");
        var folderDefault = new CheckBox
        {
            Content = "Open folders and drives in Fylr by default",
            IsEnabled = InstalledForUpdates && !visualTest,
            Padding = new Thickness(5, 0, 0, 0)
        };
        folderDefault.IsChecked = folderDefault.IsEnabled && ReadsFylrFolderDefault(folderLauncher);
        folderDefault.Click += (_, _) =>
        {
            if (!folderDefault.IsEnabled) return;
            try { FolderAssociation.SetEnabled(folderLauncher, folderDefault.IsChecked == true); }
            catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException)
            { Notify("Windows could not change the default folder opener. " + error.Message); }
            folderDefault.IsChecked = ReadsFylrFolderDefault(folderLauncher);
        };
        page.Children.Add(SettingCard("Default file manager",
            folderDefault.IsEnabled
                ? "For your Windows account, Fylr opens folders and drives launched with the default action. Win+E still opens File Explorer."
                : "Install Fylr to use it as your default folder opener.", folderDefault));

        var materials = new WrapPanel();
        foreach (var material in Materials)
        {
            var active = material == prefs.Material;
            var button = ButtonFor(Inline(active ? "\uE73E" : "\uE7F8", material, active ? Violet : Ink), () =>
            {
                prefs.Material = material;
                Save();
                ApplyBackground();
                ApplyMaterial();
                RenderContent();
            });
            button.Margin = new Thickness(0, 0, 7, 7);
            button.Background = active ? BrushOf("#41305F") : CardSurface;
            button.BorderBrush = active ? BrushOf("#8F70BA") : Edge;
            button.Padding = Box(12, 7);
            materials.Children.Add(button);
        }
        page.Children.Add(SettingCard("Window material", "Choose a Windows backdrop or a solid surface. Windows may reduce effects based on your system settings.", materials));
        var backgroundRow = new WrapPanel();
        backgroundRow.Children.Add(Capsule("\uEB9F", "Choose image or video", ChooseBackground));
        if (prefs.Background.Length > 0)
        {
            backgroundRow.Children.Add(Capsule("\uE711", "Clear background", () =>
            {
                prefs.Background = "";
                Save();
                ApplyBackground();
                ApplyMaterial();
                RenderContent();
            }));
        }
        page.Children.Add(SettingCard("Background", prefs.Background.Length > 0 ? Path.GetFileName(prefs.Background) : "Choose one image or looping video for every page.", backgroundRow));
        var fontRow = new WrapPanel();
        fontRow.Children.Add(Capsule("\uE8D2", "Import TTF font", ChooseFont));
        if (prefs.Font.Length > 0) fontRow.Children.Add(Capsule("\uE711", "Restore Windows font", () => { prefs.Font = ""; Save(); ApplyFont(); RenderContent(); }));
        page.Children.Add(SettingCard("App font", prefs.Font.Length > 0 ? FontFamily.Source.Split('#').Last() : "Segoe UI", fontRow));

        var switches = new StackPanel();
        switches.Children.Add(Toggle("Group files by type", prefs.Group, value => prefs.Group = value));
        switches.Children.Add(Toggle("Show hidden items", prefs.Hidden, value => prefs.Hidden = value));
        switches.Children.Add(Toggle("Show the selected item’s preview", prefs.Preview, value => prefs.Preview = value));
        switches.Children.Add(Toggle("Expand user directories on Home", prefs.Directories, value => prefs.Directories = value));
        switches.Children.Add(Toggle("Give file cards more space", prefs.WiderItems, value => prefs.WiderItems = value));
        page.Children.Add(SettingCard("File display", "", switches));

        var tabSettings = new StackPanel();
        tabSettings.Children.Add(Toggle("Reopen my tabs at startup", prefs.RestoreTabs, value => prefs.RestoreTabs = value));
        tabSettings.Children.Add(Toggle("Bold the active tab title", prefs.BoldActiveTab, value => { prefs.BoldActiveTab = value; RenderTabs(); }));
        var lastTab = Capsule("\uE8CB", "When closing the last tab · " + prefs.LastTab, () => { });
        lastTab.HorizontalAlignment = HorizontalAlignment.Left;
        SetDropdown(lastTab, new[] { "Go to Home", "Create a new Home tab", "Close window" }.Select(choice => CheckedMenu(choice, prefs.LastTab == choice, () =>
        {
            prefs.LastTab = choice;
            Save();
            RenderContent();
        })));
        tabSettings.Children.Add(lastTab);
        page.Children.Add(SettingCard("Tabs and workspaces", "", tabSettings));

        var searchSettings = new StackPanel();
        searchSettings.Children.Add(Toggle("Include files", prefs.SearchFiles, value => prefs.SearchFiles = value));
        searchSettings.Children.Add(Toggle("Include folders", prefs.SearchFolders, value => prefs.SearchFolders = value));
        searchSettings.Children.Add(Toggle("Exact names only", prefs.SearchExact, value => prefs.SearchExact = value));
        searchSettings.Children.Add(Toggle("Allow small typos", prefs.SearchTypos, value => prefs.SearchTypos = value));
        searchSettings.Children.Add(Toggle("Refresh the index every hour", prefs.SearchAutoRefresh, value => prefs.SearchAutoRefresh = value));
        var searchButtons = new WrapPanel();
        var exclusions = Capsule("\uE721", "Edit excluded paths", () =>
        {
            var value = Prompt("Exclude paths from search", "Enter patterns separated by a semicolon. Example: *\\Temp\\*", string.Join("; ", prefs.SearchExclusions));
            if (value == null) return;
            prefs.SearchExclusions = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            Save();
            RenderContent();
        });
        searchButtons.Children.Add(exclusions);
        searchButtons.Children.Add(Capsule("\uE72C", "Rescan drives", () => { ScheduleIndexRefresh(); Notify("The drive index will refresh shortly."); }));
        searchButtons.Children.Add(Capsule("\uE8CB", $"Result limit · {prefs.SearchLimit:N0}", () =>
        {
            var result = Prompt("Search result limit", "Choose a whole number from 25 to 5,000.", prefs.SearchLimit.ToString());
            if (result == null) return;
            if (!int.TryParse(result, out var limit) || limit < 25 || limit > 5000) { Notify("Enter a number from 25 to 5,000."); return; }
            prefs.SearchLimit = limit;
            Save();
            RenderContent();
        }));
        searchSettings.Children.Add(searchButtons);
        page.Children.Add(SettingCard("Global search", prefs.SearchExclusions.Count == 0 ? "Search indexed files and folders." : $"{prefs.SearchExclusions.Count} excluded path pattern(s).", searchSettings));

        var extensions = new WrapPanel();
        foreach (var label in new[] { "Archive tools", "Quick view", "Print", "LAN sharing", "Favourites", "Tags", "Windows shell actions" })
        {
            var feature = Pill(Inline("\uE73E", label, Violet, 12), CardSurface, 7, Box(8, 5));
            feature.Margin = new Thickness(0, 0, 7, 6);
            extensions.Children.Add(feature);
        }
        page.Children.Add(SettingCard("Included extensions", "Available in your file context menu.", extensions));
        return page;
    }

    Border SettingCard(string title, string subtitle, FrameworkElement control)
    {
        var group = new StackPanel();
        group.Children.Add(Text(title, 17, Ink, FontWeights.SemiBold));
        if (subtitle.Length > 0)
        {
            var note = Text(subtitle, 12, Muted);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 5, 0, 0);
            group.Children.Add(note);
        }
        control.Margin = new Thickness(0, 12, 0, 0);
        group.Children.Add(control);
        var card = Pill(group, Surface, 12, new Thickness(16), Edge);
        card.Margin = new Thickness(0, 0, 0, 11);
        return card;
    }

    static bool ReadsFylrFolderDefault(string launcher)
    {
        try { return FolderAssociation.IsEnabled(launcher); }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    CheckBox Toggle(string label, bool on, Action<bool> change)
    {
        var control = new CheckBox { Content = label, IsChecked = on, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(5, 0, 0, 0) };
        control.Click += (_, _) => { change(control.IsChecked == true); Save(); };
        return control;
    }

    void ChooseBackground()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a Fylr background",
            Filter = "Images and videos|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.mp4;*.wmv;*.avi;*.mov;*.m4v;*.mpg;*.mkv;*.webm|All files|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;
        var path = dialog.FileName;
        if (!IsVideo(path) && (!IsImage(path) || Bitmap(path, 180) == null))
        {
            Notify("Fylr could not read that image or video.");
            return;
        }
        prefs.Background = path;
        Save();
        ApplyBackground();
        ApplyMaterial();
        RenderAll();
    }

    void ChooseFont()
    {
        var dialog = new OpenFileDialog { Title = "Import a TrueType font", Filter = "TrueType fonts (*.ttf)|*.ttf" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var typeface = new GlyphTypeface(new Uri(dialog.FileName));
            var family = typeface.FamilyNames.Values.FirstOrDefault() ?? throw new FormatException();
            prefs.Font = ImportAsset(dialog.FileName, "fonts") + "|" + family;
            Save();
            ApplyFont();
            RenderAll();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            Notify("Fylr could not import that TrueType font.");
        }
    }

    static string ImportAsset(string source, string category)
    {
        var dir = Path.Combine(DataDirectory, category);
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, Guid.NewGuid().ToString("N") + Path.GetExtension(source));
        File.Copy(source, target);
        return target;
    }

    void ApplyFont()
    {
        var parts = prefs.Font.Split('|', 2);
        if (parts.Length == 2 && File.Exists(parts[0]))
        {
            var parent = Path.GetDirectoryName(parts[0])! + Path.DirectorySeparatorChar;
            FontFamily = new FontFamily(new Uri(parent), "./#" + parts[1]);
        }
        else FontFamily = RegularFont;
    }

    void ApplyBackground()
    {
        ApplySurfaceTheme();
        video?.Close();
        video = null;
        background.Children.Clear();
        if (prefs.Background.Length > 0 && File.Exists(prefs.Background))
        {
            background.Background = BrushOf("#161428");
            if (IsVideo(prefs.Background))
            {
                video = new MediaElement { Source = new Uri(prefs.Background), Stretch = Stretch.UniformToFill, IsMuted = true, LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close };
                video.MediaEnded += (_, _) => { if (video != null) { video.Position = TimeSpan.Zero; video.Play(); } };
                video.MediaFailed += (_, args) => Notify("Windows could not play this background video: " + args.ErrorException.Message);
                background.Children.Add(video);
                video.Play();
            }
            else if (Bitmap(prefs.Background, 2400) is { } image)
            {
                background.Children.Add(new Image { Source = image, Stretch = Stretch.UniformToFill });
            }
            background.Children.Add(new Border { Background = BrushOf("#68151128") });
            return;
        }
        if (!CanBlend)
        {
            var gradient = new LinearGradientBrush { StartPoint = new Point(.12, 0), EndPoint = new Point(1, .94) };
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(31, 27, 48), 0));
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(24, 22, 41), .6));
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(24, 28, 48), 1));
            background.Background = gradient;
            return;
        }
        background.Background = BrushOf(prefs.Material.EndsWith(" light", StringComparison.Ordinal) ? "#7753496C" :
            prefs.Material == "Glass" ? "#59191530" : IsAcrylic ? "#6517132D" : "#701B172D");
    }

    void ApplyMaterial()
    {
        var source = PresentationSource.FromVisual(this) as HwndSource;
        if (source == null) return;
        var value = !CanBlend || prefs.Background.Length > 0 ? "Solid" : prefs.Material;
        var chrome = WindowChrome.GetWindowChrome(this);
        chrome.GlassFrameThickness = value == "Solid" ? new Thickness(0) : new Thickness(-1);
        if (source.CompositionTarget != null) source.CompositionTarget.BackgroundColor = value == "Solid" ? Color.FromRgb(25, 23, 42) : Colors.Transparent;
        Native.SetBackdrop(source.Handle, value);
    }

    void ChangeIcon(string path, bool forExtension = false)
    {
        var dialog = new OpenFileDialog { Filter = "Icons and images|*.ico;*.png;*.jpg;*.jpeg;*.bmp;*.webp", Title = forExtension ? "Choose an icon for this file type" : "Choose a custom icon" };
        if (dialog.ShowDialog(this) != true) return;
        if (Bitmap(dialog.FileName, 128) == null) { Notify("Fylr could not read that icon."); return; }
        try
        {
            var key = forExtension ? "ext:" + Path.GetExtension(path).ToLowerInvariant() : path;
            prefs.Icons[key] = ImportAsset(dialog.FileName, "icons");
            Save();
            RenderAll();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Notify(error.Message); }
    }
}
