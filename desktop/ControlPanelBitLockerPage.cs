using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed record BitLockerDrive(string MountPoint, string VolumeType, string VolumeStatus, string ProtectionStatus,
        string LockStatus, string Method, int Percentage, bool AutoUnlockEnabled)
    {
        public string Encryption => $"{ManagementLabel(VolumeStatus)} · {Percentage:N0}%";
        public string Protection => ManagementLabel(ProtectionStatus);
        public string Access => ManagementLabel(LockStatus);
        public string DriveType => ManagementLabel(VolumeType);
        public string AutoUnlock => VolumeType == "OperatingSystem" ? "—" : AutoUnlockEnabled ? "On" : "Off";

        public bool Accessible => LockStatus == "Unlocked" && ValidDriveLetter(MountPoint);
        public bool Converting => VolumeStatus is "EncryptionInProgress" or "DecryptionInProgress";
        public bool Paused => VolumeStatus is "EncryptionPaused" or "DecryptionPaused";
        public bool Encrypted => VolumeStatus == "FullyEncrypted";
    }

    FrameworkElement BuildBitLockerApplet()
    {
        var layout = new DockPanel();
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        var refreshControls = new WrapPanel();
        var actionControls = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var status = ManagementStatus();
        var details = ManagementStatus();
        var refresh = ManagementButton("Refresh");
        var loadElevated = ManagementButton("Read with administrator approval");
        refreshControls.Children.Add(refresh);
        refreshControls.Children.Add(loadElevated);
        top.Children.Add(refreshControls);
        top.Children.Add(actionControls);
        top.Children.Add(status);
        top.Children.Add(details);
        var table = ManagementTable("BitLocker drives",
            ("Drive", nameof(BitLockerDrive.MountPoint), 85), ("Type", nameof(BitLockerDrive.DriveType), 155),
            ("Encryption", nameof(BitLockerDrive.Encryption), 240), ("Protection", nameof(BitLockerDrive.Protection), 135),
            ("Lock status", nameof(BitLockerDrive.Access), 150), ("Auto-unlock", nameof(BitLockerDrive.AutoUnlock), 120));
        layout.Children.Add(table);

        var suspend = AddAction("Suspend protection");
        var protect = AddAction("Resume protection");
        var pause = AddAction("Pause conversion");
        var resume = AddAction("Resume conversion");
        var autoUnlock = AddAction("Change auto-unlock");
        var decrypt = AddAction("Turn off BitLocker");
        var busy = false;
        var loaded = false;
        var request = new CancellationTokenSource();
        refresh.Click += (_, _) => _ = Reload(false);
        loadElevated.Click += (_, _) => _ = Reload(true);
        suspend.Click += (_, _) => _ = Run(row => ["-protectors", "-disable", row.MountPoint, "-rebootcount", "1"], "Suspend protection",
            row => $"Suspend protection for {row.MountPoint} until the next restart? Windows will temporarily make the encryption key accessible.");
        protect.Click += (_, _) => _ = Run(row => ["-protectors", "-enable", row.MountPoint]);
        pause.Click += (_, _) => _ = Run(row => ["-pause", row.MountPoint]);
        resume.Click += (_, _) => _ = Run(row => ["-resume", row.MountPoint]);
        autoUnlock.Click += (_, _) => _ = Run(row => ["-autounlock", row.AutoUnlockEnabled ? "-disable" : "-enable", row.MountPoint], "Change auto-unlock",
            row => row.AutoUnlockEnabled ? $"Require a separate unlock for {row.MountPoint}?" :
                $"Automatically unlock {row.MountPoint} when Windows unlocks the system drive?");
        decrypt.Click += (_, _) => _ = Run(row => ["-off", row.MountPoint], "Turn off BitLocker",
            row => $"Turn off BitLocker on {row.MountPoint}? Windows will decrypt the drive. Its files will become readable without BitLocker protection.");
        layout.Loaded += (_, _) =>
        {
            if (request.IsCancellationRequested) { request.Dispose(); request = new(); }
            if (!loaded) _ = Reload(false);
        };
        layout.Unloaded += (_, _) => request.Cancel();
        table.SelectionChanged += (_, _) => UpdateActions();
        UpdateActions();
        return layout;

        Button AddAction(string name)
        {
            var button = ManagementButton(name);
            actionControls.Children.Add(button);
            return button;
        }

        void UpdateActions()
        {
            var drive = table.SelectedItem as BitLockerDrive;
            var available = !busy && drive?.Accessible == true;
            refresh.IsEnabled = loadElevated.IsEnabled = !busy;
            suspend.IsEnabled = available && drive!.Encrypted && drive.ProtectionStatus == "On";
            protect.IsEnabled = available && drive!.Encrypted && drive.ProtectionStatus == "Off";
            pause.IsEnabled = available && drive!.Converting;
            resume.IsEnabled = available && drive!.Paused;
            decrypt.IsEnabled = available && (drive!.Encrypted || drive.VolumeStatus is "EncryptionInProgress" or "EncryptionPaused");
            autoUnlock.IsEnabled = available && drive!.Encrypted && drive.VolumeType is "Data" or "FixedData";
            autoUnlock.Content = drive?.AutoUnlockEnabled == true ? "Disable auto-unlock" : "Enable auto-unlock";
            details.Text = drive == null || string.IsNullOrWhiteSpace(drive.Method) ? "" : $"Encryption method · {drive.Method}";
        }

        async Task Reload(bool elevated, string? result = null)
        {
            if (busy) return;
            busy = true;
            UpdateActions();
            var lifecycle = request;
            status.Text = "Reading BitLocker volumes…";
            using var token = CancellationTokenSource.CreateLinkedTokenSource(lifecycle.Token);
            token.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                var selected = (table.SelectedItem as BitLockerDrive)?.MountPoint;
                var drives = (await WindowsManagementQuery.Read<BitLockerDrive>(WindowsManagementInventory.BitLocker, elevated, token.Token))
                    .Where(row => !string.IsNullOrWhiteSpace(row.MountPoint)).OrderBy(row => row.MountPoint, StringComparer.OrdinalIgnoreCase).ToArray();
                if (lifecycle.IsCancellationRequested) return;
                table.ItemsSource = drives;
                table.SelectedItem = drives.FirstOrDefault(row => row.MountPoint == selected);
                loaded = true;
                status.Text = result ?? (drives.Length == 0 ? "Windows reported no BitLocker volumes with drive letters." : $"{drives.Length:N0} BitLocker volumes");
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            {
                if (!lifecycle.IsCancellationRequested) status.Text = ManagementReadFailure(error, elevated, result);
            }
            finally
            {
                busy = false;
                UpdateActions();
                if (!loaded && !ReferenceEquals(request, lifecycle) && layout.IsLoaded) _ = Reload(false);
            }
        }

        async Task Run(Func<BitLockerDrive, string[]> command, string? action = null, Func<BitLockerDrive, string>? prompt = null)
        {
            if (busy || table.SelectedItem is not BitLockerDrive drive || !drive.Accessible) return;
            if (action != null && prompt != null &&
                !ConfirmWindowsChange("Microsoft.BitLockerDriveEncryption", "BitLocker Drive Encryption", drive.MountPoint, prompt(drive), action)) return;
            busy = true;
            UpdateActions();
            status.Text = $"Waiting for Windows to update {drive.MountPoint}…";
            string? result = null;
            try
            {
                var exit = await WindowsManagementQuery.RunApprovedTool("manage-bde.exe", command(drive));
                result = WindowsManagementResult(exit, "Windows accepted the BitLocker change.");
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            {
                status.Text = ManagementOperationFailure(error);
            }
            finally { busy = false; UpdateActions(); }
            if (result != null && !request.IsCancellationRequested) await Reload(false, result);
        }
    }

    static bool ValidDriveLetter(string value) => value.Length == 2 && char.IsAsciiLetter(value[0]) && value[1] == ':';

    static string ManagementLabel(string value) => value switch
    {
        "FullyEncrypted" => "Fully encrypted",
        "FullyDecrypted" => "Fully decrypted",
        "EncryptionInProgress" => "Encrypting",
        "DecryptionInProgress" => "Decrypting",
        "EncryptionPaused" => "Encryption paused",
        "DecryptionPaused" => "Decryption paused",
        "OperatingSystem" => "Operating system",
        "FixedData" => "Fixed data",
        "RemovableData" => "Removable data",
        _ => value
    };
}
