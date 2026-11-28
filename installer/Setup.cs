using System;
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
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string DesktopRuntimeUrl = "https://dotnet.microsoft.com/en-us/download/dotnet/10.0";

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
        if (args.Length != 5 || args[1] != "--wait-pid" || !int.TryParse(args[2], out parentId) || parentId <= 0 ||
            args[3] != "--restart" || (args[4] != "tray" && args[4] != "show" && args[4] != "none")) return 2;
        string restart = args[4] == "none" ? null : "--" + args[4];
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
        bool launch = false;
        bool taskbar = false;
        bool installed = File.Exists(Launcher);
        bool defaultWasEnabled = installed && ReadsFolderIntegrationChoice();
        var language = ReadInstallLanguage();
        using (var dialog = Dialog(56))
        {
            var picker = LanguagePicker(dialog, language);
            var desktop = Option(dialog, 124, installed && OwnsShortcut(DesktopLink));
            var start = Option(dialog, 180, !installed || OwnsShortcut(StartLink));
            var folderDefault = Option(dialog, 236, defaultWasEnabled);
            folderDefault.Name = "DefaultFileManager";
            var pin = Option(dialog, 292, false);
            var open = Option(dialog, 124, true);
            var install = ActionButton(dialog);
            bool finished = false;
            Action localize = delegate
            {
                LocalizeDialog(dialog, language, finished ? InstallerText.Installed : InstallerText.Install);
                desktop.Text = language[InstallerText.DesktopShortcut];
                start.Text = language[InstallerText.StartShortcut];
                folderDefault.Text = language[InstallerText.DefaultFileManager];
                pin.Text = language[InstallerText.TaskbarHelp];
                open.Text = language[InstallerText.OpenAfterSetup];
                LocalizeButton(dialog, install, language[finished ? InstallerText.Finish : InstallerText.Install]);
                desktop.Visible = start.Visible = folderDefault.Visible = pin.Visible =
                    picker.Visible = dialog.Controls["LanguageLabel"].Visible = !finished;
                open.Visible = finished;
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
                    bool? useAsDefault = folderDefault.Checked == defaultWasEnabled ? (bool?)null : folderDefault.Checked;
                    WithLock(delegate { Install(desktop.Checked, start.Checked, useAsDefault, language); });
                    taskbar = pin.Checked;
                    finished = true;
                    localize();
                    install.Focus();
                });
            };
            dialog.FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (finished)
                {
                    launch = open.Checked;
                    dialog.DialogResult = DialogResult.OK;
                }
            };
            dialog.ShowDialog();
            if (dialog.DialogResult != DialogResult.OK) return;
        }
        if (taskbar)
        {
            Open(Launcher, "--show");
            MessageBox.Show(language[InstallerText.PinInstructions], "Fylr", MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, language.DialogDirection);
        }
        else if (launch) Open(Launcher, "--show");
    }

    static bool ReadsFolderIntegrationChoice()
    {
        try { return Fylr.FolderAssociation.WantsIntegration(Launcher); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (System.Security.SecurityException) { return false; }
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

    static void UninstallWithLock(bool removeData, InstallerLanguage language)
    {
        try
        {
            WithLock(delegate
            {
                CheckInstallPaths();
                RequireFylrClosed();
                Fylr.ControlPanelStartShortcut.SetEnabled(Launcher, DataRoot, false);
                Fylr.ControlPanelStartShortcut.SetExplorerEnabled(Launcher, DataRoot, false);
                Fylr.ControlPanelStartShortcut.SetBrowserHotkey(Launcher, false);
                Fylr.FolderAssociation.SetEnabled(Launcher, false);
                Fylr.WindowsDefaultApps.Unregister(Launcher);
                LegacyBrowserBridge.Unregister(DataRoot);
                RemoveDirectory(Bin);
                UpdateShortcut(DesktopLink, false);
                UpdateShortcut(StartLink, false);
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                    if (key != null && string.Equals(key.GetValue("Fylr") as string, Quote(Launcher), StringComparison.OrdinalIgnoreCase))
                        key.DeleteValue("Fylr", false);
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

    static void Install(bool? desktop, bool? start, bool? useAsDefault, InstallerLanguage language)
    {
        CheckInstallPaths();
        RequireFylrClosed();
        Directory.CreateDirectory(InstallRoot);
        var staging = Path.Combine(InstallRoot, "staging-" + Guid.NewGuid().ToString("N"));
        var backup = Path.Combine(InstallRoot, "backup-" + Guid.NewGuid().ToString("N"));
        var stagingUninstaller = staging + ".exe";
        var backupUninstaller = backup + ".exe";
        bool swappedBin = false;
        bool swappedUninstaller = false;
        try
        {
            if (desktop == true) RequireShortcutAvailable(DesktopLink);
            if (start == true) RequireShortcutAvailable(StartLink);
            ExtractPayload(staging);
            File.Copy(Application.ExecutablePath, stagingUninstaller);
            if (Directory.Exists(Bin)) Directory.Move(Bin, backup);
            Directory.Move(staging, Bin);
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
            if (swappedBin) Directory.Move(Bin, staging);
            if (Directory.Exists(backup)) Directory.Move(backup, Bin);
            TryDelete(staging);
            TryDelete(stagingUninstaller);
            throw;
        }
        TryDelete(staging);
        TryDelete(stagingUninstaller);
        TryDelete(backup);
        TryDelete(backupUninstaller);
        LegacyBrowserBridge.Unregister(DataRoot);
        // A restricted shell registration can be retried from Fylr Settings.
        try
        {
            if (useAsDefault.HasValue) Fylr.FolderAssociation.SetEnabled(Launcher, useAsDefault.Value);
            else Fylr.FolderAssociation.Upgrade(Launcher);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        try { Fylr.WindowsDefaultApps.Register(Launcher); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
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
                "Fylr.exe", "fylr-engine.exe", "Fylr.Desktop.dll", "Fylr.Desktop.deps.json", "Fylr.Desktop.runtimeconfig.json"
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
        if (IsFylrRunning()) throw new IOException("Exit Fylr and try again. If Fylr is in the system tray, right-click its icon and choose Exit Fylr.");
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
        if (string.Equals(file, Launcher, StringComparison.OrdinalIgnoreCase)) start.WorkingDirectory = Bin;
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

    static CheckBox Option(Form dialog, int top, bool selected)
    {
        var check = new CheckBox { Checked = selected, Bounds = new Rectangle(24, top, 552, 54) };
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
