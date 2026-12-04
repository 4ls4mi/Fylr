using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Setup
{
    static readonly string LocalData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string InstallRoot = Path.Combine(LocalData, "Programs", "Fylr");
    static readonly string DataRoot = Path.Combine(LocalData, "Fylr");
    static readonly string Bin = Path.Combine(InstallRoot, "bin");
    static readonly string Launcher = Path.Combine(Bin, "Fylr.exe");
    static readonly string Uninstaller = Path.Combine(InstallRoot, "Uninstall Fylr.exe");
    static readonly string DesktopLink = ShortcutPath(Environment.SpecialFolder.DesktopDirectory);
    static readonly string StartLink = ShortcutPath(Environment.SpecialFolder.Programs);
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Fylr";
    const string DesktopRuntimeUrl = "https://dotnet.microsoft.com/en-us/download/dotnet/10.0";

    sealed class IntegrationChoices
    {
        internal bool? Startup, Folders, ControlPanel, Explorer, Hotkey;
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length != 0 && args[0] == "--update") return RunUpdate(args);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            int parentId;
            if (args.Length == 4 && args[0] == "--uninstall-worker" && int.TryParse(args[2], out parentId)
                && Path.GetFileName(Application.ExecutablePath).StartsWith("Fylr Uninstall ", StringComparison.Ordinal)
                && string.Equals(Path.GetDirectoryName(Application.ExecutablePath), Path.GetDirectoryName(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
            {
                try { using (var parent = Process.GetProcessById(parentId)) parent.WaitForExit(); }
                catch (ArgumentException) { }
                UninstallWithLock(args[1] == "delete", InstallerLanguage.BestMatch(args[3]));
                return 0;
            }
            if ((args.Length == 1 && args[0] == "--uninstall") ||
                string.Equals(Application.ExecutablePath, Uninstaller, StringComparison.OrdinalIgnoreCase))
                ShowUninstall();
            else
                ShowSetup();
            return 0;
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "Fylr", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    static int RunUpdate(string[] args)
    {
        int parentId;
        string restart;
        if (args.Length != 5 || args[1] != "--wait-pid" || !int.TryParse(args[2], out parentId) || parentId <= 0 ||
            args[3] != "--restart" || !TryUpdateRestartArguments(args[4], out restart)) return 2;
        bool closed = false;
        try
        {
            WithLock(delegate
            {
                CheckInstallPaths();
                if (!File.Exists(Launcher)) throw new IOException("Fylr must already be installed before updating.");
                if (!HasDesktopRuntime()) throw new IOException("The .NET 10 Desktop Runtime was not found.");
                WaitForLauncher(parentId);
                closed = true;
                for (int attempt = 0; attempt < 20 && IsFylrRunning(); attempt++) Thread.Sleep(150);
                Version installed;
                Version update;
                if (!Version.TryParse(SetupVersion(), out update)) throw new FormatException("Invalid Fylr setup version.");
                var marker = Path.Combine(Bin, "version.txt");
                if (File.Exists(marker) && Version.TryParse(File.ReadAllText(marker).Trim(), out installed) && update <= installed) return;
                Install(null, null, null, null);
            }, 10000);
            if (restart != null) Open(Launcher, restart);
            return 0;
        }
        catch (Exception error)
        {
            WriteUpdateFailure(error);
            if (restart != null && closed && File.Exists(Launcher))
                try { if (!IsFylrRunning()) Open(Launcher, restart); }
                catch (Exception restartError) { WriteUpdateFailure(restartError); }
            return 1;
        }
    }

    static bool TryUpdateRestartArguments(string mode, out string restart)
    {
        restart = null;
        if (mode == "none") return true;
        if (mode == "resume-show" || mode == "resume-tray" || mode == "resume-hidden")
        {
            restart = "--resume-update --" + mode.Substring("resume-".Length);
            return true;
        }
        if (mode != "show" && mode != "tray" && mode != "hidden") return false;
        restart = "--" + mode;
        return true;
    }

    static void WaitForLauncher(int parentId)
    {
        Process parent;
        try { parent = Process.GetProcessById(parentId); }
        catch (ArgumentException) { return; }
        using (parent)
        {
            string image;
            try { image = parent.MainModule.FileName; }
            catch (InvalidOperationException) { return; }
            catch (System.ComponentModel.Win32Exception)
            {
                if (parent.HasExited) return;
                throw;
            }
            if (!string.Equals(image, Launcher, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The update request did not come from the installed copy of Fylr.");
            if (!parent.WaitForExit(30000)) throw new IOException("Fylr did not exit before the update timed out.");
        }
    }

    static string SetupVersion()
    {
        return ((AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
            Assembly.GetExecutingAssembly(), typeof(AssemblyInformationalVersionAttribute))).InformationalVersion;
    }

    static void WriteUpdateFailure(Exception error)
    {
        try
        {
            Directory.CreateDirectory(DataRoot);
            File.WriteAllText(Path.Combine(DataRoot, "update-install-error.log"), DateTimeOffset.Now.ToString("O") + Environment.NewLine + error);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void ShowSetup()
    {
        string launchArguments = null;
        bool taskbar = false;
        bool freshCompletion = false;
        bool installed = HasExistingInstallation();
        var language = ReadInstallLanguage();
        using (var dialog = Dialog(188))
        {
            var picker = LanguagePicker(dialog, language);
            var desktop = Option(dialog, 124, installed && OwnsShortcut(DesktopLink), 42);
            var start = Option(dialog, 168, !installed || OwnsShortcut(StartLink), 42);
            var startup = IntegrationOption(dialog, 212, InstallerText.StartAtSignIn, installed,
                ReadIntegration(() => Fylr.WindowsStartupIntegration.IsAvailable(Launcher)),
                () => Fylr.WindowsStartupIntegration.IsEnabled(Launcher));
            var folderDefault = IntegrationOption(dialog, 256, InstallerText.DefaultFileManager, installed, true,
                () => Fylr.FolderAssociation.WantsIntegration(Launcher));
            var controlPanel = IntegrationOption(dialog, 300, InstallerText.StartControlPanel, installed,
                Fylr.ControlPanelStartShortcut.IsAvailable(Launcher, DataRoot),
                () => Fylr.ControlPanelStartShortcut.IsEnabled(Launcher, DataRoot));
            var explorer = IntegrationOption(dialog, 344, InstallerText.StartFileExplorer, installed,
                Fylr.ControlPanelStartShortcut.IsExplorerAvailable(Launcher, DataRoot),
                () => Fylr.ControlPanelStartShortcut.IsExplorerEnabled(Launcher, DataRoot));
            var hotkey = IntegrationOption(dialog, 388, InstallerText.BrowserHotkey, installed,
                Fylr.ControlPanelStartShortcut.IsBrowserHotkeyAvailable(Launcher),
                () => Fylr.ControlPanelStartShortcut.HasBrowserHotkey(Launcher));
            var pin = Option(dialog, 432, false, 42);
            var open = Option(dialog, 124, false, 42);
            var hiddenStartupHelp = new Label { Bounds = new Rectangle(24, 169, 552, 46) };
            dialog.Controls.Add(hiddenStartupHelp);
            var integration = new[] { startup, folderDefault, controlPanel, explorer, hotkey };
            var initial = integration.Select(option => option.Checked).ToArray();
            var warning = new Label { Bounds = new Rectangle(24, 226, 552, 220) };
            dialog.Controls.Add(warning);
            var install = ActionButton(dialog);
            bool finished = false;
            InstallerText[] missed = new InstallerText[0];
            Action localize = delegate
            {
                LocalizeDialog(dialog, language, finished ? InstallerText.Installed : InstallerText.Install);
                desktop.Text = language[InstallerText.DesktopShortcut];
                start.Text = language[InstallerText.StartShortcut];
                pin.Text = language[InstallerText.TaskbarHelp];
                open.Text = language[InstallerText.OpenAfterSetup];
                LocalizeButton(dialog, install, language[finished ? InstallerText.Finish : InstallerText.Install]);
                desktop.Visible = start.Visible = pin.Visible =
                    picker.Visible = dialog.Controls["LanguageLabel"].Visible = !finished;
                foreach (var option in integration)
                {
                    option.Text = language[(InstallerText)option.Tag] +
                        (option.Enabled ? "" : " (" + language[InstallerText.IntegrationUnavailable] + ")");
                    option.Visible = !finished;
                }
                open.Visible = finished;
                hiddenStartupHelp.Visible = finished && freshCompletion;
                hiddenStartupHelp.Text = language[InstallerText.StartHiddenAfterSetupHelp];
                warning.Visible = finished && missed.Length > 0;
                warning.Text = warning.Visible ? language[InstallerText.IntegrationIncomplete] + Environment.NewLine + Environment.NewLine +
                    string.Join(Environment.NewLine, missed.Select(item => language[item])) : "";
                ((Control)dialog.CancelButton).Enabled = !finished;
            };
            localize();
            picker.SelectionChangeCommitted += delegate { language = (InstallerLanguage)picker.SelectedItem; localize(); };
            install.Click += delegate
            {
                if (finished)
                {
                    dialog.DialogResult = DialogResult.OK;
                    return;
                }
                TryAction(dialog, language, delegate
                {
                    if (!HasDesktopRuntime())
                    {
                        if (MessageBox.Show(dialog, language[InstallerText.DesktopRuntime], dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2, language.DialogDirection) == DialogResult.Yes)
                            Open(DesktopRuntimeUrl, "");
                        return;
                    }
                    WithLock(delegate
                    {
                        var existing = HasExistingInstallation();
                        var choices = new IntegrationChoices
                        {
                            Startup = IntegrationChange(existing, startup.Enabled, initial[0], startup.Checked),
                            Folders = IntegrationChange(existing, folderDefault.Enabled, initial[1], folderDefault.Checked),
                            ControlPanel = IntegrationChange(existing, controlPanel.Enabled, initial[2], controlPanel.Checked),
                            Explorer = IntegrationChange(existing, explorer.Enabled, initial[3], explorer.Checked),
                            Hotkey = IntegrationChange(existing, hotkey.Enabled, initial[4], hotkey.Checked)
                        };
                        missed = Install(desktop.Checked, start.Checked || pin.Checked, choices, language);
                        freshCompletion = !existing;
                        if (freshCompletion)
                        {
                            try { SeedPreferences(DataRoot); }
                            catch (Exception error)
                            {
                                if (!IsIntegrationError(error)) throw;
                                missed = missed.Concat(new[] { InstallerText.InitialPreferences }).ToArray();
                            }
                        }
                    });
                    taskbar = pin.Checked;
                    open.Checked = !freshCompletion;
                    finished = true;
                    localize();
                    install.Focus();
                });
            };
            dialog.FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (finished)
                {
                    launchArguments = FinishLaunchArguments(open.Checked, freshCompletion);
                    dialog.DialogResult = DialogResult.OK;
                }
            };
            dialog.ShowDialog();
            if (dialog.DialogResult != DialogResult.OK) return;
        }
        if (taskbar)
        {
            MessageBox.Show(language[InstallerText.PinInstructions], "Fylr · Win+S", MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, language.DialogDirection);
        }
        if (launchArguments != null) Open(Launcher, launchArguments);
    }

    static string FinishLaunchArguments(bool open, bool fresh)
    {
        return open ? "--show" : fresh ? "--hidden" : null;
    }

    static void SeedPreferences(string dataDirectory)
    {
        var path = Path.Combine(dataDirectory, "preferences.json");
        if (File.Exists(path)) return;
        RequireRealDirectory(dataDirectory);
        Directory.CreateDirectory(dataDirectory);
        var staging = Path.Combine(dataDirectory, "preferences-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var defaults = typeof(Setup).Assembly.GetManifestResourceStream("default-preferences.json"))
            {
                if (defaults == null) throw new IOException("Fylr Setup could not find its initial preferences.");
                using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    defaults.CopyTo(output);
                    output.Flush(true);
                }
            }
            try { File.Move(staging, path); }
            catch (IOException) { if (!File.Exists(path)) throw; }
        }
        finally { TryDelete(staging); }
    }

    static bool HasExistingInstallation()
    {
        if (File.Exists(Launcher) || File.Exists(Uninstaller) || File.Exists(Path.Combine(Bin, "version.txt"))) return true;
        return ReadIntegration(delegate
        {
            using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
                return key != null && string.Equals(key.GetValue("InstallLocation") as string, InstallRoot, StringComparison.OrdinalIgnoreCase);
        });
    }

    static bool ReadIntegration(Func<bool> read)
    {
        try { return read(); }
        catch (Exception error)
        {
            if (!IsIntegrationError(error)) throw;
            return false;
        }
    }

    static bool IsIntegrationError(Exception error)
    {
        return error is IOException || error is UnauthorizedAccessException || error is System.Security.SecurityException ||
            error is COMException || error is System.ComponentModel.Win32Exception;
    }

    static bool? IntegrationChange(bool existing, bool available, bool initial, bool selected)
    {
        return available && (!existing || selected != initial) ? (bool?)selected : null;
    }

    static CheckBox IntegrationOption(Form dialog, int y, InstallerText text, bool installed, bool available, Func<bool> isEnabled)
    {
        var option = Option(dialog, y, available && (!installed || ReadIntegration(isEnabled)), 42);
        option.Name = text.ToString();
        option.Tag = text;
        option.Enabled = available;
        return option;
    }

    static InstallerLanguage ReadInstallLanguage()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
        {
            return InstallerLanguage.BestMatch(key == null ? null : key.GetValue("InstallerLanguage") as string, CultureInfo.CurrentUICulture.Name);
        }
    }

    static void ShowUninstall()
    {
        var language = ReadInstallLanguage();
        bool removeData;
        using (var dialog = Dialog())
        {
            var picker = LanguagePicker(dialog, language);
            var delete = Option(dialog, 124, false);
            var uninstall = ActionButton(dialog);
            Action localize = delegate
            {
                LocalizeDialog(dialog, language, InstallerText.Uninstall);
                delete.Text = language[InstallerText.DeleteData];
                LocalizeButton(dialog, uninstall, language[InstallerText.Uninstall]);
            };
            localize();
            picker.SelectionChangeCommitted += delegate { language = (InstallerLanguage)picker.SelectedItem; localize(); };
            uninstall.DialogResult = DialogResult.OK;
            if (dialog.ShowDialog() != DialogResult.OK) return;
            removeData = delete.Checked;
        }
        var worker = Path.Combine(Path.GetTempPath(), "Fylr Uninstall " + Guid.NewGuid().ToString("N") + ".exe");
        File.Copy(Application.ExecutablePath, worker);
        var process = Process.Start(new ProcessStartInfo(worker, "--uninstall-worker " + (removeData ? "delete" : "keep") + " " + Process.GetCurrentProcess().Id + " " + language.Culture)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath()
        });
        if (process != null) process.Dispose();
    }

    // Fylr can take over the Windows Task Manager through an Image File Execution Options value in HKLM. Removing Fylr
    // must remove it, or taskmgr.exe would point at a program that no longer exists. HKLM needs one approval.
    static void RemoveTaskManagerReplacement()
    {
        const string key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe";
        try
        {
            using (var options = Registry.LocalMachine.OpenSubKey(key))
            {
                var debugger = options == null ? null : options.GetValue("Debugger") as string;
                if (debugger == null || debugger.IndexOf("--taskmgr", StringComparison.OrdinalIgnoreCase) < 0) return;
            }
            var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var start = new ProcessStartInfo(powershell,
                "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"Remove-ItemProperty 'HKLM:\\" + key + "' -Name Debugger -ErrorAction SilentlyContinue\"")
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            using (var process = Process.Start(start))
            {
                if (process != null) process.WaitForExit(30000);
            }
        }
        catch (Exception)
        {
            // Declining the approval leaves the value in place; Fylr's Settings page can still remove it before uninstalling.
        }
    }

    static void UninstallWithLock(bool removeData, InstallerLanguage language)
    {
        try
        {
            WithLock(delegate
            {
                CheckInstallPaths();
                RequireFylrClosed();
                RemoveTaskManagerReplacement();
                Fylr.ControlPanelStartShortcut.SetEnabled(Launcher, DataRoot, false);
                Fylr.ControlPanelStartShortcut.SetExplorerEnabled(Launcher, DataRoot, false);
                Fylr.ControlPanelStartShortcut.SetBrowserHotkey(Launcher, false);
                Fylr.ControlPanelStartShortcut.SetDesktopRecycleBin(Launcher, DataRoot, false);
                Fylr.ControlPanelStartShortcut.SetNetworkConnections(Launcher, false);
                Fylr.FolderAssociation.SetEnabled(Launcher, false);
                Fylr.WindowsStartupIntegration.SetEnabled(Launcher, false);
                Fylr.WindowsDefaultApps.Unregister(Launcher);
                Fylr.ShellDialogReplacement.Disable();
                LegacyBrowserBridge.Unregister(DataRoot);
                RemoveDirectory(Bin);
                UpdateShortcut(DesktopLink, false);
                UpdateShortcut(StartLink, false);
                if (removeData)
                {
                    RemoveDirectory(DataRoot);
                    foreach (var directory in Directory.GetDirectories(InstallRoot)) RemoveDirectory(directory);
                    foreach (var file in Directory.GetFiles(InstallRoot))
                        if (!string.Equals(file, Uninstaller, StringComparison.OrdinalIgnoreCase)) File.Delete(file);
                }
                File.Delete(Uninstaller);
                if (Directory.Exists(InstallRoot) && !Directory.EnumerateFileSystemEntries(InstallRoot).Any())
                    Directory.Delete(InstallRoot);
                Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            });
            MessageBox.Show(language[InstallerText.Uninstalled], "Fylr", MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, language.DialogDirection);
        }
        catch (Exception error)
        {
            ShowError(null, language, error);
        }
        finally
        {
            // Open a separate process so Windows releases the worker executable before deletion.
            var parent = Process.GetCurrentProcess().Id;
            var cleanup = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                Arguments = "-NoProfile -NonInteractive -Command \"Wait-Process -Id " + parent +
                    " -ErrorAction SilentlyContinue; Remove-Item -LiteralPath $env:FYLR_UNINSTALL_WORKER -ErrorAction SilentlyContinue\""
            };
            cleanup.EnvironmentVariables["FYLR_UNINSTALL_WORKER"] = Application.ExecutablePath;
            using (var process = Process.Start(cleanup)) { }
        }
    }

    static InstallerText[] Install(bool? desktop, bool? start, IntegrationChoices integration, InstallerLanguage language)
    {
        CheckInstallPaths();
        RequireFylrClosed();
        Directory.CreateDirectory(InstallRoot);
        var staging = Path.Combine(InstallRoot, "staging-" + Guid.NewGuid().ToString("N"));
        var backup = Path.Combine(InstallRoot, "backup-" + Guid.NewGuid().ToString("N"));
        var stagingUninstaller = staging + ".exe";
        var backupUninstaller = backup + ".exe";
        bool swappedBin = false;
        bool filesSwapped = false;
        bool swappedUninstaller = false;
        try
        {
            if (desktop == true) RequireShortcutAvailable(DesktopLink);
            if (start == true) RequireShortcutAvailable(StartLink);
            ExtractPayload(staging);
            File.Copy(Application.ExecutablePath, stagingUninstaller);
            bool folderMoved = false;
            if (Directory.Exists(Bin))
            {
                try { Directory.Move(Bin, backup); folderMoved = true; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (folderMoved || !Directory.Exists(Bin))
            {
                Directory.Move(staging, Bin);
            }
            else
            {
                // Windows will not rename a folder that a running program uses as its working directory (a program
                // started from an older Fylr can). Its files are not locked, so replace them one by one instead.
                SwapBinFiles(staging, backup);
                filesSwapped = true;
            }
            swappedBin = true;
            if (File.Exists(Uninstaller)) File.Replace(stagingUninstaller, Uninstaller, backupUninstaller);
            else File.Move(stagingUninstaller, Uninstaller);
            swappedUninstaller = true;
            if (desktop.HasValue) UpdateShortcut(DesktopLink, desktop.Value);
            if (start.HasValue) UpdateShortcut(StartLink, start.Value);
            using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                if (language != null || key.GetValue("UninstallString") == null)
                {
                    key.SetValue("DisplayName", "Fylr");
                    key.SetValue("InstallLocation", InstallRoot);
                    key.SetValue("DisplayIcon", Launcher);
                    key.SetValue("UninstallString", Quote(Uninstaller) + " --uninstall");
                    key.SetValue("NoModify", 1);
                    key.SetValue("NoRepair", 1);
                    if (language != null) key.SetValue("InstallerLanguage", language.Culture);
                }
                key.SetValue("DisplayVersion", SetupVersion());
            }
        }
        catch
        {
            if (swappedUninstaller)
            {
                if (File.Exists(backupUninstaller)) File.Replace(backupUninstaller, Uninstaller, null);
                else File.Delete(Uninstaller);
            }
            if (swappedBin)
            {
                if (filesSwapped) UndoFileSwap(backup);
                else Directory.Move(Bin, staging);
            }
            if (!filesSwapped && Directory.Exists(backup)) Directory.Move(backup, Bin);
            TryDelete(staging);
            TryDelete(stagingUninstaller);
            throw;
        }
        TryDelete(staging);
        TryDelete(stagingUninstaller);
        TryDelete(backup);
        TryDelete(backupUninstaller);
        LegacyBrowserBridge.Unregister(DataRoot);
        var missed = new List<InstallerText>();
        if (integration == null || !integration.Folders.HasValue)
        {
            try { Fylr.FolderAssociation.Upgrade(Launcher); }
            catch (Exception error) { if (!IsIntegrationError(error)) throw; }
        }
        var startup = integration == null ? null : integration.Startup;
        if (!startup.HasValue && ReadIntegration(() => Fylr.WindowsStartupIntegration.IsEnabled(Launcher)))
            startup = true;
        ApplyIntegration(startup, InstallerText.StartAtSignIn, missed,
            enabled => Fylr.WindowsStartupIntegration.SetEnabled(Launcher, enabled),
            () => Fylr.WindowsStartupIntegration.IsEnabled(Launcher));
        if (integration != null)
        {
            ApplyIntegration(integration.Folders, InstallerText.DefaultFileManager, missed,
                enabled => Fylr.FolderAssociation.SetEnabled(Launcher, enabled),
                () => Fylr.FolderAssociation.IsEnabled(Launcher));
            ApplyIntegration(integration.ControlPanel, InstallerText.StartControlPanel, missed,
                enabled => Fylr.ControlPanelStartShortcut.SetEnabled(Launcher, DataRoot, enabled),
                () => Fylr.ControlPanelStartShortcut.IsEnabled(Launcher, DataRoot));
            ApplyIntegration(integration.Explorer, InstallerText.StartFileExplorer, missed,
                enabled => Fylr.ControlPanelStartShortcut.SetExplorerEnabled(Launcher, DataRoot, enabled),
                () => Fylr.ControlPanelStartShortcut.IsExplorerEnabled(Launcher, DataRoot));
            ApplyIntegration(integration.Hotkey, InstallerText.BrowserHotkey, missed,
                enabled => Fylr.ControlPanelStartShortcut.SetBrowserHotkey(Launcher, enabled),
                () => Fylr.ControlPanelStartShortcut.HasBrowserHotkey(Launcher));
        }
        try { Fylr.WindowsDefaultApps.Register(Launcher); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        return missed.ToArray();
    }

    static void SwapBinFiles(string staging, string backup)
    {
        Directory.CreateDirectory(backup);
        var saved = new List<string>();
        var placed = new List<string>();
        try
        {
            foreach (var file in Directory.GetFiles(Bin))
            {
                var name = Path.GetFileName(file);
                File.Move(file, Path.Combine(backup, name));
                saved.Add(name);
            }
            foreach (var file in Directory.GetFiles(staging))
            {
                var name = Path.GetFileName(file);
                File.Move(file, Path.Combine(Bin, name));
                placed.Add(name);
            }
        }
        catch
        {
            foreach (var name in placed) TryDelete(Path.Combine(Bin, name));
            foreach (var name in saved) File.Move(Path.Combine(backup, name), Path.Combine(Bin, name));
            TryDelete(backup);
            throw;
        }
    }

    static void UndoFileSwap(string backup)
    {
        foreach (var file in Directory.GetFiles(Bin)) File.Delete(file);
        foreach (var file in Directory.GetFiles(backup)) File.Move(file, Path.Combine(Bin, Path.GetFileName(file)));
        TryDelete(backup);
    }

    static void ApplyIntegration(bool? choice, InstallerText name, List<InstallerText> missed, Action<bool> change, Func<bool> read)
    {
        if (!choice.HasValue) return;
        try
        {
            change(choice.Value);
            if (read() != choice.Value) missed.Add(name);
        }
        catch (Exception error)
        {
            if (!IsIntegrationError(error)) throw;
            missed.Add(name);
        }
    }

    static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) RemoveDirectory(path);
            else File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void ExtractPayload(string destination)
    {
        Directory.CreateDirectory(destination);
        using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Fylr.zip"))
        using (var archive = new ZipArchive(resource, ZipArchiveMode.Read))
        {
            foreach (var file in new[] {
                "Fylr.exe", "fylr-engine.exe", "Fylr.Desktop.dll", "Fylr.Desktop.deps.json", "Fylr.Desktop.runtimeconfig.json",
                "WinDivert.dll", "WinDivert64.sys", "WinDivert-LICENSE.txt", "fylrdlg.dll", "fylrdlg32.dll"
            })
            {
                var entry = archive.GetEntry(file);
                if (entry == null) throw new InvalidDataException("The Fylr installer is missing " + file + ".");
                entry.ExtractToFile(Path.Combine(destination, file));
            }
        }
        File.WriteAllText(Path.Combine(destination, "version.txt"), SetupVersion());
    }

    static void CheckInstallPaths()
    {
        RequireRealDirectory(Path.GetDirectoryName(InstallRoot));
        RequireRealDirectory(InstallRoot);
        RequireRealDirectory(Bin);
        if (File.Exists(Uninstaller) && (File.GetAttributes(Uninstaller) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Fylr Setup can’t replace a linked uninstaller.");
    }

    static void RequireRealDirectory(string path)
    {
        if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Fylr Setup can’t use a linked installation folder.");
    }

    static void RemoveDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
        {
            foreach (var directory in Directory.GetDirectories(path)) RemoveDirectory(directory);
            foreach (var file in Directory.GetFiles(path)) File.Delete(file);
        }
        Directory.Delete(path);
    }

    static void RequireFylrClosed()
    {
        if (IsFylrRunning()) throw new IOException("Open Fylr from Windows Start. Choose Exit Fylr in its main menu if available, or close all Fylr windows, then try again. If you use the tray icon, right-click it and choose Exit Fylr.");
    }

    static bool IsFylrRunning()
    {
        foreach (var name in new[] { "Fylr", "fylr-engine" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    string executable;
                    try { executable = process.MainModule.FileName; }
                    catch (System.ComponentModel.Win32Exception) { continue; }
                    catch (InvalidOperationException) { continue; }
                    if (string.Equals(Path.GetDirectoryName(executable), Bin, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        return false;
    }

    static bool HasDesktopRuntime()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.WindowsDesktop.App");
        var core = Path.Combine(Path.GetDirectoryName(path), "Microsoft.NETCore.App");
        return HasRuntime(path, "PresentationFramework.dll") && HasRuntime(core, "coreclr.dll");
    }

    static bool HasRuntime(string path, string library)
    {
        return Directory.Exists(path) && Directory.GetDirectories(path, "10.0.*").Any(runtime =>
        {
            Version version;
            return Version.TryParse(Path.GetFileName(runtime), out version) && File.Exists(Path.Combine(runtime, library));
        });
    }

    static string ShortcutPath(Environment.SpecialFolder folder)
    {
        var directory = Environment.GetFolderPath(folder);
        return string.IsNullOrEmpty(directory) ? null : Path.Combine(directory, "Fylr.lnk");
    }

    static bool OwnsShortcut(string file)
    {
        if (!File.Exists(file)) return false;
        return EditShortcut(file, false);
    }

    static void UpdateShortcut(string file, bool create)
    {
        if (create)
        {
            RequireShortcutAvailable(file);
            EditShortcut(file, true);
        }
        else if (OwnsShortcut(file)) File.Delete(file);
    }

    static void RequireShortcutAvailable(string file)
    {
        if (file == null) throw new IOException("Windows could not find the chosen shortcut folder.");
        if (File.Exists(file) && !OwnsShortcut(file))
            throw new IOException("A different shortcut named Fylr already exists at " + file);
    }

    static bool EditShortcut(string file, bool save)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        try
        {
            dynamic link = shell.CreateShortcut(file);
            try
            {
                if (!save) return string.Equals((string)link.TargetPath, Launcher, StringComparison.OrdinalIgnoreCase);
                link.TargetPath = Launcher;
                link.Arguments = "--show";
                link.WorkingDirectory = Bin;
                link.IconLocation = Launcher + ",0";
                link.Description = "Fylr file manager";
                link.Save();
                return true;
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    static void WithLock(Action action, int waitMilliseconds = 0)
    {
        using (var gate = new Mutex(false, @"Local\FylrInstaller"))
        {
            bool acquired;
            try { acquired = gate.WaitOne(waitMilliseconds); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("Close the other Fylr Setup window and try again.");
            try { action(); }
            finally { gate.ReleaseMutex(); }
        }
    }

    static void TryAction(IWin32Window parent, InstallerLanguage language, Action action)
    {
        try { action(); }
        catch (Exception error) { ShowError(parent, language, error); }
    }

    static void ShowError(IWin32Window parent, InstallerLanguage language, Exception error)
    {
        MessageBox.Show(parent, language[InstallerText.OperationFailed] + Environment.NewLine + Environment.NewLine + error.Message,
            "Fylr", MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1, language.DialogDirection);
    }

    static string Quote(string path) { return "\"" + path + "\""; }

    static void Open(string file, string arguments)
    {
        var start = new ProcessStartInfo(file, arguments) { UseShellExecute = true };
        if (string.Equals(file, Launcher, StringComparison.OrdinalIgnoreCase)) start.WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        using (var process = Process.Start(start)) { }
    }

    static Form Dialog(int extraHeight = 0)
    {
        var dialog = new Form
        {
            Text = "Fylr",
            ClientSize = new Size(600, 366 + extraHeight),
            AutoScaleMode = AutoScaleMode.Dpi,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            Font = SystemFonts.MessageBoxFont,
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath)
        };
        dialog.Controls.Add(new Label { Name = "Heading", Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 17), Bounds = new Rectangle(24, 20, 552, 52) });
        var cancel = new Button { DialogResult = DialogResult.Cancel, Bounds = new Rectangle(448, 308 + extraHeight, 128, 34) };
        dialog.Controls.Add(cancel);
        dialog.CancelButton = cancel;
        return dialog;
    }

    static ComboBox LanguagePicker(Form dialog, InstallerLanguage language)
    {
        dialog.Controls.Add(new Label { Name = "LanguageLabel", TextAlign = ContentAlignment.MiddleLeft, Bounds = new Rectangle(24, 76, 165, 30) });
        var picker = new ComboBox { Name = "LanguagePicker", DropDownStyle = ComboBoxStyle.DropDownList, Bounds = new Rectangle(203, 76, 373, 30), MaxDropDownItems = 12 };
        picker.Items.AddRange(InstallerLanguage.All);
        picker.SelectedItem = language;
        dialog.Controls.Add(picker);
        return picker;
    }

    static void LocalizeDialog(Form dialog, InstallerLanguage language, InstallerText heading)
    {
        dialog.RightToLeft = language.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;
        dialog.RightToLeftLayout = language.IsRightToLeft;
        dialog.Controls["Heading"].Text = "Fylr · " + language[heading];
        dialog.Controls["LanguageLabel"].Text = language[InstallerText.Language];
        dialog.Controls["LanguagePicker"].AccessibleName = language[InstallerText.Language];
        ((Button)dialog.CancelButton).Text = language[InstallerText.Cancel];
    }

    static CheckBox Option(Form dialog, int top, bool selected, int height = 54)
    {
        var check = new CheckBox { Checked = selected, Bounds = new Rectangle(24, top, 552, height) };
        dialog.Controls.Add(check);
        return check;
    }

    static Button ActionButton(Form dialog)
    {
        var button = new Button { Bounds = new Rectangle(310, ((Control)dialog.CancelButton).Top, 128, 34) };
        dialog.Controls.Add(button);
        dialog.AcceptButton = button;
        return button;
    }

    static void LocalizeButton(Form dialog, Button action, string text)
    {
        var cancel = (Button)dialog.CancelButton;
        int rightEdge = cancel.Right;
        action.Text = text;
        cancel.Width = Math.Max(128, TextRenderer.MeasureText(cancel.Text, cancel.Font).Width + 16);
        action.Width = Math.Max(128, TextRenderer.MeasureText(action.Text, action.Font).Width + 16);
        cancel.Left = rightEdge - cancel.Width;
        action.Left = cancel.Left - action.Width - 10;
    }
}
