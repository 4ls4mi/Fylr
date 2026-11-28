using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    static readonly string InstallBin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Fylr", "bin");
    static readonly string UpdateCache = Path.Combine(DataDirectory, "updates");
    const uint AutomaticUpdateIdleMilliseconds = 30_000;
    const int AutomaticUpdateRetryMilliseconds = 30_000;

    readonly CancellationTokenSource updateLifetime = new();
    readonly DispatcherTimer updatePoll = new() { Interval = TimeSpan.FromMinutes(30) };
    readonly DispatcherTimer automaticRestartTimer = new(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(3) };
    readonly UpdateChannel? updateChannel = UpdateChannel.Open();
    sealed record PreparedUpdate(FylrRelease Release, string Installer);
    FylrRelease? availableRelease;
    PreparedUpdate? preparedUpdate;
    long nextAutomaticUpdateCheck;
    string updateStatus = "";
    double? updatePercent;
    bool updateBusy;
    bool updateCheckPending;
    bool updateInstalling;
    bool sessionEnding;
    readonly HashSet<Action<string, string, bool>> refreshUpdateSettings = [];
    System.Windows.Forms.ToolStripMenuItem? trayUpdateStatus;
    System.Windows.Forms.ToolStripMenuItem? trayUpdateAction;

    static bool InstalledForUpdates => string.Equals(Environment.ProcessPath, Path.Combine(InstallBin, "Fylr.exe"), StringComparison.OrdinalIgnoreCase)
        && File.Exists(Path.Combine(InstallBin, "fylr-engine.exe"));

    bool AutomaticRestartEnabled => prefs.AutomaticUpdates && prefs.AutomaticallyRestartForUpdates;
    string UpdateRestartMode => IsVisible ? "show" : trayIcon != null ? "tray" : "hidden";

    Button BuildMainMenuButton()
    {
        var button = IconButton("\uE712", "Main menu", () => { });
        AutomationProperties.SetName(button, "Main menu");
        var menu = AcrylicMenu();
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.MinWidth = 270;
        button.ContextMenu = menu;
        button.Click += (_, _) => menu.IsOpen = true;
        menu.Items.Add(MenuAction("New window", () => OpenBrowserWindow(Home), null, "\uE8A7"));
        menu.Items.Add(MenuAction("Settings", OpenSettings, null, "\uE713"));
        menu.Items.Add(MenuAction("Updates", OpenUpdateWindow, null, "\uE895"));
        menu.Items.Add(MenuAction("Send to system tray", MoveToTray, null, "\uE73F"));
        var exit = MenuAction("Exit Fylr", ExitFylr, null, "\uE8BB");
        menu.Items.Add(exit);
        menu.Opened += (_, _) => exit.Visibility = browserSession?.KeepsRunningForFileDialogs == true ?
            Visibility.Visible : Visibility.Collapsed;
        return button;
    }

    StackPanel UpdateSettingsOptions()
    {
        var host = UpdateHost;
        var options = new StackPanel();
        var automatic = new CheckBox { Content = "Install updates in the background", Padding = new Thickness(5, 0, 0, 0) };
        var restart = new CheckBox
        {
            Content = "Restart Fylr automatically to finish updates",
            Padding = new Thickness(5, 0, 0, 0), Margin = new Thickness(0, 8, 0, 0)
        };
        automatic.Click += (_, _) =>
        {
            prefs.AutomaticUpdates = automatic.IsChecked == true;
            if (prefs.AutomaticUpdates) prefs.LastUpdateAttempt = "";
            else prefs.AutomaticallyRestartForUpdates = false;
            Save();
            if (host.preparedUpdate != null) host.ShowReadyUpdateStatus();
            else host.RefreshUpdateControls();
            if (prefs.AutomaticUpdates) _ = host.CheckForUpdates(false);
        };
        restart.Click += (_, _) =>
        {
            prefs.AutomaticallyRestartForUpdates = prefs.AutomaticUpdates && restart.IsChecked == true;
            host.nextAutomaticUpdateCheck = 0;
            Save();
            if (host.preparedUpdate != null) host.ShowReadyUpdateStatus();
            else host.RefreshUpdateControls();
        };

        var backgroundInstallHelp = Text("Downloads updates while Fylr is running and installs them when you close it or leave it running in the background.", 12, Muted);
        backgroundInstallHelp.Margin = new Thickness(5, 5, 0, 0);
        backgroundInstallHelp.TextWrapping = TextWrapping.Wrap;
        var automaticRestartHelp = Text("Waits for file operations and other Fylr dialogs to finish and for a single Fylr window to remain. A visible window restarts after 30 seconds of desktop inactivity.", 12, Muted);
        automaticRestartHelp.Margin = new Thickness(5, 5, 0, 0);
        automaticRestartHelp.TextWrapping = TextWrapping.Wrap;
        var status = Text("", 12, Muted);
        status.Margin = new Thickness(0, 9, 0, 0);
        status.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var progress = new ProgressBar
        {
            Minimum = 0, Maximum = 100, Height = 7, Margin = new Thickness(0, 7, 0, 0),
            Style = (Style)FindResource("FylrUpdateProgress")
        };
        AutomationProperties.SetName(progress, "Update download progress");
        var action = ButtonFor("Check for updates", () => _ = host.RunUpdateAction());
        action.HorizontalAlignment = HorizontalAlignment.Left;
        action.Margin = new Thickness(0, 11, 0, 0);
        action.Padding = Box(12, 6);
        action.Background = SurfaceBrush("#27233B", "#32282042");
        action.BorderBrush = ThemeBrush("#64585078");
        options.Children.Add(automatic);
        options.Children.Add(backgroundInstallHelp);
        options.Children.Add(restart);
        options.Children.Add(automaticRestartHelp);
        options.Children.Add(BuildUpdateNotificationChoice());
        options.Children.Add(status);
        options.Children.Add(progress);
        options.Children.Add(action);

        Action<string, string, bool> render = (message, nextAction, enabled) =>
        {
            automatic.IsEnabled = enabled && !host.updateInstalling;
            automatic.IsChecked = prefs.AutomaticUpdates;
            restart.IsEnabled = automatic.IsEnabled && prefs.AutomaticUpdates;
            restart.IsChecked = host.AutomaticRestartEnabled;
            status.Text = message;
            status.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            progress.Visibility = host.updatePercent.HasValue ? Visibility.Visible : Visibility.Collapsed;
            progress.Value = host.updatePercent.GetValueOrDefault();
            action.Content = nextAction;
            action.IsEnabled = enabled && !host.updateBusy && !host.updateInstalling;
        };
        void Attach()
        {
            host.refreshUpdateSettings.Add(render);
            host.RefreshUpdateControls();
        }
        options.Loaded += (_, _) => Attach();
        options.Unloaded += (_, _) => host.refreshUpdateSettings.Remove(render);
        if (visualTest) Attach();
        return options;
    }

    void StartUpdates()
    {
        if (updateChannel == null || !InstalledForUpdates || updateLifetime.IsCancellationRequested || updatePoll.IsEnabled) return;
        try
        {
            if (Directory.Exists(UpdateCache))
            {
                foreach (var old in Directory.EnumerateFiles(UpdateCache, "Fylr-*.exe"))
                    if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-1)) File.Delete(old);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        updatePoll.Tick += (_, _) => _ = CheckForUpdates(false);
        automaticRestartTimer.Tick += (_, _) => CheckAutomaticRestart();
        updatePoll.Start();
        _ = CheckForUpdates(false);
        _ = ListenForUpdates();
    }

    async Task ListenForUpdates()
    {
        try { await updateChannel!.Listen(() => CheckForUpdates(false), updateLifetime.Token); }
        catch (OperationCanceledException) when (updateLifetime.IsCancellationRequested) { }
    }

    void StopUpdates()
    {
        updatePoll.Stop();
        automaticRestartTimer.Stop();
        updateLifetime.Cancel();
        updateWindow?.Close();
        DismissCornerUpdate();
        CloseCornerUpdateNotification();
        DisposeDesktopUpdateNotification();
        if (!updateInstalling) ClearPreparedUpdate();
    }

    void MoveToTray()
    {
        if (browserSession?.TrayHost is { } existing && existing != this)
        {
            Notify("Fylr already has a window in the system tray.");
            return;
        }
        if (trayIcon == null) SendToTray();
        FlushPendingWindowLayout();
        updateWindow?.Close();
        Hide();
        TryInstallUpdateInBackground();
    }

    void TryInstallUpdateInBackground()
    {
        if (AutomaticRestartEnabled || browserSession?.CanInstallInBackground == false) return;
        if (!IsVisible && prefs.AutomaticUpdates && preparedUpdate != null && !FileActionsPending &&
            !updateBusy && !updateCheckPending && !updateLifetime.IsCancellationRequested)
            BeginUpdateInstall(UpdateRestartMode);
    }

    void OnUpdateWindowClosing(object? sender, CancelEventArgs e)
    {
        if (visualTest || updateInstalling || sessionEnding || joinedIntoAnotherWindow ||
            browserSession?.CanInstallInBackground == false) return;
        if (prefs.AutomaticUpdates && preparedUpdate != null && !FileActionsPending && !updateBusy && !updateCheckPending)
            BeginUpdateInstall(browserSession?.KeepsRunningForFileDialogs == true ? "hidden" : "none", closeWindow: false);
    }

    void ExitFylr()
    {
        if (browserSession?.KeepsRunningForFileDialogs == true) browserSession.Exit(this);
        else Close();
    }

    async Task CheckForUpdates(bool userRequested, bool restartWhenIdle = false)
    {
        if (updateChannel == null || !InstalledForUpdates || updateInstalling || updateLifetime.IsCancellationRequested)
            return;
        if (updateBusy)
        {
            if (!userRequested) updateCheckPending = true;
            return;
        }
        updateBusy = true;
        if (userRequested) SetUpdateStatus("Checking for updates…");
        else RefreshUpdateControls();
        bool releaseChecked = false;
        try
        {
            var latest = await updateChannel.Latest(updateLifetime.Token);
            if (latest != null && availableRelease != null && Version.Parse(latest.Version) < Version.Parse(availableRelease.Version))
                throw new InvalidDataException("The update feed returned an older release.");
            availableRelease = latest;
            if (preparedUpdate != null && !MatchesPreparedUpdate(preparedUpdate.Release, availableRelease)) ClearPreparedUpdate();
            if (availableRelease == null)
            {
                SetUpdateStatus($"Fylr {UpdateChannel.CurrentVersion.ToString(3)} is up to date.");
                return;
            }
            releaseChecked = true;
            if (preparedUpdate != null)
            {
                ShowReadyUpdateStatus();
                return;
            }
            var version = availableRelease.Version;
            if (prefs.LastUpdateAttempt == version)
                SetUpdateStatus($"Update {version} did not finish. Select Download to retry.");
            else
                SetUpdateStatus($"Update {version} is available.");
            if (!userRequested) NotifyAvailableUpdate();
            if (prefs.AutomaticUpdates && prefs.LastUpdateAttempt != version)
                await DownloadUpdate(availableRelease);
        }
        catch (Exception ex) when (UpdateFailure(ex))
        {
            if (!updateLifetime.IsCancellationRequested)
                SetUpdateStatus(restartWhenIdle && preparedUpdate != null ?
                    "Could not recheck the update. Fylr will retry automatically." :
                    ex is HttpRequestException or OperationCanceledException ? "Could not reach the update service." : "Could not verify the update.",
                    preparedUpdate != null ? 100 : null);
        }
        finally
        {
            if (FinishUpdateOperation())
            {
                if (restartWhenIdle && releaseChecked && CanRestartForAnUpdate()) BeginUpdateInstall(UpdateRestartMode);
                else TryInstallUpdateInBackground();
            }
        }
    }

    async Task RunUpdateAction()
    {
        if (updateBusy || updateInstalling) return;
        if (preparedUpdate != null)
        {
            BeginUpdateInstall(UpdateRestartMode);
            return;
        }
        if (availableRelease == null)
        {
            await CheckForUpdates(true);
            return;
        }
        updateBusy = true;
        try { await DownloadUpdate(availableRelease); }
        finally { if (FinishUpdateOperation()) TryInstallUpdateInBackground(); }
    }

    bool FinishUpdateOperation()
    {
        updateBusy = false;
        RefreshUpdateControls();
        if (!updateCheckPending) return true;
        updateCheckPending = false;
        _ = CheckForUpdates(false);
        return false;
    }

    async Task DownloadUpdate(FylrRelease release)
    {
        var file = Path.Combine(UpdateCache, $"Fylr-{release.Version}-{Guid.NewGuid():N}.exe");
        try
        {
            SetUpdateStatus($"Downloading {release.Version}… 0%", 0);
            Directory.CreateDirectory(UpdateCache);
            await updateChannel!.Download(release, file, value => SetUpdateStatus($"Downloading {release.Version}… {value:0}%", value), updateLifetime.Token);
            preparedUpdate = new(release, file);
            ShowReadyUpdateStatus();
        }
        catch (Exception ex) when (UpdateFailure(ex))
        {
            DeleteUpdateInstaller(file);
            if (!updateLifetime.IsCancellationRequested)
                SetUpdateStatus($"Update {release.Version} could not be downloaded or verified.");
        }
    }

    void BeginUpdateInstall(string restart, bool closeWindow = true)
    {
        if (preparedUpdate is not { } update || updateInstalling || updateLifetime.IsCancellationRequested) return;
        var installer = update.Installer;
        if (FileActionsPending)
        {
            SetUpdateStatus("Wait for the current file operations to finish before installing.", 100);
            return;
        }
        try
        {
            using var file = File.Open(installer, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length != update.Release.Size || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), update.Release.Sha256))
                throw new InvalidDataException("The downloaded installer changed before launch.");
            var start = new ProcessStartInfo(installer)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = UpdateCache
            };
            start.ArgumentList.Add("--update");
            start.ArgumentList.Add("--wait-pid");
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add("--restart");
            start.ArgumentList.Add(restart);
            using var process = Process.Start(start) ?? throw new IOException("The installer process did not start.");
            updateInstalling = true;
            prefs.LastUpdateAttempt = update.Release.Version;
            Save();
            SetUpdateStatus("Installing the update…");
            if (closeWindow)
            {
                if (browserSession != null) browserSession.Exit(this);
                else Close();
            }
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException)
        {
            ClearPreparedUpdate();
            SetUpdateStatus("Fylr could not start the update. Select Download to retry.");
        }
    }

    static bool UpdateFailure(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException
        or CryptographicException or JsonException or FormatException or InvalidOperationException
        or System.Collections.Generic.KeyNotFoundException or OperationCanceledException;

    static bool MatchesPreparedUpdate(FylrRelease prepared, FylrRelease? latest) =>
        latest != null && prepared.Version == latest.Version && prepared.Size == latest.Size &&
        CryptographicOperations.FixedTimeEquals(prepared.Sha256, latest.Sha256);

    void ClearPreparedUpdate()
    {
        if (preparedUpdate is not { } update) return;
        preparedUpdate = null;
        DeleteUpdateInstaller(update.Installer);
    }

    void CheckAutomaticRestart()
    {
        var now = Environment.TickCount64;
        if (now < nextAutomaticUpdateCheck || !CanRestartForAnUpdate()) return;
        nextAutomaticUpdateCheck = now + AutomaticUpdateRetryMilliseconds;
        _ = CheckForUpdates(false, restartWhenIdle: true);
    }

    bool CanRestartForAnUpdate()
    {
        if (!AutomaticRestartEnabled || preparedUpdate == null || visualTest || updateBusy || updateCheckPending ||
            updateInstalling || sessionEnding || updateLifetime.IsCancellationRequested) return false;
        if (Application.Current == null || browserSession?.CanInstallInBackground == false || FileActionsPending) return false;
        var otherDialogs = Application.Current.Windows.OfType<Window>().Any(window => window.IsVisible &&
            window is not FylrWindow && (window != updateWindow || !automaticUpdateWindow));
        return CanRestartAtIdle(IsVisible, otherDialogs,
            Mouse.Captured != null || Mouse.LeftButton == MouseButtonState.Pressed ||
            Mouse.RightButton == MouseButtonState.Pressed || Mouse.MiddleButton == MouseButtonState.Pressed, WindowsIdleMilliseconds()) &&
            !AnotherInstalledFylrProcessIsOpen();
    }

    static bool CanRestartAtIdle(bool visible, bool dialogOpen, bool pointerInUse, uint? idleMilliseconds) =>
        !dialogOpen && !pointerInUse && (!visible || idleMilliseconds >= AutomaticUpdateIdleMilliseconds);

    static bool AnotherInstalledFylrProcessIsOpen()
    {
        var launcher = Path.Combine(InstallBin, "Fylr.exe");
        var processes = Process.GetProcessesByName("Fylr");
        try
        {
            foreach (var process in processes)
            {
                if (process.Id == Environment.ProcessId) continue;
                try
                {
                    if (string.Equals(process.MainModule?.FileName, launcher, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { } // The process may have exited or belong to another Windows account.
            }
            return false;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    static uint? WindowsIdleMilliseconds()
    {
        var input = new LastWindowsInput { Size = (uint)Marshal.SizeOf<LastWindowsInput>() };
        if (!GetLastInputInfo(ref input)) return null;
        var delta = unchecked((uint)Environment.TickCount - input.Tick);
        // A last-input timestamp can briefly move forward when queued input is injected.
        return delta <= int.MaxValue ? delta : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LastWindowsInput { public uint Size; public uint Tick; }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetLastInputInfo(ref LastWindowsInput info);

    static void DeleteUpdateInstaller(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void SetUpdateStatus(string message, double? percent = null)
    {
        updateStatus = message;
        updatePercent = percent;
        RefreshUpdateControls();
    }

    void ShowReadyUpdateStatus() => SetUpdateStatus(AutomaticRestartEnabled ?
        "Update ready. Fylr will restart automatically when it is safe to do so." :
        prefs.AutomaticUpdates && IsVisible ? "Update ready. It will install when you close Fylr or send it to the tray." :
        "Update downloaded and verified.", 100);

    void RefreshUpdateControls()
    {
        var enabled = updateChannel != null && InstalledForUpdates;
        var message = updateChannel == null ? "This build has no update channel." :
            !InstalledForUpdates ? "Install Fylr to use automatic updates." : updateStatus;
        var action = preparedUpdate != null ? "Install update now" : availableRelease != null ? "Download update" : "Check for updates";
        if (enabled && AutomaticRestartEnabled && preparedUpdate != null && !updateInstalling && !updateLifetime.IsCancellationRequested)
            automaticRestartTimer.Start();
        else automaticRestartTimer.Stop();
        foreach (var refresh in refreshUpdateSettings) refresh(message, action, enabled);
        refreshUpdateWindow?.Invoke(message, action, enabled);
        var tray = browserSession?.TrayHost ?? this;
        if (tray.trayUpdateStatus != null)
            tray.trayUpdateStatus.Text = message.Length == 0 ? $"Fylr {UpdateChannel.CurrentVersion.ToString(3)}" : message;
        if (tray.trayUpdateAction != null)
        {
            tray.trayUpdateAction.Text = action;
            tray.trayUpdateAction.Enabled = enabled && !updateBusy && !updateInstalling;
        }
    }
}
