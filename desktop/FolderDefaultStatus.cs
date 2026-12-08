using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    static string FolderLauncher => Path.Combine(InstallBin, "Fylr.exe");
    bool CanManageWindowsReplacement => !visualTest && browserSession != null && InstalledForUpdates;

    Border? folderDefaultBanner;
    CheckBox? windowsReplacementSwitch;
    Button? windowsReplacementRestore;
    TextBlock? windowsReplacementStatus;

    static bool IsWindowsReplacementError(Exception error) => WindowsReplacement.ExpectedFailure(error);

    void OpenWindowsReplacementSettings()
    {
        if (standaloneTaskManager && browserSession is { } session)
        {
            session.OpenWindowsReplacementSettings();
            return;
        }
        activeSettingsSection = "integrations";
        settingsSearchQuery = "";
        if (Location == Settings) RenderContent();
        else Navigate(Settings);
    }

    sealed partial class BrowserSession
    {
        public string? WindowsReplacementFailure { get; set; }

        public void OpenWindowsReplacementSettings()
        {
            var browser = windows.LastOrDefault(window => !window.standaloneTaskManager && window.IsVisible);
            if (browser == null)
            {
                Open(new BrowserActivation(Settings, null, false));
                browser = windows.LastOrDefault(window => !window.standaloneTaskManager && window.IsVisible);
            }
            if (browser == null) return;
            browser.OpenWindowsReplacementSettings();
            browser.BringToFront();
        }
    }

    Border BuildFolderDefaultBanner()
    {
        var row = Horizontal();
        var action = Capsule("\uE713", "Open integration settings", OpenWindowsReplacementSettings);
        action.Margin = new Thickness(12, 0, 0, 0);
        action.VerticalAlignment = VerticalAlignment.Center;
        Put(row, action, Dock.Right);
        var icon = Glyph("\uE7BA", 16, Violet);
        icon.Margin = new Thickness(0, 0, 10, 0);
        Put(row, icon);
        var message = Text("Some Windows replacements need attention.", 13, Ink, FontWeights.SemiBold);
        message.TextWrapping = TextWrapping.Wrap;
        message.VerticalAlignment = VerticalAlignment.Center;
        Put(row, message);
        var banner = FrameSurface(row, "#2A2338", "#B0362847", 0, Box(18, 5));
        banner.BorderBrush = Edge;
        banner.BorderThickness = new Thickness(0, 0, 0, 1);
        banner.Visibility = Visibility.Collapsed;
        return folderDefaultBanner = banner;
    }

    void InitializeFolderDefaultStatus()
    {
        if (!CanManageWindowsReplacement) return;
        var monitor = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(20)
        };
        monitor.Tick += (_, _) => RefreshWindowsReplacement();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                RefreshWindowsReplacement();
                monitor.Start();
            }
            else monitor.Stop();
        };
        Activated += (_, _) => RefreshWindowsReplacement();
        Closed += (_, _) => monitor.Stop();
        RefreshWindowsReplacement();
    }

    Border FolderDefaultOptions()
    {
        var toggle = WindowsReplacement.CreateSwitch(ChangeWindowsReplacement);
        windowsReplacementSwitch = toggle;

        var status = Text("", 12, Muted);
        status.TextWrapping = TextWrapping.Wrap;
        status.TextTrimming = TextTrimming.None;
        status.Margin = new Thickness(5, 5, 0, 9);
        windowsReplacementStatus = status;

        var restore = Capsule("\uE777", WindowsReplacement.RestoreLabel, () => _ = ChangeWindowsReplacement(false));
        restore.HorizontalAlignment = HorizontalAlignment.Left;
        restore.Margin = new Thickness(5, 0, 0, 10);
        restore.Visibility = Visibility.Collapsed;
        windowsReplacementRestore = restore;

        var help = Text("Covers folders, drives, This PC, supported File Explorer and Control Panel Start shortcuts, Desktop Recycle Bin, Network Connections, compatible Open and Save dialogs, Win+E, Ctrl+Alt+E, and Task Manager. Keep Fylr running for Win+E and file dialogs. Windows asks for administrator approval when changing the Task Manager replacement.", 12, Muted);
        help.TextWrapping = TextWrapping.Wrap;
        help.TextTrimming = TextTrimming.None;
        help.Margin = new Thickness(5, 0, 0, 10);

        var fileDefaults = Text("Windows Default apps lets you choose Fylr for ZIP archives (.zip) and Windows library files (.library-ms). Use the switch above for folders, drives, and This PC.", 12, Muted);
        fileDefaults.TextWrapping = TextWrapping.Wrap;
        fileDefaults.TextTrimming = TextTrimming.None;
        fileDefaults.Margin = new Thickness(5, 2, 0, 6);

        var chooseFileTypes = Capsule("\uE713", "Open Fylr in Windows Default apps", () =>
        {
            try
            {
                WindowsDefaultApps.Register(FolderLauncher);
                ShellExecute(WindowsDefaultApps.SettingsUri);
            }
            catch (Exception error) when (IsWindowsReplacementError(error))
            { Notify("Windows could not open its file defaults. " + error.Message); }
        });
        chooseFileTypes.IsEnabled = CanManageWindowsReplacement;
        chooseFileTypes.HorizontalAlignment = HorizontalAlignment.Left;

        var options = new StackPanel();
        options.Children.Add(toggle);
        options.Children.Add(status);
        options.Children.Add(restore);
        options.Children.Add(help);
        options.Children.Add(fileDefaults);
        options.Children.Add(chooseFileTypes);
        RefreshWindowsReplacement();
        return SettingCard("Windows replacement", "Switch supported Windows entry points to Fylr together.", options);
    }

    WindowsReplacement CreateWindowsReplacement(BrowserSession session) => new([
        new("folders, drives and This PC",
            enabled => enabled ? FolderAssociation.IsEnabled(FolderLauncher) :
                !FolderAssociation.HasRegistration(FolderLauncher) && !FolderAssociation.WantsIntegration(FolderLauncher),
            enabled => FolderAssociation.SetEnabled(FolderLauncher, enabled),
            CaptureRollback: () => FolderAssociation.CaptureRollback(FolderLauncher)),
        new("Control Panel (Start)",
            enabled => ControlPanelStartShortcut.IsEnabled(FolderLauncher, DataDirectory) == enabled,
            enabled => ControlPanelStartShortcut.SetEnabled(FolderLauncher, DataDirectory, enabled),
            () => ControlPanelStartShortcut.IsAvailable(FolderLauncher, DataDirectory)),
        new("File Explorer (Start)",
            enabled => ControlPanelStartShortcut.IsExplorerEnabled(FolderLauncher, DataDirectory) == enabled,
            enabled => ControlPanelStartShortcut.SetExplorerEnabled(FolderLauncher, DataDirectory, enabled),
            () => ControlPanelStartShortcut.IsExplorerAvailable(FolderLauncher, DataDirectory)),
        new("Ctrl+Alt+E",
            enabled => ControlPanelStartShortcut.HasBrowserHotkey(FolderLauncher) == enabled,
            enabled => ControlPanelStartShortcut.SetBrowserHotkey(FolderLauncher, enabled),
            () => ControlPanelStartShortcut.IsBrowserHotkeyAvailable(FolderLauncher)),
        new("Win+E", enabled => session.WindowsExplorerShortcutRunning == enabled, session.SetWindowsExplorerShortcut),
        new("Desktop Recycle Bin",
            enabled => enabled ? ControlPanelStartShortcut.IsDesktopRecycleBinEnabled(FolderLauncher) : !ControlPanelStartShortcut.HasDesktopRecycleBinIntegration(FolderLauncher),
            enabled => ControlPanelStartShortcut.SetDesktopRecycleBin(FolderLauncher, DataDirectory, enabled),
            () => ControlPanelStartShortcut.IsDesktopRecycleBinAvailable(FolderLauncher)),
        new("Network Connections",
            enabled => enabled ? ControlPanelStartShortcut.IsNetworkConnectionsEnabled(FolderLauncher) : !ControlPanelStartShortcut.HasNetworkConnectionsIntegration(FolderLauncher),
            enabled => ControlPanelStartShortcut.SetNetworkConnections(FolderLauncher, enabled)),
        new("native file dialogs",
            enabled => enabled ? ShellDialogReplacement.IsEnabled(InstallBin) && session.DirectFileDialogsRunning
                : !ShellDialogReplacement.HasRegistration() && !session.DirectFileDialogsRunning,
            enabled =>
            {
                if (session.SetReplaceDialogsEnabled(enabled) is { } problem) throw new IOException(problem);
            }, CaptureRollback: session.CaptureDirectDialogsRollback)
    ],
    new(
        () => TaskManagerReplacement.IsEnabled(FolderLauncher),
        () => TaskManagerReplacement.HasRegistration(FolderLauncher),
        () => TaskManagerReplacement.IsOccupiedByAnotherApp(FolderLauncher),
        enabled => RunNetworkPowerShell(TaskManagerReplacement.Script(enabled, FolderLauncher))));

    void RefreshWindowsReplacement()
    {
        if (!CanManageWindowsReplacement || browserSession is not { } session)
        {
            if (windowsReplacementSwitch != null) windowsReplacementSwitch.IsEnabled = false;
            if (windowsReplacementRestore != null) windowsReplacementRestore.Visibility = Visibility.Collapsed;
            if (windowsReplacementStatus != null) windowsReplacementStatus.Text = "Run the installed copy of Fylr to change Windows replacements.";
            return;
        }

        if (windowsReplacementSwitch != null) windowsReplacementSwitch.IsEnabled = !session.WindowsReplacementChangeInProgress;
        if (windowsReplacementRestore != null) windowsReplacementRestore.IsEnabled = !session.WindowsReplacementChangeInProgress;
        if (session.WindowsReplacementChangeInProgress)
        {
            if (windowsReplacementStatus != null) windowsReplacementStatus.Text = "Updating Windows replacements…";
            return;
        }

        try
        {
            var requested = prefs.WindowsReplacementEnabled ?? FolderAssociation.WantsIntegration(FolderLauncher);
            var state = CreateWindowsReplacement(session).Inspect(requested);
            if (windowsReplacementSwitch != null) windowsReplacementSwitch.IsChecked = state.IsChecked;
            if (windowsReplacementRestore != null)
                windowsReplacementRestore.Visibility = state.IsChecked == null ? Visibility.Visible : Visibility.Collapsed;
            if (windowsReplacementStatus != null)
                windowsReplacementStatus.Text = session.WindowsReplacementFailure is { } failure
                    ? failure + Environment.NewLine + state.Message : state.Message;
            if (folderDefaultBanner != null)
                folderDefaultBanner.Visibility = state.NeedsAttention ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception error) when (IsWindowsReplacementError(error))
        {
            if (windowsReplacementSwitch != null) windowsReplacementSwitch.IsChecked = prefs.WindowsReplacementEnabled;
            if (windowsReplacementRestore != null)
                windowsReplacementRestore.Visibility = prefs.WindowsReplacementEnabled == null ? Visibility.Visible : Visibility.Collapsed;
            if (windowsReplacementStatus != null)
                windowsReplacementStatus.Text = session.WindowsReplacementFailure ??
                    "Windows could not report the current replacements. " + error.Message;
        }
    }

    async Task ChangeWindowsReplacement(bool enabled)
    {
        if (!CanManageWindowsReplacement || browserSession is not { } session || !session.BeginWindowsReplacementChange())
            return;

        try
        {
            session.WindowsReplacementFailure = null;
            ApplyToBrowsers(window => window.RefreshWindowsReplacement());
            var result = await CreateWindowsReplacement(session).Apply(enabled, prefs, WritePreferences);
            if (result.Applied && !result.Saved) session.QueuePreferencesSave();
            if (!result.Applied || !result.Saved) session.WindowsReplacementFailure = result.Message;
            Notify(result.Message);
        }
        finally
        {
            session.EndWindowsReplacementChange();
            ApplyToBrowsers(window => window.RefreshWindowsReplacement());
        }
    }
}
