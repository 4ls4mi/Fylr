using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    const string DonateUrl = "https://www.patreon.com/c/Alsamii";
    const double DonateCaptionWidth = 34;
    static readonly string InstallBin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Fylr", "bin");
    static readonly string UpdateCache = Path.Combine(DataDirectory, "updates");

    readonly CancellationTokenSource updateLifetime = new();
    readonly DispatcherTimer updatePoll = new() { Interval = TimeSpan.FromMinutes(30) };
    readonly DispatcherTimer automaticRestartTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    readonly UpdateChannel? updateChannel = UpdateChannel.Open();
    sealed record PreparedUpdate(FylrRelease Release, string Installer);
    FylrRelease? availableRelease;
    PreparedUpdate? preparedUpdate;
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

    bool AutomaticUpdateReady => prefs.AutomaticUpdates && preparedUpdate != null && !visualTest && !updateInstalling &&
        !sessionEnding && !updateLifetime.IsCancellationRequested;
    string UpdateRestartMode => browserSession?.UpdateRestartMode ?? (IsVisible ? "show" : trayIcon != null ? "tray" : "hidden");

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

    Button DonateCaptionButton()
    {
        var artwork = Glyph("\uEB51", 14, SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Muted);
        var button = ButtonFor(artwork, OpenDonationPage, "Donate on Patreon");
        button.Style = (Style)FindResource("FylrFrameButton");
        button.Width = DonateCaptionWidth;
        button.Height = 40;
        button.Padding = new Thickness(0);
        NeonChrome.SetSigned(button, false);
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        AutomationProperties.SetName(button, "Donate");
        AutomationProperties.SetAutomationId(button, "FylrDonateCaption");
        if (!FollowsWindowsAppearance && !SystemParameters.HighContrast)
            ActionHighlight.Apply(button, BrushOf("#D998AD"));
        return button;
    }

    FrameworkElement SupportSettingsOptions()
    {
        var button = Capsule("\uEB51", "Donate on Patreon", OpenDonationPage);
        AutomationProperties.SetAutomationId(button, "FylrDonate");
        button.HorizontalAlignment = HorizontalAlignment.Left;
        return button;
    }

    void OpenDonationPage()
    {
        try { Process.Start(new ProcessStartInfo(DonateUrl) { UseShellExecute = true })?.Dispose(); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        { Notify("Windows could not open the Patreon page."); }
    }

    StackPanel UpdateSettingsOptions()
    {
        var host = UpdateHost;
        var options = new StackPanel();
        var automatic = new CheckBox { Content = "Install updates and restart Fylr automatically", Padding = new Thickness(5, 0, 0, 0) };
        automatic.Click += (_, _) =>
        {
            prefs.AutomaticUpdates = automatic.IsChecked == true;
            if (prefs.AutomaticUpdates)
            {
                prefs.LastUpdateAttempt = "";
                if (host.automaticUpdateWindow) host.updateWindow?.Close();
            }
            Save();
            if (host.preparedUpdate != null)
            {
                host.ShowReadyUpdateStatus();
                host.TryInstallUpdateInBackground();
            }
            else host.RefreshUpdateControls();
            if (prefs.AutomaticUpdates && host.preparedUpdate == null && !host.updateBusy)
                _ = host.CheckForUpdates(false);
        };

        var backgroundInstallHelp = Text("Downloads new releases while Fylr is running. Installation and restart wait for active file operations and dialogs to finish.", 12, Muted);
        backgroundInstallHelp.Margin = new Thickness(5, 5, 0, 0);
        backgroundInstallHelp.TextWrapping = TextWrapping.Wrap;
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
        options.Children.Add(BuildUpdateNotificationChoice());
        options.Children.Add(status);
        options.Children.Add(progress);
        options.Children.Add(action);

        Action<string, string, bool> render = (message, nextAction, enabled) =>
        {
            automatic.IsEnabled = enabled && !host.updateInstalling;
            automatic.IsChecked = prefs.AutomaticUpdates;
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
        automaticRestartTimer.Tick += (_, _) => TryInstallUpdateInBackground();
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
        UpdateHost.TryInstallUpdateInBackground();
    }

    void TryInstallUpdateInBackground()
    {
        if (!AutomaticUpdateReady)
        {
            automaticRestartTimer.Stop();
            return;
        }
        if (!CanRestartForAnUpdate())
        {
            automaticRestartTimer.Start();
            return;
        }
        automaticRestartTimer.Stop();
        BeginUpdateInstall(UpdateRestartMode);
    }

    void ExitFylr()
    {
        if (browserSession?.KeepsRunningForFileDialogs == true) browserSession.Exit(this);
        else Close();
    }

    async Task CheckForUpdates(bool userRequested)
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
                SetUpdateStatus(ex is HttpRequestException or OperationCanceledException ?
                    "Could not reach the update service." : "Could not verify the update.",
                    preparedUpdate != null ? 100 : null);
        }
        finally { FinishUpdateOperation(); }
    }

    async Task RunUpdateAction()
    {
        if (updateBusy || updateInstalling) return;
        if (preparedUpdate != null)
        {
            if (CanSafelyRestart()) BeginUpdateInstall(UpdateRestartMode);
            else SetUpdateStatus("Finish the active file operations or dialogs before installing the update.", 100);
            return;
        }
        if (availableRelease == null)
        {
            await CheckForUpdates(true);
            return;
        }
        updateBusy = true;
        try { await DownloadUpdate(availableRelease); }
        finally { FinishUpdateOperation(); }
    }

    void FinishUpdateOperation()
    {
        updateBusy = false;
        if (updateCheckPending)
        {
            updateCheckPending = false;
            _ = CheckForUpdates(false);
            return;
        }
        RefreshUpdateControls();
        TryInstallUpdateInBackground();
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

    void BeginUpdateInstall(string restart)
    {
        if (preparedUpdate is not { } update || updateInstalling || updateLifetime.IsCancellationRequested) return;
        var installer = update.Installer;
        if (FileActionsPending)
        {
            SetUpdateStatus("Wait for the current file operations to finish before installing.", 100);
            return;
        }
        var preparedRestart = false;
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
            var restartArgument = browserSession?.PrepareUpdateRestart(restart) ?? restart;
            preparedRestart = restartArgument != restart;
            start.ArgumentList.Add(restartArgument);
            using var process = Process.Start(start) ?? throw new IOException("The installer process did not start.");
            updateInstalling = true;
            prefs.LastUpdateAttempt = update.Release.Version;
            Save();
            SetUpdateStatus("Installing the update…");
            if (browserSession != null) browserSession.Exit(this);
            else Close();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException)
        {
            if (preparedRestart && !updateInstalling) browserSession?.DiscardUpdateRestart();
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

    bool CanRestartForAnUpdate() => AutomaticUpdateReady && !updateBusy && !updateCheckPending && CanSafelyRestart();

    bool CanSafelyRestart()
    {
        if (Application.Current == null || browserSession?.CanAutomaticallyRestart == false || FileActionsPending ||
            Mouse.Captured != null) return false;
        // ShowDialog disables the native browser window. Modeless Fylr windows such as release notes can stay open.
        var modalOpen = Application.Current.Windows.OfType<FylrWindow>().Any(window => window.IsVisible &&
            PresentationSource.FromVisual(window) is HwndSource { Handle: var handle } && !IsWindowEnabled(handle));
        return !modalOpen && !AnotherInstalledFylrProcessIsOpen();
    }

    static bool AnotherInstalledFylrProcessIsOpen()
    {
        var launcher = Path.Combine(InstallBin, "Fylr.exe");
        var processes = Process.GetProcessesByName("Fylr");
        try
        {
            foreach (var process in processes)
            {
                if (process.Id == Environment.ProcessId || HiddenOpenDialog.IsRecoveryProcess(process.Id)) continue;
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

    void ShowReadyUpdateStatus() => SetUpdateStatus(prefs.AutomaticUpdates ?
        "Update ready. Fylr will restart automatically when it is safe to do so." :
        "Update downloaded and verified.", 100);

    void RefreshUpdateControls()
    {
        var enabled = updateChannel != null && InstalledForUpdates;
        var message = updateChannel == null ? "This build has no update channel." :
            !InstalledForUpdates ? "Install Fylr to use automatic updates." : updateStatus;
        var action = preparedUpdate != null ? "Install update now" : availableRelease != null ? "Download update" : "Check for updates";
        if (!AutomaticUpdateReady) automaticRestartTimer.Stop();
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
