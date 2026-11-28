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
        var setup = AddAction("Set up BitLocker…");
        var recovery = AddAction("Recovery keys…");
        var addPassword = AddAction("Add recovery password…");
        var busy = false;
        var loaded = false;
        var request = new CancellationTokenSource();
        refresh.Click += (_, _) => _ = Reload(false);
        loadElevated.Click += (_, _) => _ = Reload(true);
        setup.Click += (_, _) => _ = OpenRecovery(setupMode: true, create: true);
        recovery.Click += (_, _) => _ = OpenRecovery(setupMode: false, create: false);
        addPassword.Click += (_, _) => _ = OpenRecovery(setupMode: false, create: true);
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
            setup.IsEnabled = available && CanSetUpBitLocker(drive!);
            recovery.IsEnabled = addPassword.IsEnabled = available && drive!.VolumeStatus != "FullyDecrypted";
            autoUnlock.Content = drive?.AutoUnlockEnabled == true ? "Disable auto-unlock" : "Enable auto-unlock";
            details.Text = drive == null || string.IsNullOrWhiteSpace(drive.Method) ? "" : $"Encryption method · {drive.Method}";
        }

        async Task OpenRecovery(bool setupMode, bool create)
        {
            if (busy || table.SelectedItem is not BitLockerDrive drive || !drive.Accessible ||
                (setupMode ? !CanSetUpBitLocker(drive) : drive.VolumeStatus == "FullyDecrypted")) return;
            if (create)
            {
                var title = setupMode ? "Prepare BitLocker setup" : "Prepare a recovery password";
                var message = setupMode
                    ? "Fylr will prepare a recovery password first. You can start encryption after saving the backup to a different drive."
                    : "Windows will create a recovery password if the selected drive does not already have one.";
                if (!ConfirmWindowsChange("Microsoft.BitLockerDriveEncryption", title, drive.MountPoint, message, "Prepare recovery password")) return;
            }
            busy = true;
            UpdateActions();
            var lifecycle = request;
            using var token = CancellationTokenSource.CreateLinkedTokenSource(lifecycle.Token);
            token.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                status.Text = $"Waiting for approved access to {drive.MountPoint}…";
                var keys = (await BitLockerRecovery.ReadPasswords(drive.MountPoint, create, token.Token))
                    .Where(key => key.VolumeId != Guid.Empty && key.ProtectorId != Guid.Empty &&
                        !string.IsNullOrEmpty(key.RecoveryPassword) && BitLockerRecovery.ValidPassword(key.RecoveryPassword)).ToArray();
                if (lifecycle.IsCancellationRequested) return;
                status.Text = keys.Length == 0 ? "Windows returned no numerical recovery passwords for this drive." : "";
                if (keys.Length == 0) return;
                var result = ShowBitLockerPasswordWindow(drive, keys, setupMode);
                if (result != null) status.Text = result;
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            {
                if (!lifecycle.IsCancellationRequested) status.Text = ManagementOperationFailure(error);
            }
            finally { busy = false; UpdateActions(); }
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

    static bool CanSetUpBitLocker(BitLockerDrive drive)
    {
        if (!drive.Accessible || drive.VolumeStatus != "FullyDecrypted") return false;
        if (drive.VolumeType == "OperatingSystem") return true;
        if (drive.VolumeType is not ("Data" or "FixedData")) return false;
        try { return new System.IO.DriveInfo(drive.MountPoint).DriveType == System.IO.DriveType.Fixed; }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException) { return false; }
    }

    string? ShowBitLockerPasswordWindow(BitLockerDrive drive, BitLockerRecovery.Password[] keys, bool setupMode)
    {
        var page = new StackPanel { Margin = new Thickness(20) };
        var heading = Text(drive.MountPoint + " · " + (setupMode ? "BitLocker setup" : "Recovery keys"), 20, Ink, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 0, 0, 10);
        page.Children.Add(heading);
        var instructions = ManagementStatus();
        instructions.Text = setupMode
            ? (drive.VolumeType == "OperatingSystem"
                ? "Save the recovery password to a different local drive. Windows will check your TPM on the next restart before encryption begins."
                : "Save the recovery password to a different local drive. Keep it available to unlock this data drive.")
            : "The password unlocks this drive. Save the text backup to a different local drive and keep it where only you can access it.";
        page.Children.Add(instructions);
        var choices = new ComboBox
        {
            ItemsSource = keys, DisplayMemberPath = nameof(BitLockerRecovery.Password.ProtectorId), SelectedIndex = 0,
            Margin = new Thickness(0, 10, 0, 8)
        };
        System.Windows.Automation.AutomationProperties.SetName(choices, "Recovery key identifier");
        page.Children.Add(choices);
        var password = new TextBox
        {
            IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono"),
            Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8), MinHeight = 36
        };
        System.Windows.Automation.AutomationProperties.SetName(password, "BitLocker recovery password");
        page.Children.Add(password);
        var status = ManagementStatus();
        page.Children.Add(status);
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        page.Children.Add(actions);
        var reveal = ManagementButton("Show password");
        var save = ManagementButton("Save backup…");
        var encrypt = ManagementButton("Start encryption");
        var close = ManagementButton("Close");
        actions.Children.Add(reveal);
        actions.Children.Add(save);
        actions.Children.Add(encrypt);
        actions.Children.Add(close);
        encrypt.Visibility = setupMode ? Visibility.Visible : Visibility.Collapsed;
        encrypt.IsEnabled = false;
        close.IsCancel = true;
        var dialog = Dialog(setupMode ? "Set up BitLocker" : "BitLocker recovery keys", page, 610, 310);
        dialog.SizeToContent = SizeToContent.Height;
        dialog.Icon = ControlPanelIcons.Create("Microsoft.BitLockerDriveEncryption");
        string? backup = null;
        string? outcome = null;
        var working = false;
        close.Click += (_, _) => dialog.Close();
        dialog.Closing += (_, args) => args.Cancel = working;
        dialog.Closed += (_, _) => { password.Clear(); choices.ItemsSource = null; };
        choices.SelectionChanged += (_, _) =>
        {
            backup = null;
            encrypt.IsEnabled = false;
            status.Text = "";
            HidePassword();
        };
        reveal.Click += (_, _) =>
        {
            if (password.Visibility == Visibility.Visible) { HidePassword(); return; }
            if (choices.SelectedItem is not BitLockerRecovery.Password key) return;
            password.Text = key.RecoveryPassword;
            password.Visibility = Visibility.Visible;
            reveal.Content = "Hide password";
        };
        save.Click += (_, _) =>
        {
            if (choices.SelectedItem is not BitLockerRecovery.Password key) return;
            var folder = ChoosePickerPath("Choose a BitLocker recovery backup folder", null, [], owner: dialog);
            if (folder == null) return;
            try
            {
                backup = BitLockerRecovery.SavePassword(key, drive.MountPoint, folder);
                status.Text = "Backup saved to " + backup;
                encrypt.IsEnabled = setupMode;
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error) || error is ArgumentException)
            {
                status.Text = "The backup could not be saved. Choose a writable folder on another local drive and a location without an existing backup of this key.";
            }
        };
        encrypt.Click += async (_, _) =>
        {
            if (!setupMode || working || backup == null || choices.SelectedItem is not BitLockerRecovery.Password key) return;
            working = true;
            choices.IsEnabled = reveal.IsEnabled = save.IsEnabled = close.IsEnabled = encrypt.IsEnabled = false;
            HidePassword();
            using var token = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try
            {
                if (!BitLockerRecovery.BackupMatches(key, backup))
                {
                    status.Text = "The saved backup is missing or has changed. Save it again before starting encryption.";
                    backup = null;
                    return;
                }
                status.Text = "Waiting for Windows administrator approval…";
                var result = await BitLockerRecovery.Encrypt(drive.MountPoint, key, drive.VolumeType == "OperatingSystem", token.Token);
                if (result.Code == 0)
                {
                    outcome = result.RestartRequired ? "BitLocker setup is ready. Restart Windows when you are ready to run the hardware test."
                        : "Windows accepted the BitLocker encryption request.";
                }
                else status.Text = $"Windows rejected BitLocker setup (0x{result.Code:X8}). The saved recovery backup is still available.";
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            {
                status.Text = ManagementOperationFailure(error);
            }
            finally
            {
                working = false;
                choices.IsEnabled = reveal.IsEnabled = save.IsEnabled = close.IsEnabled = true;
                encrypt.IsEnabled = backup != null;
            }
            if (outcome != null) dialog.Close();
        };
        dialog.ShowDialog();
        return outcome;

        void HidePassword()
        {
            password.Clear();
            password.Visibility = Visibility.Collapsed;
            reveal.Content = "Show password";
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
