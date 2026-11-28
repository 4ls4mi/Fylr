using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    static readonly string InstallBin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Fylr", "bin");
    static readonly string UpdateCache = Path.Combine(DataDirectory, "updates");

    readonly CancellationTokenSource updateLifetime = new();
    readonly DispatcherTimer updatePoll = new() { Interval = TimeSpan.FromMinutes(30) };
    readonly UpdateChannel? updateChannel = UpdateChannel.Open();
    FylrRelease? availableRelease;
    string? readyInstaller;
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
        return button;
    }

    StackPanel UpdateSettingsOptions()
    {
        var host = UpdateHost;
        var options = new StackPanel();
        var automatic = new CheckBox { Content = "Install updates in the background", Padding = new Thickness(5, 0, 0, 0) };
        automatic.Click += (_, _) =>
        {
            prefs.AutomaticUpdates = automatic.IsChecked == true;
            if (prefs.AutomaticUpdates) prefs.LastUpdateAttempt = "";
            Save();
            if (host.readyInstaller != null) host.ShowReadyUpdateStatus();
            else host.RefreshUpdateControls();
            if (prefs.AutomaticUpdates) _ = host.CheckForUpdates(false);
        };

        var backgroundInstallHelp = Text("Downloads updates while Fylr is open and installs them when you close it or leave it in the tray.", 12, Muted);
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
            automatic.IsEnabled = enabled;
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
        if (updateChannel == null || !InstalledForUpdates || updateLifetime.IsCancellationRequested) return;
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
        updateLifetime.Cancel();
        updateWindow?.Close();
        DismissCornerUpdate();
        CloseCornerUpdateNotification();
        DisposeDesktopUpdateNotification();
        if (!updateInstalling && readyInstaller != null) DeleteUpdateInstaller(readyInstaller);
    }

    void MoveToTray()
    {
        if (browserSession?.TrayHost is { } existing && existing != this)
        {
            Notify("Fylr already has a window in the system tray.");
            return;
        }
        if (trayIcon == null) SendToTray();
        updateWindow?.Close();
        Hide();
        TryInstallUpdateFromTray();
    }

    void TryInstallUpdateFromTray()
    {
        if (browserSession?.CanInstallInBackground == false) return;
        if (!IsVisible && prefs.AutomaticUpdates && readyInstaller != null && !FileActionsPending &&
            !updateLifetime.IsCancellationRequested)
            BeginUpdateInstall("tray");
    }

    void OnUpdateWindowClosing(object? sender, CancelEventArgs e)
    {
        if (visualTest || updateInstalling || sessionEnding || joinedIntoAnotherWindow ||
            browserSession?.CanInstallInBackground == false) return;
        if (prefs.AutomaticUpdates && readyInstaller != null && !FileActionsPending)
            BeginUpdateInstall("none", closeWindow: false);
    }

    void ExitFromTray() => Close();

    async Task CheckForUpdates(bool userRequested)
    {
        if (updateChannel == null || !InstalledForUpdates || updateInstalling || updateLifetime.IsCancellationRequested)
            return;
        if (updateBusy)
        {
            if (!userRequested) updateCheckPending = true;
            return;
        }
        if (readyInstaller != null)
        {
            TryInstallUpdateFromTray();
            return;
        }
        updateBusy = true;
        if (userRequested) SetUpdateStatus("Checking for updates…");
        else RefreshUpdateControls();
        try
        {
            availableRelease = await updateChannel.Latest(updateLifetime.Token);
            if (availableRelease == null)
            {
                SetUpdateStatus($"Fylr {UpdateChannel.CurrentVersion.ToString(3)} is up to date.");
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
                SetUpdateStatus(ex is HttpRequestException or OperationCanceledException ? "Could not reach the update service." : "Could not verify the update.");
        }
        finally { FinishUpdateOperation(); }
    }

    async Task RunUpdateAction()
    {
        if (updateBusy || updateInstalling) return;
        if (readyInstaller != null)
        {
            BeginUpdateInstall(IsVisible ? "show" : "tray");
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
        RefreshUpdateControls();
        if (!updateCheckPending) return;
        updateCheckPending = false;
        _ = CheckForUpdates(false);
    }

    async Task DownloadUpdate(FylrRelease release)
    {
        var file = Path.Combine(UpdateCache, $"Fylr-{release.Version}-{Guid.NewGuid():N}.exe");
        try
        {
            SetUpdateStatus($"Downloading {release.Version}… 0%", 0);
            Directory.CreateDirectory(UpdateCache);
            await updateChannel!.Download(release, file, value => SetUpdateStatus($"Downloading {release.Version}… {value:0}%", value), updateLifetime.Token);
            readyInstaller = file;
            ShowReadyUpdateStatus();
            TryInstallUpdateFromTray();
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
        var installer = readyInstaller;
        if (installer == null || availableRelease == null || updateInstalling) return;
        if (FileActionsPending)
        {
            SetUpdateStatus("Wait for the current file operations to finish before installing.", 100);
            return;
        }
        try
        {
            using (var file = File.OpenRead(installer))
            {
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), availableRelease.Sha256))
                    throw new InvalidDataException("The downloaded installer changed before launch.");
            }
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
            prefs.LastUpdateAttempt = availableRelease.Version;
            Save();
            SetUpdateStatus("Installing the update…");
            if (closeWindow)
            {
                if (browserSession != null) browserSession.CloseForUpdate(this);
                else Close();
            }
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException)
        {
            readyInstaller = null;
            DeleteUpdateInstaller(installer);
            SetUpdateStatus("Fylr could not start the update. Select Download to retry.");
        }
    }

    static bool UpdateFailure(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException
        or CryptographicException or JsonException or FormatException or InvalidOperationException
        or System.Collections.Generic.KeyNotFoundException or OperationCanceledException;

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

    void ShowReadyUpdateStatus() => SetUpdateStatus(
        prefs.AutomaticUpdates && IsVisible ? "Update ready. It will install when you close Fylr or send it to the tray." : "Update downloaded and verified.", 100);

    void RefreshUpdateControls()
    {
        var enabled = updateChannel != null && InstalledForUpdates;
        var message = updateChannel == null ? "This build has no update channel." :
            !InstalledForUpdates ? "Install Fylr to use automatic updates." : updateStatus;
        var action = readyInstaller != null ? "Install update now" : availableRelease != null ? "Download update" : "Check for updates";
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
