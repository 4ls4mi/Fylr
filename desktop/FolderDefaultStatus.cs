using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    static string FolderLauncher => Path.Combine(InstallBin, "Fylr.exe");
    bool CanManageWindowsReplacement => !visualTest && browserSession != null && InstalledForUpdates;

    Border? folderDefaultBanner;
    CheckBox? windowsReplacementSwitch;
    TextBlock? windowsReplacementStatus;

    static bool IsWindowsReplacementError(Exception error) =>
        WindowsManagementQuery.ExpectedFailure(error) || error is COMException;

    void OpenWindowsReplacementSettings()
    {
        activeSettingsSection = "integrations";
        settingsSearchQuery = "";
        if (Location == Settings) RenderContent();
        else Navigate(Settings);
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
        const string label = "Use Fylr for Windows replacements";
        var toggle = new CheckBox { Content = label, Padding = new Thickness(5, 0, 0, 0) };
        AutomationProperties.SetName(toggle, label);
        toggle.Click += async (_, _) => await ChangeWindowsReplacement(toggle.IsChecked == true);
        windowsReplacementSwitch = toggle;

        var status = Text("", 12, Muted);
        status.TextWrapping = TextWrapping.Wrap;
        status.TextTrimming = TextTrimming.None;
        status.Margin = new Thickness(5, 5, 0, 9);
        windowsReplacementStatus = status;

        var help = Text("Covers folders, drives, This PC, supported File Explorer and Control Panel Start shortcuts, the Desktop Recycle Bin, Network Connections, Open and Save dialogs, Ctrl+Alt+E, and Task Manager. Windows may ask for administrator approval to change Task Manager. Keep Fylr running for file dialogs.", 12, Muted);
        help.TextWrapping = TextWrapping.Wrap;
        help.TextTrimming = TextTrimming.None;
        help.Margin = new Thickness(5, 0, 0, 10);

        var chooseFileTypes = Capsule("\uE713", "Windows defaults for ZIP and library files", () =>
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
        chooseFileTypes.ToolTip = "Windows manages default apps for individual file types.";

        var options = new StackPanel();
        options.Children.Add(toggle);
        options.Children.Add(status);
        options.Children.Add(help);
        options.Children.Add(chooseFileTypes);
        RefreshWindowsReplacement();
        return SettingCard("Windows replacement", "Switch supported Windows entry points to Fylr together.", options);
    }

    sealed record ReplacementStep(string Name, Func<bool, bool> Matches, Action<bool> Change,
        Func<bool>? IsAvailable = null, Func<Action>? CaptureRollback = null);

    ReplacementStep[] WindowsReplacementSteps(BrowserSession session) =>
    [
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
            }, CaptureRollback: session.CaptureDirectDialogsRollback),
        new("file-picker detection",
            enabled => session.KeepsRunningForFileDialogs == enabled,
            enabled =>
            {
                if (!session.SetOpenDialogsEnabled(enabled)) throw new IOException(session.FileDialogStatus);
            })
    ];

    void RefreshWindowsReplacement()
    {
        if (!CanManageWindowsReplacement || browserSession is not { } session)
        {
            if (windowsReplacementSwitch != null) windowsReplacementSwitch.IsEnabled = false;
            if (windowsReplacementStatus != null) windowsReplacementStatus.Text = "Run the installed copy of Fylr to change Windows replacements.";
            return;
        }

        if (windowsReplacementSwitch != null) windowsReplacementSwitch.IsEnabled = !session.WindowsReplacementChangeInProgress;
        if (session.WindowsReplacementChangeInProgress)
        {
            if (windowsReplacementStatus != null) windowsReplacementStatus.Text = "Updating Windows replacements…";
            return;
        }

        try
        {
            var steps = WindowsReplacementSteps(session);
            var unavailable = steps.Where(step => step.IsAvailable?.Invoke() == false).Select(step => step.Name).ToArray();
            var taskManager = TaskManagerReplacement.IsEnabled(FolderLauncher);
            var active = taskManager && steps.All(step => unavailable.Contains(step.Name) || step.Matches(true));
            var any = TaskManagerReplacement.HasRegistration(FolderLauncher) || steps.Any(step => !step.Matches(false));
            var requested = prefs.WindowsReplacementEnabled ?? FolderAssociation.WantsIntegration(FolderLauncher);
            if (windowsReplacementSwitch != null) windowsReplacementSwitch.IsChecked = active ? true : any || requested ? null : false;
            if (windowsReplacementStatus != null)
                windowsReplacementStatus.Text = active
                    ? unavailable.Length == 0 ? "Windows replacements are on."
                        : "Windows replacements are on. Unavailable on this PC: " + string.Join(", ", unavailable) + "."
                    : any || requested ? "Some replacements are active or need repair. Switch off to restore Windows, then switch on to enable all available replacements."
                    : "Windows replacements are off.";
            if (folderDefaultBanner != null)
                folderDefaultBanner.Visibility = requested && !active ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception error) when (IsWindowsReplacementError(error))
        {
            if (windowsReplacementSwitch != null) windowsReplacementSwitch.IsChecked = prefs.WindowsReplacementEnabled;
            if (windowsReplacementStatus != null) windowsReplacementStatus.Text = "Windows could not report the current replacements. " + error.Message;
        }
    }

    async Task ChangeWindowsReplacement(bool enabled)
    {
        if (!CanManageWindowsReplacement || browserSession is not { } session || !session.BeginWindowsReplacementChange())
            return;

        var attempted = new Stack<(string Name, Action Restore)>();
        try
        {
            ApplyToBrowsers(window => window.RefreshWindowsReplacement());
            if (enabled && TaskManagerReplacement.IsOccupiedByAnotherApp(FolderLauncher))
                throw new IOException("Another application already replaces Windows Task Manager.");
            foreach (var step in WindowsReplacementSteps(session))
            {
                if ((enabled && step.IsAvailable?.Invoke() == false) || step.Matches(enabled)) continue;
                var restore = step.CaptureRollback?.Invoke() ?? (() =>
                {
                    if (!step.Matches(!enabled)) step.Change(!enabled);
                    if (!step.Matches(!enabled)) throw new IOException("Windows could not restore " + step.Name + ".");
                });
                attempted.Push((step.Name, restore));
                step.Change(enabled);
                if (!step.Matches(enabled)) throw new IOException("Windows could not change " + step.Name + ".");
            }

            if (enabled ? !TaskManagerReplacement.IsEnabled(FolderLauncher) : TaskManagerReplacement.HasRegistration(FolderLauncher))
            {
                var exit = await RunNetworkPowerShell(TaskManagerReplacement.Script(enabled, FolderLauncher));
                var changed = enabled ? TaskManagerReplacement.IsEnabled(FolderLauncher) : !TaskManagerReplacement.HasRegistration(FolderLauncher);
                if (exit != 0 || !changed)
                    throw new IOException("Windows could not change Task Manager.");
            }

            prefs.WindowsReplacementEnabled = enabled;
            prefs.UseFylrForOpenDialogs = null;
            prefs.ReplaceWindowsFileDialogs = null;
            prefs.OpenDesktopRecycleBinInFylr = null;
            prefs.OpenNetworkConnectionsInFylr = null;
            try
            {
                WritePreferences(prefs);
                Notify(enabled ? "Windows replacements are on." : "Windows replacements are off.");
            }
            catch (Exception error) when (IsWindowsReplacementError(error))
            {
                session.QueuePreferencesSave();
                Notify("Windows replacements changed, but Fylr could not save the setting. " + error.Message);
            }
        }
        catch (Exception error) when (IsWindowsReplacementError(error))
        {
            var recoveryErrors = new List<string>();
            foreach (var (name, restore) in attempted)
            {
                try { restore(); }
                catch (Exception restoreError) when (IsWindowsReplacementError(restoreError)) { recoveryErrors.Add(name); }
            }
            Notify("Windows replacements could not be changed. " + error.Message +
                (recoveryErrors.Count == 0 ? "" : " Check these settings before trying again: " + string.Join(", ", recoveryErrors) + "."));
        }
        finally
        {
            session.EndWindowsReplacementChange();
            ApplyToBrowsers(window => window.RefreshWindowsReplacement());
        }
    }
}
