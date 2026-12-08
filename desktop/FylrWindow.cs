using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Fylr;

sealed class Preferences
{
    public Dictionary<string, string> Layouts { get; set; } = new();
    public Dictionary<string, string> Icons { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Tags { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Workspaces { get; set; } = new();
    public List<string> Favorites { get; set; } = new();
    public List<string> Recent { get; set; } = new();
    public List<string> PathHistory { get; set; } = new();
    string sidebarPreset = InterfaceLightingPresets.Aurora;
    public string SidebarPreset
    {
        get => sidebarPreset;
        set => sidebarPreset = InterfaceLightingPresets.Find(value).Id;
    }
    string buttonPreset = InterfaceLightingPresets.Aurora;
    public string ButtonPreset
    {
        get => buttonPreset;
        set => buttonPreset = InterfaceLightingPresets.Find(value).Id;
    }
    string textPreset = InterfaceLightingPresets.Aurora;
    public string TextPreset
    {
        get => textPreset;
        set => textPreset = InterfaceLightingPresets.Find(value).Id;
    }
    string wholeAppPreset = WholeAppPresets.Aurora;
    public string WholeAppPreset
    {
        get => wholeAppPreset;
        set => wholeAppPreset = WholeAppPresets.Normalize(value);
    }
    public string SidebarIconColor { get; set; } = "";
    public string SidebarTextColor { get; set; } = "";
    public string SidebarHoverColor { get; set; } = "";
    public string SidebarSelectedColor { get; set; } = "";
    public bool SidebarGlow { get; set; }
    public string ButtonHoverColor { get; set; } = "";
    public string ButtonPressedColor { get; set; } = "";
    public bool ButtonGlow { get; set; }
    public string ButtonShape { get; set; } = "Rounded";
    public string TextHighlightColor { get; set; } = "";
    public bool TextShadow { get; set; }
    string tileStyle = TileStyles.MintGlass;
    [JsonConverter(typeof(TileStyles.PreferenceConverter))]
    public string TileStyle
    {
        get => tileStyle;
        set => tileStyle = TileStyles.Normalize(value);
    }
    string partitionStyle = PartitionStyles.Lightpipe;
    [JsonConverter(typeof(PartitionStyles.PreferenceConverter))]
    public string PartitionStyle
    {
        get => partitionStyle;
        set => partitionStyle = PartitionStyles.Normalize(value);
    }
    public string Material { get; set; } = "Graphite";
    public string AccentColor { get; set; } = "#70D1C1";
    public int AppearanceDesignVersion { get; set; } = 1;
    public bool VividHighlights { get; set; } = true;
    public bool AnimatedHighlights { get; set; } = true;
    public string NavigationPanelMode { get; set; } = "Full";
    public string NetworkAdapterFilter { get; set; } = "All connections";
    public string MediaPlayerId { get; set; } = "windows-media-player";
    public List<MediaPlayerChoice> CustomMediaPlayers { get; set; } = new();
    public bool ThumbnailSoundEnabled { get; set; }
    public bool UseBuiltInViewers { get; set; } = true;
    public bool InterfaceSounds { get; set; } = true;
    public string FeedbackSoundSet { get; set; } = "Soft";
    public double FeedbackVolume { get; set; } = 65;
    public Dictionary<string, FeedbackSoundSetting> FeedbackSounds { get; set; } = new();
    public Dictionary<string, string> PickerViews { get; set; } = new();
    public Dictionary<string, PickerWindowState> PickerWindows { get; set; } = new();
    public SplitPaneState? SplitWorkspace { get; set; }
    public string ControlPanelView { get; set; } = "Category";
    public string Background { get; set; } = "";
    public string BackgroundFit { get; set; } = "Cover";
    public int BackgroundOpacity { get; set; } = 100;
    public int BackgroundDim { get; set; } = 41;
    public int BackgroundBlur { get; set; }
    public string BackgroundFill { get; set; } = "";
    public bool PauseInactiveMedia { get; set; }
    public string HomeBanner { get; set; } = "";
    public bool ShowHomeBanner { get; set; } = true;
    public int HomeBannerHeight { get; set; } = 164;
    public string HomeBannerFit { get; set; } = "Cover";
    public string Font { get; set; } = FylrWindow.DefaultAppFont;
    public int FontScale { get; set; } = 100;
    public string FontColor { get; set; } = "";
    public string Sort { get; set; } = "Name";
    public bool? SortDescending { get; set; }
    public string LastTab { get; set; } = "Close window";
    public bool BoldActiveTab { get; set; } = true;
    public bool RestoreTabs { get; set; } = true;
    public bool StartHidden { get; set; } = true;
    public bool StartInTray { get; set; }
    public bool? WindowsReplacementEnabled { get; set; }
    // Read old preferences until the user first chooses how the combined switch should work.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? UseFylrForOpenDialogs { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ReplaceWindowsFileDialogs { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OpenDesktopRecycleBinInFylr { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OpenNetworkConnectionsInFylr { get; set; }
    public string TaskManagerTab { get; set; } = "Processes";
    public string TaskManagerSpeed { get; set; } = "Normal";
    public bool PreferArgusTaskManager { get; set; } = TaskManagerProvider.DefaultPreferArgus;
    public string ArgusExecutable { get; set; } = "";
    public bool TaskManagerTopmost { get; set; }
    public bool TaskManagerVirtualAdapters { get; set; }
    public bool TaskManagerFullAccount { get; set; }
    public bool AutomaticUpdates { get; set; }
    public UpdateNotificationMode UpdateNotifications { get; set; }
    public string LastNotifiedUpdate { get; set; } = "";
    public string LastUpdateAttempt { get; set; } = "";
    public bool WiderItems { get; set; }
    public double SidebarWidth { get; set; } = 192;
    public WindowLayoutSnapshot? LastWindowLayout { get; set; }
    public List<WindowLayoutSnapshot> WindowLayouts { get; set; } = [];
    public List<string> PreviousTabs { get; set; } = new();
    public int PreviousActiveTab { get; set; }
    public List<string> SearchExclusions { get; set; } = new();
    public bool SearchFiles { get; set; } = true;
    public bool SearchFolders { get; set; } = true;
    public bool SearchExact { get; set; }
    public bool SearchTypos { get; set; } = true;
    public bool SearchAutoRefresh { get; set; } = true;
    public int SearchLimit { get; set; } = 600;
    public bool Group { get; set; }
    public bool Hidden { get; set; }
    public bool ShowFileNameExtensions { get; set; } = true;
    public bool ShowItemCheckBoxes { get; set; }
    public bool Directories { get; set; }
    // The old Preview setting was enabled automatically. The persistent pane is opt-in.
    [JsonPropertyName("ShowPreviewPane")]
    public bool Preview { get; set; }
    public int? TooltipDelayMilliseconds { get; set; }
    public bool WindowsFolderIcons { get; set; }
    public bool WindowsFileIcons { get; set; }
    public bool UseWindowsAppearance { get; set; }
    public bool AutoPreviewImages { get; set; } = true;
    public bool AutoPreviewVideos { get; set; } = true;
    public bool AutoPreviewAudio { get; set; } = true;
    public bool AutoPreviewPdfs { get; set; } = true;
    public bool AutoPreviewText { get; set; } = true;
    public bool AutoPreviewLists { get; set; } = true;
    public int LargePreviewLimitMb { get; set; } = 25;
    public bool FullResolutionPreviews { get; set; }
    public bool MuteVideoPreviews { get; set; } = true;
    public bool AutoplayVideoPreviews { get; set; }
}

sealed class BrowserTab(string location)
{
    public string Location = location;
    public string SearchFrom = location;
    public string Query = "";
    public BrowserScrollState Scroll = new();
    public BrowserScrollState? SearchOriginScroll;
    public Stack<BrowserHistoryEntry> Back { get; } = new();
    public Stack<BrowserHistoryEntry> Forward { get; } = new();
}

sealed partial class FylrWindow : Window
{
    const string Home = "@home", Favorites = "@favorites", Recent = "@recent", Tags = "@tags", Network = "@network", Settings = "@settings", Search = "@search";
    static readonly string[] Views = ["Extra large icons", "Large icons", "Medium icons", "Small icons", "List", "Details", "Tiles", "Content"];
    static readonly string[] Materials = ["Carbon Satin", "Midnight Glass", "Ocean Glass", "Copper Glass", "Graphite", "Solid", "Translucent", "Mica", "Mica light", "Mica dark", "Mica Alt", "Mica Alt light", "Mica Alt dark", "Acrylic", "Acrylic light", "Acrylic dark", "Frosted", "Blur", "Glass"];
    static readonly string[] Accents = ["#B594FB", "#75D7CE", "#F6B382", "#83ABFF", "#F196BB"];
    // FYLR_DATA_DIR runs a separate copy with its own settings and instance (used for testing); normal launches never set it.
    static readonly string DataDirectory = Environment.GetEnvironmentVariable("FYLR_DATA_DIR") is { Length: > 0 } dataOverride && Path.IsPathFullyQualified(dataOverride)
        ? dataOverride : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fylr");
    static readonly string SettingsFile = Path.Combine(DataDirectory, "preferences.json");
    static readonly Brush Ink = ThemeColors.TextBrush("#F0EFF8"), Muted = ThemeColors.TextBrush("#A6A3BE"), Faint = ThemeColors.TextBrush("#8C89A5"),
        Edge = ThemeBrush("#2E2B45"), Violet = ThemeBrush(ThemeColors.DefaultAccent), Hover = ThemeBrush("#32284F"), Clear = Brushes.Transparent;
    static readonly FontFamily IconFont = new("Segoe MDL2 Assets");
    static readonly FontFamily RegularFont = new("Segoe UI");
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    readonly Preferences prefs;
    readonly List<BrowserTab> tabs = [new(Home)];
    readonly List<DriveInfo> drives = [];
    readonly HashSet<string> selection = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Border> drawnItems = new(StringComparer.OrdinalIgnoreCase);
    readonly Grid root = new();
    readonly Grid background = new();
    readonly Grid workspace = new();
    readonly Grid main = new();
    readonly DockPanel chrome = new();
    readonly StackPanel tabsBar = new() { Orientation = Orientation.Horizontal };
    DockPanel? tabHost;
    Button? currentTabButton;
    Image? titleBarIcon;
    readonly StackPanel sidebar = new();
    readonly Dictionary<string, Action<bool>> sidebarSelection = new(StringComparer.OrdinalIgnoreCase);
    string? activeSidebarLink;
    readonly StackPanel header = new();
    readonly StackPanel fileCommands = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly TextBox search = new();
    readonly TextBox address = new();
    readonly DockPanel folderCapacity = new()
    {
        Visibility = Visibility.Collapsed, Background = Brushes.Transparent, Margin = Box(8, 0),
        VerticalAlignment = VerticalAlignment.Center, MinHeight = 30
    };
    readonly TextBlock folderCapacityDetail = Text("", 11, Muted);
    double addressBarWidth;
    readonly ImageSource browserIcon;
    Button? copyAddressButton;
    Button? pasteAddressButton;
    readonly TextBlock status = new();
    readonly ContentControl preview = new();
    readonly DispatcherTimer queryTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(320) };
    MediaElement? video;
    Border? previewBorder;
    Button? previewPaneButton;
    CheckBox? previewPaneSetting;
    FileSystemWatcher? watcher;
    string? firstSelection;
    Point dragStart;
    string? dragItem;
    bool visualTest;
    bool fileChangePending;
    int currentTab;
    string defaultStatus = "";
    string Location => tabs[currentTab].Location;
    Brush Surface => SurfaceBrush("#1B192D", "#29131128");
    Brush CardSurface => SurfaceBrush("#242139", "#262B2443");

    [STAThread]
    public static int Main(string[] args)
    {
        // Never run from the install folder. A process's working directory keeps that folder in use, which stops
        // Windows from renaming it during an update, and every program Fylr starts would inherit it.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        var resumeUpdate = args is ["--resume-update", "--show" or "--tray" or "--hidden"];
        if (resumeUpdate) args = args[1..];
        // The elevated helper that holds the WinDivert driver for per-app download limits.
        if (args.Length >= 3 && args[0] == "--download-limiter") return LimiterHost.Run(args);
        if (args.Length != 0 && args[0] == "--restore-hidden-open-dialog")
            return HiddenOpenDialog.RunRestoreGuard(args);
        if (args.Length != 0 && args[0] == "--open-associated")
        {
            if (args is not [_, var path] || !Path.IsPathFullyQualified(path) || !File.Exists(path)) return 2;
            if (IsZip(path)) args = ["--open-zip", path];
            else if (IsWindowsLibrary(path)) args = ["--show", WindowsLocationPrefix + Path.GetFullPath(path)];
            else return 2;
        }
        // Windows supplies its own Task Manager command line after --taskmgr. The companion takes no arguments.
        if (args.Length != 0 && args[0] is "--taskmgr" or DesktopTaskManagerArgument)
        {
            if (args[0] == "--taskmgr" && TryOpenTaskManagerFromDesktop()) return 0;
            var (preferArgus, executable) = TaskManagerProvider.ReadSelection(SettingsFile);
            if (preferArgus && TaskManagerProvider.TryOpenArgus(executable)) return 0;
            args = ["--show", AppletLocation(FylrTaskManager)];
        }
        else if (args is ["--fylr-taskmgr"]) args = ["--show", AppletLocation(FylrTaskManager)];
        if (args is ["--shell-folder", var shellFolder])
        {
            var folder = ResolveShellFolder(shellFolder, out var nativeFolder);
            if (folder == null && nativeFolder == null) return 2;
            var applet = nativeFolder != null ? ControlPanelAppletFromShell(nativeFolder) : null;
            args = ["--show", applet != null ? AppletLocation(applet.Canonical) : folder ?? WindowsLocationPrefix + nativeFolder];
        }
        // "/select,<path>" is how File Explorer is asked to open a folder with one item selected; "--select <path>" is the same.
        string? selectItem = null;
        var selectArg = Array.FindIndex(args, arg => arg == "--select" || arg.StartsWith("/select,", StringComparison.OrdinalIgnoreCase));
        if (selectArg >= 0)
        {
            var value = args[selectArg] == "--select" ? (selectArg + 1 < args.Length ? args[selectArg + 1] : "") : args[selectArg][8..];
            if (value.Trim().Length == 0 && selectArg + 1 < args.Length) value = args[selectArg + 1];
            value = value.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(value) || !(File.Exists(value) || Directory.Exists(value))) return 2;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
            var parent = Path.GetDirectoryName(full);
            // Drop the select tokens but keep every other option, such as --screenshot.
            var used = args[selectArg] != "--select" && args[selectArg].Length > 8 && args[selectArg][8..].Trim().Length > 0 ? 1 : 2;
            var rest = args.Where((_, index) => index < selectArg || index >= selectArg + used).ToList();
            var shot = rest.IndexOf("--screenshot");
            var folder = parent ?? full;
            if (shot >= 0 && shot + 1 < rest.Count) rest.Insert(shot + 2, folder);
            else { rest.Add("--show"); rest.Add(folder); }
            if (parent != null) selectItem = full;
            args = [.. rest];
        }
        string? archive = null;
        if (args.Length != 0 && args[0] == "--open-zip")
        {
            if (args is not [_, var file] || !Path.IsPathFullyQualified(file) || !IsZip(file) || !File.Exists(file)) return 2;
            archive = Path.GetFullPath(file);
        }
        var screenshot = Array.IndexOf(args, "--screenshot");
        string? output = screenshot >= 0 && screenshot + 1 < args.Length ? args[screenshot + 1] : null;
        var savePicker = args.Length != 0 && args[0] == "--pick-save-path";
        var requestedLocation = archive != null ? Path.GetDirectoryName(archive) :
            output == null ? args.FirstOrDefault(arg => arg is not ("--show" or "--tray" or "--hidden" or "--startup")) : args.Skip(screenshot + 2).FirstOrDefault();
        var location = requestedLocation == "--this-pc" || WindowsLocationPath(requestedLocation) != null ||
            (output != null && requestedLocation == Settings) ? requestedLocation :
            Directory.Exists(requestedLocation) ? Path.GetFullPath(requestedLocation) : null;
        var withoutWindow = requestedLocation == null && !args.Contains("--show");
        var hidden = withoutWindow && args.Contains("--hidden");
        var startup = withoutWindow && args.Contains("--startup");
        var activation = new BrowserActivation(location, archive, hidden || startup || (withoutWindow && args.Contains("--tray")))
        {
            Hidden = hidden,
            Startup = startup,
            Select = selectItem
        };
        using var instance = output == null && !savePicker ? new BrowserInstance(DataDirectory) : null;
        if (instance?.Redirect(activation) is int exitCode) return exitCode;

        var application = new Application();
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml")
        });
        if (savePicker) return RunSavePicker(application, args);
        if (output != null)
        {
            var window = new FylrWindow(output);
            int viewOption = Array.IndexOf(args, "--view");
            if (viewOption >= 0)
            {
                if (viewOption + 1 >= args.Length || !Views.Contains(args[viewOption + 1])) return 2;
                window.prefs.Layouts[location is null or "--this-pc" ? Home : "folders"] = args[viewOption + 1];
            }
            if (args.Contains("--offscreen"))
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = SystemParameters.VirtualScreenLeft - window.Width - 64;
                window.Top = SystemParameters.VirtualScreenTop;
                window.ShowInTaskbar = false;
            }
            window.ApplyBrowserActivation(activation);
            if (location == null && viewOption >= 0) window.RenderContent();
            window.Show();
            return application.Run();
        }

        preferenceBackupMessage = PreferencesBackup.ApplyScheduled(DataDirectory, SettingsFile);
        var session = new BrowserSession(application);
        if (!resumeUpdate || !session.TryRestoreUpdateRestart()) session.Open(activation);
        instance?.Listen(request => application.Dispatcher.BeginInvoke(() => session.Open(request)));
        return application.Run();
    }

    void ApplyBrowserActivation(BrowserActivation activation)
    {
        var location = activation.Archive is { } archive && File.Exists(archive) ? WindowsLocationPrefix + archive :
            activation.Location == "--this-pc" ? Home : activation.Location;
        if (location != null && IsFolderOrPage(location))
        {
            tabs.Clear();
            tabs.Add(new BrowserTab(location));
            SwitchTab(0);
            if (activation.Select is { } select) Reveal([select]);
        }
    }

    FylrWindow(string? screenshot) : this(screenshot, pickerOnly: false) { }

    FylrWindow(string? screenshot, bool pickerOnly) : this(screenshot, pickerOnly, null, restoreTabs: true) { }

    FylrWindow(string? screenshot, bool pickerOnly, BrowserSession? session, bool restoreTabs)
    {
        browserSession = session;
        visualTest = screenshot != null;
        prefs = visualTest ? new() : session?.Preferences ?? LoadPreferences();
        if (pickerOnly) RefreshAccentPalette();
        else InitializeThemeColors();
        if (!pickerOnly && restoreTabs && prefs.RestoreTabs && prefs.PreviousTabs.Count > 0)
        {
            var restore = prefs.PreviousTabs.Where(IsFolderOrPage).Select(path => new BrowserTab(path)).ToList();
            if (restore.Count > 0) { tabs.Clear(); tabs.AddRange(restore); currentTab = Math.Clamp(prefs.PreviousActiveTab, 0, tabs.Count - 1); }
        }
        Title = "Fylr";
        Width = 1280;
        Height = 824;
        MinWidth = 850;
        MinHeight = 560;
        Background = Clear;
        FontFamily = RegularFont;
        Foreground = Ink;
        WindowStyle = WindowStyle.None;
        ShowActivated = !visualTest;
        var iconUri = new Uri("pack://application:,,,/Fylr.Desktop;component/Fylr.ico");
        browserIcon = BitmapDecoder.Create(iconUri, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.OrderBy(frame => Math.Abs(frame.PixelWidth - 64)).First();
        Icon = browserIcon;
        if (pickerOnly)
        {
            ApplyFont();
            RefreshDrives();
            return;
        }
        InitializeWindowTaskbarIdentity();
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 52, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false
        });
        RefreshDrives();
        InitializeTooltipOptions();
        BuildFrame();
        AttachInteractionFeedback(this);
        InitializeBrowserScrollTracking();
        InitializeViewportWork();
        InitializeWindowDocking();
        ApplyFont();
        ApplyBackground();
        InitializeAppearanceMedia();
        InitializeMaterial();
        InitializeFolderDefaultStatus();
        if (screenshot != null) Loaded += (_, _) => QueueScreenshot(screenshot);
        Closing += (_, _) => SaveSplitWorkspace();
        Closed += (_, _) =>
        {
            DisposeSplitChildren();
            InvalidateBrowserListing();
            ClearViewportWork();
            ClearWindowsLocation();
            StopUpdates();
            DisposeTray();
            ShutdownServices();
            browserSession?.Closed(this);
        };
        PreviewKeyDown += HandleKeyboard;
        ConfigureDrop(scroll, () => Directory.Exists(Location) ? Location : null);
        search.TextChanged += (_, _) => { queryTimer.Stop(); queryTimer.Start(); };
        queryTimer.Tick += (_, _) => { queryTimer.Stop(); ChangeQuery(); };
        toastTimer.Tick += (_, _) => { toastTimer.Stop(); status.Text = defaultStatus; };
        refreshTimer.Tick += async (_, _) =>
        {
            refreshTimer.Stop();
            if (!fileChangePending) return;
            fileChangePending = false;
            if (Location == Search) return;
            // Programs touch files in the folder all the time (a launched app, Defender, SmartScreen, a download in progress).
            // Re-read the folder off the UI thread and redraw only when what the listing shows has really changed.
            var shown = readyListing;
            var request = requestedListing;
            if (shown != null && request != null && WindowsLocationPath(Location) == null)
            {
                var fresh = await Task.Run(() => ReadListing(request, CancellationToken.None));
                if (shuttingDown || !ReferenceEquals(requestedListing, request) || fileChangePending) return;
                if (ListingSignature(fresh) == ListingSignature(shown)) return;
            }
            InvalidateBrowserListing();
            RenderContent();
        };
        StateChanged += (_, _) => RenderTabs();
        InitializeUpdateNotifications();
        RenderAll();
    }

    static Preferences LoadPreferences()
    {
        try
        {
            var json = File.ReadAllText(SettingsFile);
            var settings = JsonSerializer.Deserialize<Preferences>(json) ?? new();
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty(nameof(Preferences.AppearanceDesignVersion), out _))
            {
                WholeAppPresets.ApplyAuroraDefaults(settings);
                settings.AppearanceDesignVersion = 1;
                try { WritePreferences(settings); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            settings.Icons = new(settings.Icons, StringComparer.OrdinalIgnoreCase);
            settings.Tags = new(settings.Tags, StringComparer.OrdinalIgnoreCase);
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            using var defaults = typeof(FylrWindow).Assembly.GetManifestResourceStream("Fylr.DefaultPreferences");
            return defaults == null ? new() : JsonSerializer.Deserialize<Preferences>(defaults) ?? new();
        }
    }

    void Save()
    {
        if (visualTest) return;
        try { WritePreferences(prefs); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notify(ex.Message); }
    }

    static void WritePreferences(Preferences settings)
    {
        Directory.CreateDirectory(DataDirectory);
        var pending = SettingsFile + ".tmp";
        File.WriteAllText(pending, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(pending, SettingsFile, true);
    }

    static Brush BrushOf(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    static bool IsFolderOrPage(string path) => path is Home or Favorites or Recent or Tags or Network or Settings ||
        WindowsLocationPath(path) != null || Directory.Exists(path);

    // The scroll bars are hidden, so the wheel does the scrolling: Shift+wheel goes sideways, and a strip that only
    // scrolls sideways (the path bar) follows the plain wheel.
    static void WheelScrollsSideways(ScrollViewer viewer, bool always = true) =>
        viewer.PreviewMouseWheel += (_, e) =>
        {
            if (!((always && viewer.ScrollableHeight <= 0) || Keyboard.Modifiers == ModifierKeys.Shift)) return;
            viewer.ScrollToHorizontalOffset(viewer.HorizontalOffset - e.Delta);
            e.Handled = true;
        };

    static Thickness Box(double x, double y) => new(x, y, x, y);
    static TextBlock Text(string value, double size = 13, Brush? color = null, FontWeight? weight = null)
    {
        var text = new TextBlock
        {
            Text = value, Foreground = color ?? Ink, FontWeight = weight ?? FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };
        AppTypography.SetBaseSize(text, size);
        return text;
    }
    static TextBlock Glyph(string code, double size = 16, Brush? color = null) => new()
    {
        Text = code, FontSize = size, Effect = null, Foreground = color ?? ThemeBrush("#A6A3BE"), FontFamily = IconFont, FontWeight = ModernDesign.Active ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false
    };
    static Border Pill(UIElement child, Brush fill, double radius = 8, Thickness? padding = null, Brush? outline = null) => new()
    {
        Child = child, Background = fill, CornerRadius = new CornerRadius(radius), Padding = padding ?? new Thickness(),
        BorderBrush = outline, BorderThickness = new Thickness(outline == null ? 0 : 1)
    };
    static DockPanel Horizontal() => new() { LastChildFill = true };
    static void Put(DockPanel panel, UIElement element, Dock dock = Dock.Left) { DockPanel.SetDock(element, dock); panel.Children.Add(element); }
    static void At(Grid grid, UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }
    static Button ButtonFor(object child, Action action, string? tooltip = null)
    {
        var result = new Button { Content = child, ToolTip = tooltip };
        if (tooltip != null) System.Windows.Automation.AutomationProperties.SetName(result, tooltip);
        var artwork = child is StackPanel { Children.Count: > 0 } row ? row.Children[0] : child;
        if (artwork is Image || artwork is TextBlock icon && icon.FontFamily == IconFont) NeonChrome.SetSigned(result, true);
        if (artwork is Image image) VividMotion.DecorateIcon(result, image);
        else if (artwork is TextBlock glyph && glyph.FontFamily == IconFont) VividMotion.DecorateIcon(result, glyph);
        result.Click += (_, _) => action();
        return result;
    }
    static Button IconButton(string glyph, string label, Action action, Brush? color = null) =>
        ButtonFor(NavigationGlyph(glyph, color), action, label);

    static FrameworkElement NavigationGlyph(string glyph, Brush? color)
    {
        if (ModernDesign.Active && glyph is not ("\uE921" or "\uE922" or "\uE923" or "\uE8BB"))
            return ModernDesign.Symbol(glyph, 19);
        var mark = Glyph(glyph, 15, color);
        if (color == null) mark.SetResourceReference(TextBlock.ForegroundProperty, "FylrButtonGlyph");
        return mark;
    }
    static FrameworkElement Inline(string icon, string label, Brush? color = null, double size = 13)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(NavigationGlyph(icon, color == Ink ? null : color));
        var text = Text(label, size, color);
        if (color == null || color == Ink) text.SetResourceReference(TextBlock.ForegroundProperty, "FylrPaletteLabel");
        text.Margin = new Thickness(9, 0, 0, 0);
        panel.Children.Add(text);
        return panel;
    }

    void BuildFrame()
    {
        Content = root;
        root.Children.Add(background);
        root.Children.Add(workspace);
        workspace.RowDefinitions.Add(new RowDefinition { Height = new GridLength(53) });
        workspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        workspace.RowDefinitions.Add(new RowDefinition());
        workspace.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
        var sidebarColumn = layoutSidebarColumn = new ColumnDefinition
        {
            Width = new GridLength(Math.Clamp(double.IsFinite(prefs.SidebarWidth) ? prefs.SidebarWidth : 192, 126, 324)),
            MinWidth = 126,
            MaxWidth = 324
        };
        workspace.ColumnDefinitions.Add(sidebarColumn);
        workspace.ColumnDefinitions.Add(new ColumnDefinition());

        var bar = FrameSurface(chrome, "#171526", "#2618152B");
        bar.SetResourceReference(Border.BackgroundProperty, "FylrChromeSurface");
        chrome.SizeChanged += (_, _) => ResizeTabHost();
        bar.SetResourceReference(Border.BorderBrushProperty, "FylrChromeEdge");
        bar.BorderThickness = new Thickness(0, 0, 0, 1);
        Grid.SetColumnSpan(bar, 2);
        At(workspace, bar, 0, 0);

        var tools = new Grid { Margin = new Thickness(14, 0, 14, 0) };
        // The path owns the first row so it stays long at any window width; search and the icon commands share the second row.
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tools.RowDefinitions.Add(new RowDefinition { Height = new GridLength(50) });
        tools.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        var navigation = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
        navigation.Children.Add(IconButton("\uE72B", "Back (Alt+Left)", () => History(false)));
        navigation.Children.Add(IconButton("\uE72A", "Forward (Alt+Right)", () => History(true)));
        navigation.Children.Add(IconButton("\uE74A", "Up one folder (Alt+Up)", GoUp));
        navigation.Children.Add(IconButton("\uE72C", "Refresh (F5)", () => Refresh()));
        navigation.Children.Add(IconButton("\uE80F", "Home", () => Navigate(Home)));
        At(tools, navigation, 0, 0);
        var addressRow = BuildAddressBar();
        Grid.SetColumnSpan(addressRow, 2);
        At(tools, addressRow, 0, 1);
        var searchLine = Horizontal();
        var magnifier = NavigationGlyph("\uE721", null);
        magnifier.Margin = new Thickness(13, 0, 3, 0);
        Put(searchLine, magnifier);
        var shortcut = FrameSurface(Text("Ctrl + K", 10.5, Muted), "#2C2740", "#382C2545", 5, Box(7, 4));
        shortcut.SetResourceReference(Border.BackgroundProperty, "FylrTabSurface");
        shortcut.SetResourceReference(Border.BorderBrushProperty, "FylrChromeEdge");
        shortcut.VerticalAlignment = VerticalAlignment.Center;
        shortcut.Margin = new Thickness(0, 0, 6, 0);
        Put(searchLine, shortcut, Dock.Right);
        var searchHost = new Grid();
        var placeholder = Text("Search files and folders", 13, ThemeColors.TextBrush("#D5D0E7"));
        placeholder.Margin = new Thickness(9, 0, 4, 0);
        placeholder.IsHitTestVisible = false;
        search.Background = Clear;
        search.Foreground = Brushes.White;
        search.SetResourceReference(TextBox.CaretBrushProperty, "FylrThemeFieldCaret");
        search.SetResourceReference(TextBox.SelectionBrushProperty, "FylrThemeFieldSelection");
        search.SelectionTextBrush = Brushes.White;
        search.SelectionOpacity = .9;
        search.BorderThickness = new Thickness(0);
        search.Padding = Box(9, 3);
        search.VerticalContentAlignment = VerticalAlignment.Center;
        search.ToolTip = "Search by name, path, or extension across indexed drives";
        System.Windows.Automation.AutomationProperties.SetName(search, "Search files and folders");
        search.TextChanged += (_, _) => placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        searchHost.Children.Add(search);
        searchHost.Children.Add(placeholder);
        Put(searchLine, searchHost);
        var searchSurface = FrameSurface(searchLine, "#201D34", "#8018132D", 10, Box(0, 2), ThemeBrush("#A36D5D9D"));
        searchSurface.SetResourceReference(Border.BackgroundProperty, "FylrFieldFill");
        searchSurface.SetResourceReference(Border.BorderBrushProperty, "FylrFieldEdge");
        searchSurface.Height = 39;
        searchSurface.VerticalAlignment = VerticalAlignment.Center;
        searchSurface.Margin = new Thickness(8, 0, 8, 0);
        searchSurface.SizeChanged += (_, args) =>
            shortcut.Visibility = args.NewSize.Width < 245 ? Visibility.Collapsed : Visibility.Visible;
        searchSurface.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumnSpan(searchSurface, 2);
        toolSearch = searchSurface;
        At(tools, searchSurface, 1, 0);
        var topRight = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        fileCommands.Margin = new Thickness(0, 0, 6, 0);
        topRight.Children.Add(fileCommands);
        previewPaneButton = IconButton("\uE95F", "Show preview pane (Alt+P)", () => ActiveSplitBrowser.ToggleExplorerPane(details: false));
        topRight.Children.Add(previewPaneButton);
        var navigationMode = IconButton("\uE700", "Navigation panel display", () => { });
        SetDropdown(navigationMode, new[] { "Full", "Icons only", "Hidden" }.Select(mode => CheckedMenu(mode, prefs.NavigationPanelMode == mode, () =>
        { prefs.NavigationPanelMode = mode; Save(); ApplyToBrowsers(window => { window.RenderSidebar(); window.ApplyNavigationPanelMode(); }); })));
        navigationMode.ContextMenu!.Opened += (_, _) =>
        {
            foreach (var item in navigationMode.ContextMenu.Items.OfType<MenuItem>()) item.IsChecked = (string)item.Header == prefs.NavigationPanelMode;
        };
        topRight.Children.Add(navigationMode);
        topRight.Children.Add(IconButton("\uE713", "Settings", OpenSettings));
        topRight.Children.Add(BuildMainMenuButton());
        toolCommands = topRight;
        toolsGrid = tools;
        At(tools, topRight, 1, 2);
        tools.SizeChanged += (_, _) => ResizeFolderCommands();
        var toolSurface = FrameSurface(tools, "#19172A", "#18181229");
        toolSurface.SetResourceReference(Border.BackgroundProperty, "FylrToolbarSurface");
        toolSurface.SetResourceReference(Border.BorderBrushProperty, "FylrChromeEdge");
        toolSurface.BorderThickness = new Thickness(0, 0, 0, 1);
        var toolbar = new StackPanel();
        toolbar.Children.Add(toolSurface);
        toolbar.Children.Add(BuildFolderDefaultBanner());
        toolBar = toolbar;
        Grid.SetColumnSpan(toolbar, 2);
        At(workspace, toolbar, 1, 0);

        var navScroll = new ScrollViewer { Content = sidebar, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden };
        WheelScrollsSideways(navScroll, always: false);
        var navSurface = FrameSurface(navScroll, "#19172A", "#22141025", 0, new Thickness(8, 16, 9, 10));
        navSurface.SetResourceReference(Border.BackgroundProperty, "FylrSidebarSurface");
        navSurface.SetResourceReference(Border.BorderBrushProperty, "FylrSidebarEdge");
        toolSidebar = navSurface;
        At(workspace, navSurface, 2, 0);

        var contentGrid = new Grid();
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        contentGrid.RowDefinitions.Add(new RowDefinition());
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition());
        layoutPreviewColumn = new ColumnDefinition { Width = new GridLength(0) };
        contentGrid.ColumnDefinitions.Add(layoutPreviewColumn);
        var page = new DockPanel { LastChildFill = true };
        Put(page, header, Dock.Top);
        var pageContent = new Grid();
        pageContent.Children.Add(BuildBrowserSelectionSurface());
        pageContent.Children.Add(windowsLocationContent);
        Put(page, pageContent);
        At(contentGrid, page, 0, 0);
        Grid.SetRowSpan(page, 2);
        previewBorder = FrameSurface(new ScrollViewer { Content = preview, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            "#211E34", "#3025213D", 12, new Thickness(15), ThemeBrush("#48AD95D2"));
        previewBorder.Margin = new Thickness(0, 22, PreviewMargin, 18);
        previewBorder.Visibility = Visibility.Collapsed;
        Grid.SetRowSpan(previewBorder, 2);
        At(contentGrid, previewBorder, 0, 1);
        layoutPreviewDivider = BuildPreviewDivider();
        Grid.SetRowSpan(layoutPreviewDivider, 2);
        At(contentGrid, layoutPreviewDivider, 0, 1);
        contentGrid.SizeChanged += (_, args) => { if (args.WidthChanged) RefreshPreviewWidth(); };
        main.Children.Add(contentGrid);
        splitWorkspaceHost.Children.Add(main);
        At(workspace, splitWorkspaceHost, 2, 1);
        var divider = new GridSplitter
        {
            Width = 7, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.CurrentAndNext,
            Background = Clear, ToolTip = "Drag to resize the sidebar", ShowsPreview = false,
            Template = (ControlTemplate)FindResource("SidebarDivider")
        };
        System.Windows.Automation.AutomationProperties.SetName(divider, "Resize sidebar");
        divider.DragCompleted += (_, _) => SaveSidebarWidth(sidebarColumn.ActualWidth);
        divider.KeyUp += (_, args) => { if (args.Key is Key.Left or Key.Right) SaveSidebarWidth(sidebarColumn.ActualWidth); };
        toolDivider = divider;
        At(workspace, divider, 2, 0);

        var strip = Horizontal();
        var right = Inline("\uE8B7", "Fylr", Faint, 11);
        Put(strip, right, Dock.Right);
        AppTypography.SetBaseSize(status, 11.5);
        status.Foreground = Muted;
        status.VerticalAlignment = VerticalAlignment.Center;
        Put(strip, status);
        var statusSurface = FrameSurface(strip, "#181626", "#2318132D", 0, new Thickness(17, 0, 20, 0));
        statusSurface.SetResourceReference(Border.BackgroundProperty, "FylrChromeSurface");
        statusSurface.SetResourceReference(Border.BorderBrushProperty, "FylrChromeEdge");
        statusSurface.BorderThickness = new Thickness(0, 1, 0, 0);
        Grid.SetColumnSpan(statusSurface, 2);
        toolStatus = statusSurface;
        At(workspace, statusSurface, 3, 0);
        ApplyToolWindowChrome();
    }

    Grid BuildAddressBar()
    {
        var bar = new Grid { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        address.Template = (ControlTemplate)FindResource("AddressFieldTemplate");
        address.MinHeight = 39;
        address.VerticalAlignment = VerticalAlignment.Center;
        address.VerticalContentAlignment = VerticalAlignment.Center;
        address.Padding = Box(10, 0);
        address.Foreground = Ink;
        address.CaretBrush = Ink;
        address.SetResourceReference(TextBox.SelectionBrushProperty, SystemColors.HighlightBrushKey);
        address.SetResourceReference(TextBox.SelectionTextBrushProperty, SystemColors.HighlightTextBrushKey);
        address.SelectionOpacity = 1;
        address.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        address.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        System.Windows.Automation.AutomationProperties.SetName(address, "Address");
        System.Windows.Automation.AutomationProperties.SetHelpText(address, "Type a path and press Enter (Ctrl+L)");
        address.GotKeyboardFocus += (_, _) =>
        {
            folderCapacity.Visibility = Visibility.Collapsed;
            if (address.IsReadOnly)
            {
                address.IsReadOnly = false;
                address.Text = WindowsLocationPath(Location) ?? (Location.StartsWith('@') ? "" : Location);
                address.SelectAll();
            }
        };
        address.LostKeyboardFocus += (_, _) =>
        {
            ResetAddress();
            RefreshAddressCapacityLayout();
        };
        address.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            OpenAddress(address.Text);
            Keyboard.ClearFocus();
            ResetAddress();
            e.Handled = true;
        };
        addressHost = new Grid { VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, ClipToBounds = true };
        addressHost.Children.Add(address);
        addressCrumbs.Margin = new Thickness(3, 0, 3, 0);
        addressBreadcrumbView = new ScrollViewer
        {
            Content = addressCrumbs, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent
        };
        AutomationProperties.SetName(addressBreadcrumbView, "Clickable folder path");
        AutomationProperties.SetHelpText(addressBreadcrumbView, "Click a path segment to navigate. Click empty space in the path bar to type a path.");
        addressBreadcrumbView.ToolTip = "Click a folder segment to navigate. Click empty space in the path bar to type a path.";
        WheelScrollsSideways(addressBreadcrumbView);
        addressHost.Children.Add(addressBreadcrumbView);
        addressHost.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (addressBreadcrumbView?.Visibility != Visibility.Visible ||
                IsAddressBreadcrumbButton(e.OriginalSource as DependencyObject)) return;
            BeginAddressEdit(selectAll: true);
            e.Handled = true;
        };
        At(bar, AddressLocationButton(), 0, 0);
        At(bar, addressHost, 0, 1);
        At(bar, AddressHistoryButton(), 0, 2);
        bar.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged)
            {
                addressBarWidth = e.NewSize.Width;
                RefreshAddressCapacityLayout();
            }
        };

        copyAddressButton = IconButton("\uE8C8", "Copy full path", () => CopyText(WindowsLocationPath(Location) ?? Location));
        pasteAddressButton = IconButton("\uE77F", "Paste path", PasteAddress);
        foreach (var button in new[] { copyAddressButton, pasteAddressButton })
        {
            button.Width = 34;
            button.Height = 39;
            button.Margin = new Thickness(4, 0, 0, 0);
            button.Padding = new Thickness(0);
        }
        At(bar, copyAddressButton, 0, 3);
        At(bar, pasteAddressButton, 0, 4);
        At(bar, folderCapacity, 0, 5);
        return bar;
    }

    void RefreshAddressCapacityLayout()
    {
        // Keep the location controls and path actions visible before showing storage details.
        var capacityWidth = Math.Max(0, addressBarWidth - 354);
        folderCapacity.MaxWidth = Math.Min(360, capacityWidth);
        folderCapacityDetail.Visibility = capacityWidth >= 310 ? Visibility.Visible : Visibility.Collapsed;
        folderCapacity.Visibility = !address.IsKeyboardFocusWithin && folderCapacity.Children.Count > 0 && capacityWidth >= 220
            ? Visibility.Visible : Visibility.Collapsed;
    }

    void SaveSidebarWidth(double width)
    {
        if (prefs.NavigationPanelMode != "Full") return;
        prefs.SidebarWidth = Math.Clamp(width, 126, 324);
        QueueWindowLayoutCapture();
        Save();
    }

    void RenderAll()
    {
        RenderTabs();
        RenderSidebar();
        RenderBrowserPage();
    }

    void RenderBrowserPage()
    {
        ApplyToolWindowChrome();
        ResetAddress();
        RenderContent();
        ObserveFolder();
    }

    void ResetAddress()
    {
        var hasPath = !Location.StartsWith('@');
        var shellPath = WindowsLocationPath(Location);
        address.IsReadOnly = true;
        address.Visibility = Visibility.Collapsed;
        address.Text = hasPath ? Location : LabelFor(Location);
        address.CaretIndex = 0;
        address.ScrollToHorizontalOffset(0);
        address.ToolTip = hasPath
            ? new TextBlock { Text = Location, TextWrapping = TextWrapping.Wrap, MaxWidth = 620 }
            : "Type a path and press Enter (Ctrl+L)";
        if (addressBreadcrumbView != null)
        {
            RefreshAddressBreadcrumbs();
            addressBreadcrumbView.Visibility = Visibility.Visible;
        }
        if (copyAddressButton != null) copyAddressButton.IsEnabled = hasPath || shellPath != null;
    }

    void RenderTabs()
    {
        chrome.Children.Clear();
        tabsBar.Children.Clear();
        UpdateWindowTaskbarLocation();
        var mark = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 24, 0) };
        titleBarIcon = new Image { Source = Icon, Width = 34, Height = 34 };
        mark.Children.Add(titleBarIcon);
        var toolTitle = ToolWindowActive;
        if (toolTitle && ControlPanelAppletAt(Location) is { } toolApplet)
        {
            titleBarIcon.Source = ControlPanelIcons.Create(toolApplet.Canonical);
            titleBarIcon.Width = titleBarIcon.Height = 28;
        }
        var word = Text(toolTitle ? ToolWindowTitle : "Fylr", toolTitle ? 17 : 21, Ink, FontWeights.SemiBold);
        word.Margin = new Thickness(8, 0, 0, 2);
        mark.Children.Add(word);
        AttachWindowDockingHandle(mark);
        Put(chrome, mark);
        var windowActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        windowActions.Children.Add(FrameButton("\uE921", "Minimize", () => WindowState = WindowState.Minimized, "#FFC34F", "#FFE6A4"));
        var maximize = FrameButton(WindowState == WindowState.Maximized ? "\uE923" : "\uE922", "Maximize or restore",
            () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized,
            "#42E6A0", "#C4FFE7");
        StateChanged += (_, _) =>
        {
            if (maximize.Content is TextBlock mark) mark.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        };
        windowActions.Children.Add(maximize);
        var close = FrameButton("\uE8BB", "Close Fylr", Close, "#FF6478", "#FFC0CA");
        close.Style = (Style)FindResource("CloseButton");
        windowActions.Children.Add(close);
        Put(chrome, windowActions, Dock.Right);
        for (var i = 0; i < tabs.Count; i++)
        {
            var index = i;
            var tab = tabs[i];
            var body = Horizontal();
            var action = ButtonFor("", () => SwitchTab(index));
            SetTabCaption(action, tab, index == currentTab);
            if (index == currentTab) currentTabButton = action;
            action.HorizontalContentAlignment = HorizontalAlignment.Left;
            action.Padding = Box(10, 3);
            var remove = IconButton("\uE711", "Close tab", () => CloseTab(index));
            remove.Width = 25;
            remove.MinWidth = 25;
            remove.Height = 29;
            remove.Padding = new Thickness(0);
            Put(body, remove, Dock.Right);
            Put(body, action);
            var tabSurface = Pill(body, index == currentTab ? SurfaceBrush("#2C2446", "#4B392857") : Clear, 8, Box(1, 0),
                index == currentTab ? ThemeBrush("#483760") : null);
            tabSurface.SetResourceReference(Border.BackgroundProperty, index == currentTab ? "FylrTabSelected" : "FylrTabSurface");
            tabSurface.SetResourceReference(Border.BorderBrushProperty, index == currentTab ? "FylrTabEdge" : "FylrChromeEdge");
            tabSurface.Width = 148;
            tabSurface.Height = 34;
            tabSurface.Margin = new Thickness(0, 0, 5, 0);
            tabSurface.Background ??= Clear;
            ConfigureTabDrop(tabSurface, index);
            tabsBar.Children.Add(tabSurface);
        }
        var tabScroll = new ScrollViewer
        {
            Content = tabsBar, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        tabHost = Horizontal();
        tabHost.HorizontalAlignment = HorizontalAlignment.Left;
        tabHost.VerticalAlignment = VerticalAlignment.Center;
        Put(tabHost, IconButton("\uE710", "New tab (Ctrl+T)", () => NewTab(Home), Violet), Dock.Right);
        Put(tabHost, tabScroll);
        WindowChrome.SetIsHitTestVisibleInChrome(tabHost, true);
        // The last DockPanel child fills the bar; without the tab strip a spacer must do it or the window buttons slide left.
        if (!ToolWindowActive) Put(chrome, tabHost);
        else Put(chrome, new Border { Background = Brushes.Transparent });
        ResizeTabHost();
        tabScroll.PreviewMouseWheel += (_, e) => { tabScroll.ScrollToHorizontalOffset(tabScroll.HorizontalOffset - e.Delta); e.Handled = true; };
        tabScroll.Loaded += (_, _) =>
        {
            var offset = currentTab * 153.0;
            if (offset + 190 > tabScroll.ViewportWidth) tabScroll.ScrollToHorizontalOffset(offset + 190 - tabScroll.ViewportWidth);
        };
    }

    void SetTabCaption(Button button, BrowserTab tab, bool selected)
    {
        var brush = selected ? ThemeBrush(InterfaceLightingPresets.Find(prefs.TextPreset).Bright) : Muted;
        FrameworkElement label;
        if (ControlPanelAppletAt(tab.Location) is { } tabApplet)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Image { Source = ControlPanelIcons.Create(tabApplet.Canonical), Width = 18, Height = 18, Margin = new Thickness(0, 0, 7, 0) });
            row.Children.Add(Text(tabApplet.Label, color: brush));
            label = row;
        }
        else label = Inline(IconFor(tab.Location), LabelFor(tab.Location), brush);
        if (selected && prefs.BoldActiveTab && label is StackPanel stack && stack.Children[^1] is TextBlock text)
            text.FontWeight = FontWeights.SemiBold;
        button.Content = label;
        if (label is StackPanel { Children.Count: > 0 } caption && caption.Children[0] is FrameworkElement graphic)
            VividMotion.DecorateIcon(button, graphic);
        var tooltip = tab.Location.StartsWith('@') ? LabelFor(tab.Location) : tab.Location;
        button.ToolTip = tooltip;
        System.Windows.Automation.AutomationProperties.SetName(button, tooltip);
    }

    void ResizeTabHost()
    {
        if (tabHost == null || chrome.ActualWidth <= 0) return;
        tabHost.Width = Math.Min(tabs.Count * 153 + 35, Math.Max(48, chrome.ActualWidth - 250));
    }

    Button FrameButton(string icon, string label, Action action, string accentHex, string highlightHex)
    {
        var button = IconButton(icon, label, action);
        button.Width = 45;
        button.Height = 40;
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        if (FollowsWindowsAppearance)
        {
            button.Background = Clear;
            button.BorderThickness = new Thickness(0);
            if (button.Content is TextBlock windowsMark)
            {
                windowsMark.Foreground = Ink;
                windowsMark.Effect = null;
            }
            if (label.Contains("Close", StringComparison.OrdinalIgnoreCase) && !SystemParameters.HighContrast)
            {
                button.Resources["FylrThemeButtonHover"] = BrushOf("#C42B39");
                button.Resources["FylrThemeButtonPressed"] = BrushOf("#A32431");
                button.Resources["FylrThemeButtonTextHighlight"] = Brushes.White;
            }
            return button;
        }
        var accent = ThemeColors.Parse(accentHex);
        var highlight = ThemeColors.Parse(highlightHex);
        var glyph = new SolidColorBrush(accent);
        glyph.Freeze();
        var bright = new SolidColorBrush(highlight);
        bright.Freeze();
        var dark = Color.FromRgb(22, 25, 31);
        SolidColorBrush Fill(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        var glow = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = accent, BlurRadius = 4.2, ShadowDepth = 0, Opacity = .34,
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Quality
        };
        glow.Freeze();
        button.Resources["FylrButtonLightMode"] = ModernDesign.Active ? ModernDesign.Current : TileStyles.MintGlass;
        button.Resources["FylrButtonLightTone"] = accent;
        button.Resources["FylrButtonLightSecondary"] = highlight;
        button.Resources["FylrButtonGlyph"] = glyph;
        button.Resources["FylrButtonLight"] = glow;
        button.Resources["FylrThemeButtonHover"] = Fill(Blend(dark, accent, .25, 255));
        button.Resources["FylrThemeButtonHoverEdge"] = glyph;
        button.Resources["FylrThemeButtonPressed"] = Fill(Blend(dark, accent, .43, 255));
        button.Resources["FylrThemeButtonTextHighlight"] = bright;
        button.Resources["FylrThemeWindowFocus"] = bright;
        button.Background = Fill(Color.FromArgb(22, accent.R, accent.G, accent.B));
        button.BorderBrush = Fill(Color.FromArgb(76, accent.R, accent.G, accent.B));
        button.BorderThickness = new Thickness(1);
        button.Foreground = glyph;
        if (button.Content is TextBlock mark) mark.Effect = glow;
        if (ModernDesign.Active)
        {
            var closing = label.Contains("Close", StringComparison.OrdinalIgnoreCase);
            button.Background = new SolidColorBrush(ModernDesign.Surface);
            button.BorderBrush = Brushes.Transparent;
            button.Resources["FylrButtonGlyph"] = closing ? new SolidColorBrush(Color.FromRgb(235, 91, 105)) : ModernDesign.IconBrush;
            button.Resources["FylrButtonLightTone"] = closing ? Color.FromRgb(235, 91, 105) : ModernDesign.Accent;
            if (ModernDesign.Current != WholeAppPresets.Chromatic)
                button.Resources["FylrButtonLight"] = new System.Windows.Media.Effects.DropShadowEffect { Opacity = 0 };
            if (button.Content is TextBlock modernMark) modernMark.Effect = null;
        }
        return button;
    }

    void UpdateSidebarSelection()
    {
        var next = sidebarSelection.ContainsKey(Location) ? Location : null;
        if (StringComparer.OrdinalIgnoreCase.Equals(activeSidebarLink, next)) return;
        if (activeSidebarLink != null) sidebarSelection[activeSidebarLink](false);
        if (next != null) sidebarSelection[next](true);
        activeSidebarLink = next;
    }

    void RenderSidebar()
    {
        sidebar.Children.Clear();
        sidebarSelection.Clear();
        activeSidebarLink = null;
        ApplyNavigationPanelMode();
        SideLabel("LIBRARY");
        SideLink(Home, "Home", "\uE80F");
        SideLink(Favorites, "Favourites", "\uE734");
        SideLink(Recent, "Recent", "\uE823");
        SideLink(Tags, "Tags", "\uE8EC");
        SideLink(Network, "Network", "\uE968");
        SideLabel("WINDOWS", 22);
        foreach (var (path, label, glyph) in WindowsLocations)
            SideLink(WindowsLocationPrefix + path, label, glyph);
        SideLink(AppletLocation(FylrTaskManager), "Task Manager", "");
        SideLabel("THIS PC", 22);
        for (var i = 0; i < drives.Count; i++)
        {
            var drive = drives[i];
            var color = DriveAccent(i);
            SideLink(drive.Name, DriveTitle(drive) + "  (" + drive.Name[..2] + ")", "\uEDA2", color);
        }
        AppendExplorerFolderTree();
        SideLabel("WORKSPACES", 23);
        foreach (var (name, _) in prefs.Workspaces)
            SideLink("@work:" + name, name, "\uE838");
        var saveWorkspace = ButtonFor(Inline("\uE710", "Save workspace", BrushOf(InterfaceLightingPresets.Find(prefs.SidebarPreset).Accent)), SaveWorkspace);
        ApplySidebarButtonAppearance(saveWorkspace);
        saveWorkspace.HorizontalContentAlignment = HorizontalAlignment.Left;
        saveWorkspace.Padding = Box(10, 7);
        if (prefs.NavigationPanelMode != "Icons only") sidebar.Children.Add(saveWorkspace);
        SideLabel("PREFERENCES", 22);
        SideLink(Settings, "Settings", "\uE713");
    }

    void SideLabel(string title, double top = 0)
    {
        if (prefs.NavigationPanelMode == "Icons only") return;
        var label = Text(title, 10.5, Muted, FontWeights.SemiBold);
        label.SetResourceReference(TextBlock.ForegroundProperty, "FylrSideHeading");
        label.Margin = new Thickness(11, top, 0, 8);
        sidebar.Children.Add(label);
    }

    void SideLink(string destination, string label, string icon, Brush? color = null)
    {
        var content = Horizontal();
        var (textColor, _) = SidebarStyle(destination, icon);
        var text = Text(label, 12.5);
        if (WindowsLocationPath(destination) != null) text.TextWrapping = TextWrapping.Wrap;
        var button = ButtonFor(content, () =>
        {
            if (destination.StartsWith("@work:", StringComparison.Ordinal)) OpenWorkspace(destination[6..]);
            else if (destination == AppletLocation(FylrTaskManager)) OpenTaskManager();
            else Navigate(destination);
        }, label);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = Box(7, 4);
        button.MinHeight = 36;
        button.Margin = new Thickness(0, 0, 0, 3);
        void SetActive(bool active)
        {
            content.Children.Clear();
            ApplySidebarButtonAppearance(button, active);
            var iconTone = new SolidColorBrush(SidebarTone(textColor, active));
            iconTone.Freeze();
            var mark = !FollowsWindowsAppearance && prefs.Icons.ContainsKey(destination)
                ? IconVisual(destination, icon, 20, color ?? iconTone)
                : SidebarSymbol(icon, destination, textColor, active);
            mark.Margin = new Thickness(2, 0, 9, 0);
            Put(content, mark);
            var labelBase = ThemeColors.NormalizeHex(prefs.SidebarTextColor) is { } customSidebarText
                ? ThemeColors.Parse(customSidebarText) : SidebarTone(textColor, active);
            var labelTone = new SolidColorBrush(Blend(labelBase, Colors.White, active ? .65 : .40, 255));
            labelTone.Freeze();
            text.Foreground = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : FollowsWindowsAppearance ? Ink : labelTone;
            text.SetResourceReference(EffectProperty, "FylrSidebarLetterLight");
            text.FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
            if (prefs.NavigationPanelMode == "Icons only")
            {
                mark.Margin = new Thickness(0);
                var column = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                content.Children.Clear(); column.Children.Add(mark);
                if (destination.Length >= 2 && destination[1] == ':')
                    column.Children.Add(Text(destination[..2], 11, Ink, FontWeights.Bold));
                Put(content, column);
            }
            else Put(content, text);
            NeonChrome.SetSelected(button, active);
            VividMotion.DecorateIcon(button, mark);
        }
        sidebarSelection[destination] = SetActive;
        var selected = StringComparer.OrdinalIgnoreCase.Equals(destination, Location);
        if (selected) activeSidebarLink = destination;
        SetActive(selected);
        if (!destination.StartsWith('@')) button.ContextMenu = ItemMenu(destination);
        if (destination == AppletLocation(FylrTaskManager))
        {
            button.ContextMenu = AcrylicMenu();
            button.ContextMenu.Items.Add(MenuAction("Open Fylr Task Manager", () => OpenFylrTaskManager()));
        }
        if (destination.Length >= 2 && destination[1] == ':') ConfigureDrop(button, () => Directory.Exists(destination) ? destination : null);
        else if (destination.Equals(WindowsLocationPrefix + "shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase)) ConfigureRecycleDrop(button);
        if (destination.StartsWith("@work:", StringComparison.Ordinal))
        {
            button.ContextMenu = AcrylicMenu();
            button.ContextMenu.Items.Add(MenuAction("Remove workspace", () => { prefs.Workspaces.Remove(destination[6..]); Save(); ApplyToBrowsers(window => window.RenderSidebar()); }));
        }
        sidebar.Children.Add(button);
    }

    string LabelFor(string location) => WindowsLocationLabel(location) ?? (location switch
    {
        Home => "Home", Favorites => "Favourites", Recent => "Recent", Tags => "Tags", Network => "Network",
        Settings => "Settings", Search => "Search", _ => drives.Find(d => d.Name.Equals(location, StringComparison.OrdinalIgnoreCase)) is DriveInfo drive
            ? $"{DriveTitle(drive)} ({drive.Name[..2]})" : Path.GetFileName(location.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name ? name : location
    });

    static string IconFor(string location) => WindowsLocationGlyph(location) ?? (location switch
    {
        Home => "\uE80F", Favorites => "\uE734", Recent => "\uE823", Tags => "\uE8EC", Network => "\uE968", Settings => "\uE713", Search => "\uE721",
        _ => Path.GetPathRoot(location)?.Equals(location, StringComparison.OrdinalIgnoreCase) == true ? "\uEDA2" : "\uE838"
    });

    void Navigate(string destination, bool preserveSearch = false)
    {
        // Tools never replace the folder you are browsing: they open in their own window.
        if (!ToolWindowActive && IsToolLocation(destination) && splitOwner == null && Location != destination)
        {
            OpenBrowserWindow(destination);
            return;
        }
        RememberPath(destination);
        if (Location == destination) return;
        var tab = tabs[currentTab];
        tab.Back.Push(tab.Location == Search
            ? new BrowserHistoryEntry(tab.SearchFrom, tab.SearchOriginScroll ?? new())
            : new BrowserHistoryEntry(tab.Location, tab.Scroll));
        tab.Forward.Clear();
        tab.Location = destination;
        tab.Query = "";
        tab.Scroll = new();
        tab.SearchOriginScroll = null;
        BrowserLocationChanged(preserveSearch);
    }

    bool toolChromeShown;

    void BrowserLocationChanged(bool preserveSearch = false, bool tabsChanged = false)
    {
        PlayFeedback(FeedbackCue.Navigation);
        selection.Clear();
        firstSelection = null;
        if (!preserveSearch)
        {
            matching?.Cancel();
            searchResults.Clear();
            previousQuery = "";
            search.Text = "";
        }
        if (tabsChanged || currentTabButton == null || ToolWindowActive || toolChromeShown) RenderTabs();
        else
        {
            UpdateWindowTaskbarLocation();
            if (titleBarIcon != null) titleBarIcon.Source = Icon;
            SetTabCaption(currentTabButton, tabs[currentTab], true);
        }
        toolChromeShown = ToolWindowActive;
        UpdateSidebarSelection();
        RenderBrowserPage();
        (splitOwner ?? this).SaveSplitWorkspace();
    }

    void History(bool forward)
    {
        var tab = tabs[currentTab];
        if (tab.Location == Search)
        {
            RestoreSearchOrigin(tab);
            BrowserLocationChanged();
            return;
        }
        var origin = forward ? tab.Forward : tab.Back;
        var destination = forward ? tab.Back : tab.Forward;
        if (!origin.TryPop(out var entry)) return;
        destination.Push(new BrowserHistoryEntry(tab.Location, tab.Scroll));
        tab.Location = entry.Location;
        tab.Scroll = entry.Scroll;
        BrowserLocationChanged();
    }

    void NewTab(string destination)
    {
        tabs.Add(new BrowserTab(destination));
        SwitchTab(tabs.Count - 1);
    }

    void OpenThisPc()
    {
        if (Location == Home) return;
        var homeTab = tabs.FindIndex(tab => tab.Location == Home);
        if (homeTab < 0) NewTab(Home);
        else SwitchTab(homeTab);
    }

    void SwitchTab(int index)
    {
        PlayFeedback(FeedbackCue.Tab);
        matching?.Cancel();
        searchResults.Clear();
        previousQuery = "";
        currentTab = index;
        search.Text = tabs[currentTab].Query;
        BrowserLocationChanged(preserveSearch: true, tabsChanged: true);
        if (Location == Search) ChangeQuery();
    }

    void CloseTab(int index)
    {
        if (tabs.Count == 1)
        {
            if (prefs.LastTab == "Close window") Close();
            else if (prefs.LastTab == "Create a new Home tab") { tabs[0] = new BrowserTab(Home); SwitchTab(0); }
            else Navigate(Home);
            return;
        }
        tabs.RemoveAt(index);
        SwitchTab(index <= currentTab ? Math.Max(0, currentTab - 1) : currentTab);
    }

    void GoUp()
    {
        if (OpenedArchive(Location) is { } archive) { Navigate(Path.GetDirectoryName(archive) ?? Home); return; }
        if (shownWindowsLocation != null && NavigateWindowsLocation(windowsLocationParent)) return;
        if (Location.StartsWith('@')) return;
        Navigate(Directory.GetParent(Location)?.FullName ?? Home);
    }

    void OpenAddress(string value)
    {
        var path = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || path.StartsWith("::", StringComparison.Ordinal))
        {
            var target = ResolveShellFolder(path, out var native);
            if (target == "--this-pc") OpenThisPc();
            else if (native != null)
            {
                var applet = ControlPanelAppletFromShell(native);
                Navigate(applet == null ? WindowsLocationPrefix + native : AppletLocation(applet.Canonical));
            }
            else Notify("Windows could not find that location.");
        }
        else if (Directory.Exists(path)) Navigate(Path.GetFullPath(path));
        else if (File.Exists(path))
        {
            if (!path.EndsWith(".library-ms", StringComparison.OrdinalIgnoreCase) || !NavigateWindowsLocation(path))
                OpenPath(path);
        }
        else if (!TryOpenAddressCommand(path) && path.Length != 0)
            Notify("Windows could not find that location.");
    }

    void PasteAddress()
    {
        try
        {
            var path = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(path) && Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList() is { Count: 1 } items)
                path = items[0] ?? "";
            EditPastedAddress(path);
        }
        catch (Exception error) when (error is ExternalException or UnauthorizedAccessException)
        { Notify("Windows could not access the clipboard."); }
    }

    void EditPastedAddress(string value)
    {
        var path = value.Trim();
        if (path.Length == 0 || path.Contains('\r') || path.Contains('\n'))
        {
            Notify("The clipboard does not contain a single path.");
            return;
        }
        BeginAddressEdit(selectAll: false);
        address.Text = path;
        address.CaretIndex = path.Length;
    }

    void Notify(string message)
    {
        status.Text = message;
        toastTimer.Stop();
        toastTimer.Start();
    }

    void SetStatus(string message)
    {
        defaultStatus = message;
        if (!toastTimer.IsEnabled) status.Text = message;
    }

    void WriteScreenshotInfo(string capture, BitmapSource screen)
    {
        using var info = File.CreateText(capture + ".txt");
        string[] expected = ["01 Resource", "02 Legacy", "03 Conventional", "04 Plain"];
        var parent = Path.GetDirectoryName(Location);
        var fixture = parent != null && Path.GetFileName(Location) == "Sample folders" &&
            Path.GetDirectoryName(parent)?.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) == true &&
            Path.GetFileName(parent) is var tempName && tempName.StartsWith("fylr-icon-test-", StringComparison.Ordinal) &&
            Guid.TryParseExact(tempName["fylr-icon-test-".Length..], "N", out _) &&
            drawnItems.Count == expected.Length && expected.All(name => drawnItems.ContainsKey(Path.Combine(Location, name)));
        info.WriteLine($"View={CurrentView}; fixture={fixture}; listed={visible.Count}; drawn={drawnItems.Count}");
        info.WriteLine($"Root={root.RenderSize}; viewport={scroll.RenderSize}; visible={scroll.IsVisible}; queued={viewportWork.Count}; active={viewportWorkActive}; deferred={outsideViewport.Count}");
        if (captureWorkFailure != null) info.WriteLine($"Artwork callback failure: {captureWorkFailure}");
        if (!fixture) return;
        foreach (var name in expected)
        {
            var entryPath = Path.Combine(Location, name);
            var panel = drawnItems[entryPath];
            var bounds = panel.TransformToAncestor(root).TransformBounds(new Rect(panel.RenderSize));
            var image = panel is MaterialTile { Artwork: Grid art }
                ? art.Children.OfType<System.Windows.Shapes.Path>().Select(layer => layer.Fill)
                    .OfType<ImageBrush>().FirstOrDefault()?.ImageSource as BitmapSource : null;
            var task = folderIcons.Peek(entryPath);
            var resolution = task == null ? "not requested" : task.IsCompletedSuccessfully
                ? task.Result is BitmapSource bitmap ? Describe(bitmap) : "no custom image"
                : task.IsFaulted ? task.Exception?.GetBaseException().GetType().Name : task.Status.ToString();
            string CapturePixel(double fx)
            {
                int x = (int)(bounds.X + fx * bounds.Width), y = (int)(bounds.Y + .45 * bounds.Height);
                if (x < 0 || y < 0 || x >= screen.PixelWidth || y >= screen.PixelHeight) return "offscreen";
                var value = new byte[4];
                screen.CopyPixels(new Int32Rect(x, y, 1, 1), value, 4, 0);
                return $"{value[2]:X2}{value[1]:X2}{value[0]:X2}{value[3]:X2}";
            }
            info.WriteLine($"{name}: {panel.GetType().Name}, bounds={bounds}, loaded={panel.IsLoaded}, visible={panel.IsVisible}, lookup={resolution}, applied={(image == null ? "none" : Describe(image))}, screen={CapturePixel(.3)},{CapturePixel(.7)}");
            if (name == expected[0] && panel is MaterialTile)
            {
                // Export only this verified synthetic tile. Never export the window, address, or sidebar.
                var onlyTile = new DrawingVisual();
                using (var dc = onlyTile.RenderOpen())
                    dc.DrawRectangle(new VisualBrush(panel), null, new Rect(0, 0, 160, 160));
                var thumbnail = new RenderTargetBitmap(160, 160, 96, 96, PixelFormats.Pbgra32);
                thumbnail.Render(onlyTile);
                using var file = File.Create(capture + ".fixture-tile.png");
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(thumbnail));
                png.Save(file);
            }
        }

        static string Describe(BitmapSource image)
        {
            var rgb = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            string Pixel(int x)
            {
                var value = new byte[4];
                rgb.CopyPixels(new Int32Rect(x, rgb.PixelHeight / 2, 1, 1), value, 4, 0);
                return $"{value[2]:X2}{value[1]:X2}{value[0]:X2}{value[3]:X2}";
            }
            return $"{rgb.PixelWidth}x{rgb.PixelHeight} RGBA={Pixel(rgb.PixelWidth / 4)},{Pixel(rgb.PixelWidth * 3 / 4)}";
        }
    }

    void QueueScreenshot(string output)
    {
        var handle = new WindowInteropHelper(this).Handle;
        Native.SetWindowPos(handle, new IntPtr(1), 0, 0, 0, 0, 0x0013);
        // Allow Loaded, virtualized listing, and visible artwork callbacks to settle before capture.
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(100) };
        var deadline = Environment.TickCount64 + 30_000;
        int quietTicks = 0;
        timer.Tick += (_, _) =>
        {
            root.UpdateLayout();
            if (outsideViewport.Any(work => work.Element.IsLoaded && ItemIntersectsViewport(work.Element, work.Viewport)))
                ViewportChanged();
            if (viewportWork.Count != 0 || viewportWorkActive != 0 || viewportWorkDispatch != null)
                quietTicks = 0;
            else quietTicks++;
            if (quietTicks < 3 && Environment.TickCount64 < deadline) return;
            timer.Stop();
            try
            {
                root.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);
                var file = Path.GetFullPath(output);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using var target = File.Create(file);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                encoder.Save(target);
                if (Environment.GetCommandLineArgs().Contains("--capture-info"))
                    WriteScreenshotInfo(file, bitmap);
                Application.Current.Shutdown();
            }
            catch (Exception error) { Console.Error.WriteLine(error); Application.Current.Shutdown(1); }
        };
        timer.Start();
    }
}
