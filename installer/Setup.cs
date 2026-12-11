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
using System.Text;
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
    const string RuntimeResource = "dotnet-desktop-runtime.exe";
    const string RuntimeArguments = "/install /quiet /norestart";

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length != 0 && args[0] == "--update") return RunUpdate(args);
        if (args.Length != 0 && args[0] == "--runtime-check") return ReportRuntime(args.Length > 1 ? args[1] : DotnetRoot);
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
                WaitForLauncher(parentId);
                closed = true;
                for (int attempt = 0; attempt < 20 && IsFylrRunning(); attempt++) Thread.Sleep(150);
                Version installed;
                Version update;
                if (!Version.TryParse(SetupVersion(), out update)) throw new FormatException("Invalid Fylr setup version.");
                var marker = Path.Combine(Bin, "version.txt");
                if (File.Exists(marker) && Version.TryParse(File.ReadAllText(marker).Trim(), out installed) && update <= installed) return;
                if (!HasDesktopRuntime(DotnetRoot)) InstallDesktopRuntime(null);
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
        using (var dialog = Dialog(36))
        {
            var picker = LanguagePicker(dialog, language);
            var desktop = Option(dialog, 124, installed && OwnsShortcut(DesktopLink), 42);
            var start = Option(dialog, 168, !installed || OwnsShortcut(StartLink), 42);
            var startup = IntegrationOption(dialog, 212, InstallerText.StartAtSignIn, installed,
                ReadIntegration(() => Fylr.WindowsStartupIntegration.IsAvailable(Launcher)),
                () => Fylr.WindowsStartupIntegration.IsEnabled(Launcher));
            var pin = Option(dialog, 256, false, 42);
            var open = Option(dialog, 124, false, 42);
            var hiddenStartupHelp = new Label { Bounds = new Rectangle(24, 169, 552, 46) };
            dialog.Controls.Add(hiddenStartupHelp);
            bool initialStartup = startup.Checked;
            var warning = new Label { Bounds = new Rectangle(24, 226, 552, 100) };
            dialog.Controls.Add(warning);
            var status = new Label { Bounds = new Rectangle(24, 304, 552, 30), TextAlign = ContentAlignment.MiddleLeft, Visible = false };
            dialog.Controls.Add(status);
            var install = ActionButton(dialog);
            bool finished = false;
            bool busy = false;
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
                startup.Text = language[InstallerText.StartAtSignIn] +
                    (startup.Enabled ? "" : " (" + language[InstallerText.IntegrationUnavailable] + ")");
                startup.Visible = !finished;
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
                    WithLock(delegate
                    {
                        if (!HasDesktopRuntime(DotnetRoot))
                        {
                            // The runtime installer takes a while; keep the window alive and say what is happening.
                            var enabled = dialog.Controls.Cast<Control>().Where(control => control.Enabled && control != status).ToArray();
                            foreach (var control in enabled) control.Enabled = false;
                            status.Text = language[InstallerText.DesktopRuntime];
                            status.Visible = busy = dialog.UseWaitCursor = true;
                            dialog.Update();
                            try { InstallDesktopRuntime(Application.DoEvents); }
                            finally
                            {
                                status.Visible = busy = dialog.UseWaitCursor = false;
                                foreach (var control in enabled) control.Enabled = true;
                            }
                        }
                        var existing = HasExistingInstallation();
                        var startAtSignIn = IntegrationChange(existing, startup.Enabled, initialStartup, startup.Checked);
                        missed = Install(desktop.Checked, start.Checked || pin.Checked, startAtSignIn, language);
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
                if (busy)
                {
                    e.Cancel = true;
                    return;
                }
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
    // Fylr's optional background service (fylrtm-svc.exe) lives in Program Files, so changing it needs one UAC prompt.
    static readonly string ServiceProgram = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Fylr\fylrtm-svc.exe");

    static void RunService(string program, string arguments)
    {
        var start = new ProcessStartInfo(program, arguments) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        try
        {
            using (var process = Process.Start(start))
                if (process != null) process.WaitForExit(60000);
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    static void RemoveTaskManagerService()
    {
        if (File.Exists(ServiceProgram)) RunService(ServiceProgram, "--uninstall");
    }

    // After an update, a service the user turned on is refreshed from the new version.
    static void RefreshTaskManagerService()
    {
        var source = Path.Combine(Bin, "fylrtm-svc.exe");
        if (!File.Exists(ServiceProgram) || !File.Exists(source)) return;
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User;
        if (user == null) return;
        RunService(source, "--install " + user.Value + " \"" + Bin + "\"");
    }

    static void RemoveTaskManagerReplacement()
    {
        if (!Fylr.TaskManagerReplacement.HasRegistration(Launcher)) return;
        var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var script = "$ErrorActionPreference='Stop';" + Environment.NewLine + Fylr.TaskManagerReplacement.Script(false, Launcher);
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var start = new ProcessStartInfo(powershell, "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " + encoded)
        { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        using (var process = Process.Start(start))
            if (process == null || !process.WaitForExit(30000) || process.ExitCode != 0 || Fylr.TaskManagerReplacement.HasRegistration(Launcher))
                throw new IOException("Turn off Windows replacement in Fylr Settings before uninstalling Fylr.");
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
                RemoveTaskManagerService();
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

    static InstallerText[] Install(bool? desktop, bool? start, bool? startup, InstallerLanguage language)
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
            RefreshTaskManagerService();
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
        try { Fylr.FolderAssociation.Upgrade(Launcher); }
        catch (Exception error) { if (!IsIntegrationError(error)) throw; }
        if (!startup.HasValue && ReadIntegration(() => Fylr.WindowsStartupIntegration.IsEnabled(Launcher)))
            startup = true;
        ApplyIntegration(startup, InstallerText.StartAtSignIn, missed,
            enabled => Fylr.WindowsStartupIntegration.SetEnabled(Launcher, enabled),
            () => Fylr.WindowsStartupIntegration.IsEnabled(Launcher));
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
                "WinDivert.dll", "WinDivert64.sys", "WinDivert-LICENSE.txt", "fylrdlg.dll", "fylrdlg32.dll", "fylrtm.dll", "fylrtm-svc.exe"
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

    static readonly string DotnetRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");

    // Fylr needs the x64 shared runtime in Program Files: the host, .NET itself and the Windows desktop part, each
    // of the same major version as Fylr was built for and at least as new.
    static bool HasDesktopRuntime(string root)
    {
        var shared = Path.Combine(root, "shared");
        var fxr = Path.Combine(root, "host", "fxr");
        return Directory.Exists(fxr) && Directory.GetDirectories(fxr).Any(host => File.Exists(Path.Combine(host, "hostfxr.dll"))) &&
            HasRuntime(Path.Combine(shared, "Microsoft.WindowsDesktop.App"), "PresentationFramework.dll", RequiredRuntime("Microsoft.WindowsDesktop.App")) &&
            HasRuntime(Path.Combine(shared, "Microsoft.NETCore.App"), "coreclr.dll", RequiredRuntime("Microsoft.NETCore.App"));
    }

    static bool HasRuntime(string path, string library, Version required)
    {
        return Directory.Exists(path) && Directory.GetDirectories(path).Any(runtime =>
        {
            Version version;
            return Version.TryParse(Path.GetFileName(runtime), out version) && version.Major == required.Major &&
                version >= required && File.Exists(Path.Combine(runtime, library));
        });
    }

    // The version Fylr asks for is written in the packaged Fylr.Desktop.runtimeconfig.json.
    static Version RequiredRuntime(string framework)
    {
        using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Fylr.zip"))
        using (var archive = new ZipArchive(resource, ZipArchiveMode.Read))
        {
            var entry = archive.GetEntry("Fylr.Desktop.runtimeconfig.json");
            if (entry == null) throw new InvalidDataException("The Fylr installer is missing Fylr.Desktop.runtimeconfig.json.");
            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
            {
                var match = System.Text.RegularExpressions.Regex.Match(reader.ReadToEnd(),
                    "\"name\"\\s*:\\s*\"" + System.Text.RegularExpressions.Regex.Escape(framework) + "\"\\s*,\\s*\"version\"\\s*:\\s*\"(\\d+\\.\\d+\\.\\d+)");
                if (!match.Success) throw new InvalidDataException("The Fylr installer does not say which " + framework + " version it needs.");
                return Version.Parse(match.Groups[1].Value);
            }
        }
    }

    static bool BundledRuntimeMatches(Stream runtime)
    {
        using (var sha = System.Security.Cryptography.SHA512.Create())
            return string.Equals(BitConverter.ToString(sha.ComputeHash(runtime)).Replace("-", ""), BundledRuntime.Sha512, StringComparison.OrdinalIgnoreCase);
    }

    // Runs the Microsoft installer that Setup carries. It needs administrator rights, so Windows asks once.
    // wait is called repeatedly while the installer runs, so a window can stay responsive.
    static void InstallDesktopRuntime(Action wait)
    {
        var folder = Path.Combine(Path.GetTempPath(), "Fylr-runtime-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(folder, "windowsdesktop-runtime-" + BundledRuntime.Version + "-win-x64.exe");
        Directory.CreateDirectory(folder);
        try
        {
            using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(RuntimeResource))
            {
                // The small Setup used for updates carries no runtime: it fetches the same file from Microsoft instead.
                if (resource == null) DownloadDesktopRuntime(file, wait);
                else using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None)) resource.CopyTo(output);
            }
            // Holding the file open keeps it from being replaced between the check and the run as administrator.
            using (var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!BundledRuntimeMatches(held)) throw new IOException("The .NET Desktop Runtime for Fylr Setup is damaged. Download Fylr Setup again.");
                int code;
                try
                {
                    using (var process = Process.Start(new ProcessStartInfo(file, RuntimeArguments) { UseShellExecute = true, Verb = "runas", WorkingDirectory = folder }))
                    {
                        if (process == null) throw new IOException("Windows could not start the .NET Desktop Runtime installer.");
                        var started = Stopwatch.StartNew();
                        while (!process.WaitForExit(50))
                        {
                            if (started.Elapsed > TimeSpan.FromMinutes(20)) throw new IOException("Installing the .NET Desktop Runtime took too long. Restart Windows and run Fylr Setup again.");
                            if (wait != null) wait();
                        }
                        code = process.ExitCode;
                    }
                }
                catch (System.ComponentModel.Win32Exception error)
                {
                    // 1223: the Windows approval prompt was declined.
                    throw new IOException(error.NativeErrorCode == 1223
                        ? "Fylr needs the .NET Desktop Runtime, and Windows needs your approval to install it. Choose Install again and approve the Windows prompt."
                        : "Windows could not start the .NET Desktop Runtime installer. " + error.Message);
                }
                // 3010 and 1641: installed, Windows wants a restart. 1638: this or a newer version is already there.
                if (code != 0 && code != 3010 && code != 1641 && code != 1638)
                    throw new IOException("The .NET Desktop Runtime could not be installed (code " + code + "). Restart Windows and run Fylr Setup again.");
            }
        }
        finally { TryDelete(folder); }
        if (!HasDesktopRuntime(DotnetRoot))
            throw new IOException("The .NET Desktop Runtime was installed, but Windows needs a restart before Fylr can use it. Restart Windows and run Fylr Setup again.");
    }

    // Downloads the exact runtime installer this Setup was built for; the caller checks its SHA-512 before running it.
    static void DownloadDesktopRuntime(string file, Action wait)
    {
        var address = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/" + BundledRuntime.Version +
            "/windowsdesktop-runtime-" + BundledRuntime.Version + "-win-x64.exe";
        System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072; // TLS 1.2
        Exception failure = null;
        var download = new System.Threading.Thread(() =>
        {
            try { using (var client = new System.Net.WebClient()) client.DownloadFile(address, file); }
            catch (Exception error) { failure = error; }
        });
        download.IsBackground = true;
        download.Start();
        while (!download.Join(50)) if (wait != null) wait();
        if (failure != null)
            throw new IOException("Fylr Setup could not download the .NET Desktop Runtime from Microsoft. Check the internet connection and run Fylr Setup again. " + failure.Message);
    }

    // Diagnostic only: reports what Setup would do about the runtime, without installing anything.
    // An optional folder stands in for Program Files\dotnet.
    static int ReportRuntime(string root)
    {
        bool present = HasDesktopRuntime(root);
        bool intact;
        long size;
        using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(RuntimeResource))
        {
            size = resource == null ? 0 : resource.Length;
            intact = resource != null && BundledRuntimeMatches(resource);
        }
        var report = "dotnet folder: " + root + Environment.NewLine +
            "needs: Microsoft.WindowsDesktop.App " + RequiredRuntime("Microsoft.WindowsDesktop.App") + ", Microsoft.NETCore.App " + RequiredRuntime("Microsoft.NETCore.App") + Environment.NewLine +
            "runtime present: " + (present ? "yes" : "no") + Environment.NewLine +
            "bundled runtime: " + BundledRuntime.Version + ", " + size + " bytes, SHA-512 " + (size == 0 ? "not carried, downloads from Microsoft" : intact ? "matches" : "DOES NOT MATCH") + Environment.NewLine +
            "would run: " + (present ? "nothing" : "windowsdesktop-runtime-" + BundledRuntime.Version + "-win-x64.exe " + RuntimeArguments + " (as administrator)") + Environment.NewLine;
        using (var output = Console.OpenStandardOutput())
        {
            var bytes = Encoding.UTF8.GetBytes(report);
            output.Write(bytes, 0, bytes.Length);
        }
        return intact ? 0 : 1;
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
