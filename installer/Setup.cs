using System;
using System.Diagnostics;
using System.Drawing;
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
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            int parentId;
            if (args.Length == 3 && args[0] == "--uninstall-worker" && int.TryParse(args[2], out parentId)
                && Path.GetFileName(Application.ExecutablePath).StartsWith("Fylr Uninstall ", StringComparison.Ordinal)
                && string.Equals(Path.GetDirectoryName(Application.ExecutablePath), Path.GetDirectoryName(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
            {
                try { using (var parent = Process.GetProcessById(parentId)) parent.WaitForExit(); }
                catch (ArgumentException) { }
                UninstallWithLock(args[1] == "delete");
                return;
            }
            if ((args.Length == 1 && args[0] == "--uninstall") ||
                string.Equals(Application.ExecutablePath, Uninstaller, StringComparison.OrdinalIgnoreCase))
                ShowUninstall();
            else
                ShowSetup();
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "Fylr Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    static void ShowSetup()
    {
        bool launch = false;
        bool taskbar = false;
        bool installed = File.Exists(Launcher);
        using (var dialog = Dialog("Fylr Setup", "Install Fylr", "Choose where you want shortcuts and whether to open Fylr after setup."))
        {
            var desktop = Option(dialog, "Create a desktop shortcut", 108, installed && OwnsShortcut(DesktopLink));
            var start = Option(dialog, "Create a Start menu shortcut", 140, !installed || OwnsShortcut(StartLink));
            var pin = Option(dialog, "Show me how to pin Fylr to the taskbar", 172, false);
            var open = Option(dialog, "Open Fylr after setup closes", 204, true);
            var install = ActionButton(dialog, "Install", 280);
            install.Click += delegate
            {
                TryAction(dialog, delegate
                {
                    if (!HasDesktopRuntime())
                    {
                        if (MessageBox.Show(dialog, "Fylr needs the .NET 10 Desktop Runtime. Open Microsoft’s download page for the Windows x64 Desktop Runtime?", dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                            Open(DesktopRuntimeUrl, "");
                        return;
                    }
                    WithLock(delegate { Install(desktop.Checked, start.Checked); });
                    launch = open.Checked;
                    taskbar = pin.Checked;
                    foreach (var control in new[] { desktop, start, pin, open }) control.Enabled = false;
                    dialog.Controls["Heading"].Text = "Fylr is installed";
                    dialog.Controls["Description"].Text = "Select Finish to close setup.";
                    install.Text = "Finish";
                    install.DialogResult = DialogResult.OK;
                    ((Control)dialog.CancelButton).Enabled = false;
                });
            };
            dialog.FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (install.DialogResult == DialogResult.OK) dialog.DialogResult = DialogResult.OK;
            };
            dialog.ShowDialog();
            if (dialog.DialogResult != DialogResult.OK) return;
        }
        if (taskbar)
        {
            MessageBox.Show("In the folder that opens, right-click Fylr and select Pin to taskbar. On Windows 11 you may need to choose Show more options first.", "Pin Fylr to the taskbar", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        if (launch) Open(Launcher, "--show");
        if (taskbar) Open("explorer.exe", "/select,\"" + Launcher + "\"");
    }

    static void ShowUninstall()
    {
        bool removeData;
        using (var dialog = Dialog("Uninstall Fylr", "Uninstall Fylr", "You can also delete Fylr’s leftover installation files and saved app data."))
        {
            var delete = Option(dialog, "Delete Fylr’s root files and saved app data", 108, false);
            var uninstall = ActionButton(dialog, "Uninstall", 280);
            uninstall.DialogResult = DialogResult.OK;
            if (dialog.ShowDialog() != DialogResult.OK) return;
            removeData = delete.Checked;
        }
        var worker = Path.Combine(Path.GetTempPath(), "Fylr Uninstall " + Guid.NewGuid().ToString("N") + ".exe");
        File.Copy(Application.ExecutablePath, worker);
        var process = Process.Start(new ProcessStartInfo(worker, "--uninstall-worker " + (removeData ? "delete" : "keep") + " " + Process.GetCurrentProcess().Id)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath()
        });
        if (process != null) process.Dispose();
    }

    static void UninstallWithLock(bool removeData)
    {
        try
        {
            WithLock(delegate
            {
                CheckInstallPaths();
                RequireFylrClosed();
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
            MessageBox.Show("Fylr was uninstalled. If you pinned it to the taskbar, right-click the pin and choose Unpin from taskbar.", "Uninstall Fylr", MessageBoxButtons.OK, MessageBoxIcon.Information);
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

    static void Install(bool desktop, bool start)
    {
        CheckInstallPaths();
        RequireFylrClosed();
        Directory.CreateDirectory(InstallRoot);
        var staging = Path.Combine(InstallRoot, "staging-" + Guid.NewGuid().ToString("N"));
        var backup = Path.Combine(InstallRoot, "backup-" + Guid.NewGuid().ToString("N"));
        try
        {
            ExtractPayload(staging);
            if (Directory.Exists(Bin)) Directory.Move(Bin, backup);
            try { Directory.Move(staging, Bin); }
            catch
            {
                if (Directory.Exists(backup)) Directory.Move(backup, Bin);
                throw;
            }
            File.Copy(Application.ExecutablePath, Uninstaller, true);
            using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", "Fylr");
                key.SetValue("InstallLocation", InstallRoot);
                key.SetValue("DisplayIcon", Launcher);
                key.SetValue("UninstallString", Quote(Uninstaller) + " --uninstall");
                key.SetValue("NoModify", 1);
                key.SetValue("NoRepair", 1);
            }
            UpdateShortcut(DesktopLink, desktop);
            UpdateShortcut(StartLink, start);
        }
        finally
        {
            RemoveDirectory(staging);
            if (Directory.Exists(Bin)) RemoveDirectory(backup);
        }
    }

    static void ExtractPayload(string destination)
    {
        Directory.CreateDirectory(destination);
        using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Fylr.zip"))
        using (var archive = new ZipArchive(resource, ZipArchiveMode.Read))
        {
            foreach (var file in new[] { "Fylr.exe", "fylr-engine.exe", "Fylr.Desktop.dll", "Fylr.Desktop.deps.json", "Fylr.Desktop.runtimeconfig.json" })
                archive.GetEntry(file).ExtractToFile(Path.Combine(destination, file));
        }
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
                        throw new IOException("Exit Fylr and try again. If Fylr is in the system tray, right-click its icon and choose Exit Fylr.");
                }
            }
        }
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
            if (file == null) throw new IOException("Windows could not find the chosen shortcut folder.");
            if (File.Exists(file) && !OwnsShortcut(file))
                throw new IOException("A different shortcut named Fylr already exists at " + file);
            EditShortcut(file, true);
        }
        else if (OwnsShortcut(file)) File.Delete(file);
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

    static void WithLock(Action action)
    {
        using (var gate = new Mutex(false, @"Local\FylrInstaller"))
        {
            bool acquired;
            try { acquired = gate.WaitOne(0); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("Close the other Fylr Setup window and try again.");
            try { action(); }
            finally { gate.ReleaseMutex(); }
        }
    }

    static void TryAction(IWin32Window parent, Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            MessageBox.Show(parent, error.Message, "Fylr Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    static string Quote(string path) { return "\"" + path + "\""; }

    static void Open(string file, string arguments)
    {
        using (var process = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true })) { }
    }

    static Form Dialog(string title, string heading, string description)
    {
        var dialog = new Form
        {
            Text = title,
            ClientSize = new Size(500, 330),
            AutoScaleMode = AutoScaleMode.Dpi,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            Font = SystemFonts.MessageBoxFont,
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath)
        };
        dialog.Controls.Add(new Label { Name = "Heading", Text = heading, Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 18), Bounds = new Rectangle(24, 20, 450, 34) });
        dialog.Controls.Add(new Label { Name = "Description", Text = description, Bounds = new Rectangle(24, 66, 450, 34) });
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(390, 280, 86, 30) };
        dialog.Controls.Add(cancel);
        dialog.CancelButton = cancel;
        return dialog;
    }

    static CheckBox Option(Form dialog, string text, int top, bool selected)
    {
        var check = new CheckBox { Text = text, Checked = selected, AutoSize = true, Location = new Point(24, top) };
        dialog.Controls.Add(check);
        return check;
    }

    static Button ActionButton(Form dialog, string text, int top)
    {
        var button = new Button { Text = text, Bounds = new Rectangle(286, top, 94, 30) };
        dialog.Controls.Add(button);
        dialog.AcceptButton = button;
        return button;
    }
}
