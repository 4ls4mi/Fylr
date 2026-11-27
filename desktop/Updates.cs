using System;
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
    string updateStatus = $"Fylr {UpdateChannel.CurrentVersion.ToString(3)}";
    double? updatePercent;
    bool updateBusy;
    bool updateInstalling;
    bool trayExitRequested;
    bool sessionEnding;
    MenuItem? updateMenuAction;
    TextBlock? updateMenuStatus;
    ProgressBar? updateMenuProgress;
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
        menu.Items.Add(MenuAction("Appearance and settings", () => Navigate(Settings), null, "\uE713"));
        menu.Items.Add(new Separator());
        var automatic = new MenuItem { Header = "Update automatically", IsCheckable = true, IsChecked = prefs.AutomaticUpdates, StaysOpenOnClick = true };
        automatic.IsEnabled = updateChannel != null && InstalledForUpdates;
        automatic.Click += (_, _) =>
        {
            prefs.AutomaticUpdates = automatic.IsChecked;
            if (automatic.IsChecked) prefs.LastUpdateAttempt = "";
            Save();
            if (automatic.IsChecked) _ = CheckForUpdates(false);
            RefreshUpdateControls();
        };
        menu.Items.Add(automatic);
        var keepInTray = new MenuItem { Header = "Keep Fylr in the system tray on close", IsCheckable = true, IsChecked = prefs.KeepInTray, StaysOpenOnClick = true };
        keepInTray.Click += (_, _) => { prefs.KeepInTray = keepInTray.IsChecked; Save(); };
        menu.Items.Add(keepInTray);
        updateMenuAction = MenuAction("Check for updates", () => _ = RunUpdateAction(), null, "\uE895");
        updateMenuAction.StaysOpenOnClick = true;
        menu.Items.Add(updateMenuAction);
        updateMenuStatus = Text(updateStatus, 12, Muted);
        AutomationProperties.SetLiveSetting(updateMenuStatus, AutomationLiveSetting.Polite);
        updateMenuProgress = new ProgressBar
        {
            Minimum = 0, Maximum = 100, Height = 7, Width = 220, Foreground = Violet,
            Background = BrushOf("#443C4C77"), BorderThickness = new Thickness(0), Margin = new Thickness(0, 7, 0, 1)
        };
        AutomationProperties.SetName(updateMenuProgress, "Update download progress");
        var progressPane = new StackPanel { Margin = new Thickness(14, 4, 14, 9), IsHitTestVisible = false };
        progressPane.Children.Add(updateMenuStatus);
        progressPane.Children.Add(updateMenuProgress);
        menu.Items.Add(progressPane);
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction("Send to system tray", MoveToTray, null, "\uE73F"));
        RefreshUpdateControls();
        return button;
    }

    void StartUpdates()
    {
        if (updateChannel == null || !InstalledForUpdates) return;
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
        if (!updateInstalling && readyInstaller != null) DeleteUpdateInstaller(readyInstaller);
    }

    void MoveToTray()
    {
        if (trayIcon == null) SendToTray();
        Hide();
        if (prefs.AutomaticUpdates && readyInstaller != null) BeginUpdateInstall("tray");
    }

    void OnUpdateWindowClosing(object? sender, CancelEventArgs e)
    {
        if (visualTest || updateInstalling || sessionEnding) return;
        if (prefs.KeepInTray && !trayExitRequested)
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(MoveToTray);
            return;
        }
        if (prefs.AutomaticUpdates && readyInstaller != null) BeginUpdateInstall("none", closeWindow: false);
    }

    void ExitFromTray()
    {
        trayExitRequested = true;
        Close();
    }

    async Task CheckForUpdates(bool userRequested)
    {
        if (updateChannel == null || !InstalledForUpdates || updateBusy || updateInstalling || updateLifetime.IsCancellationRequested)
            return;
        if (readyInstaller != null)
        {
            if (prefs.AutomaticUpdates && !IsVisible) BeginUpdateInstall("tray");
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
            else if (prefs.AutomaticUpdates)
                await DownloadUpdate(availableRelease);
            else
                SetUpdateStatus($"Update {version} is available.");
        }
        catch (Exception ex) when (UpdateFailure(ex))
        {
            if (!updateLifetime.IsCancellationRequested)
                SetUpdateStatus(ex is HttpRequestException or OperationCanceledException ? "Could not reach the update service." : "Could not verify the update.");
        }
        finally
        {
            updateBusy = false;
            RefreshUpdateControls();
        }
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
        finally { updateBusy = false; RefreshUpdateControls(); }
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
            SetUpdateStatus(prefs.AutomaticUpdates && IsVisible ? "Update ready. It will install when you close Fylr." : "Update downloaded and verified.", 100);
            if (prefs.AutomaticUpdates && !IsVisible) BeginUpdateInstall("tray");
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
            if (closeWindow) Close();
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

    void RefreshUpdateControls()
    {
        var enabled = updateChannel != null && InstalledForUpdates;
        var message = updateChannel == null ? "This build has no update channel." :
            !InstalledForUpdates ? "Install Fylr to use automatic updates." : updateStatus;
        var action = readyInstaller != null ? "Install update now" : availableRelease != null ? "Download update" : "Check for updates";
        if (updateMenuStatus != null) updateMenuStatus.Text = message;
        if (updateMenuProgress != null)
        {
            updateMenuProgress.Visibility = updatePercent.HasValue ? Visibility.Visible : Visibility.Collapsed;
            updateMenuProgress.Value = updatePercent.GetValueOrDefault();
        }
        if (updateMenuAction != null)
        {
            updateMenuAction.Header = action;
            updateMenuAction.IsEnabled = enabled && !updateBusy && !updateInstalling;
        }
        if (trayUpdateStatus != null) trayUpdateStatus.Text = message;
        if (trayUpdateAction != null)
        {
            trayUpdateAction.Text = action;
            trayUpdateAction.Enabled = enabled && !updateBusy && !updateInstalling;
        }
    }
}
