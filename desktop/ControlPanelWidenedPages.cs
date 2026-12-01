using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Fylr;

// Full option sets for Control Panel items that used to cover only a few settings.
sealed partial class FylrWindow
{
    static FrameworkElement Compose(params FrameworkElement[] parts)
    {
        var stack = new StackPanel();
        foreach (var part in parts) stack.Children.Add(part);
        return stack;
    }

    const string ExplorerAdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    const string ExplorerKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
    const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr wParam, string? lParam, uint flags, uint timeout, out IntPtr result);

    static void BroadcastSettingChange(string area)
    {
        SendMessageTimeoutW(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, area, 0x0002, 1500, out _);
    }

    // A registry-backed switch. on/off are the stored numbers; stored values that match neither count as the default.
    CheckBox RegistryToggle(string label, string path, string name, int on = 1, int off = 0, bool defaultOn = false, string? broadcast = null)
    {
        return InstantToggle(label, () => (ReadRegistryNumber(Registry.CurrentUser, path, name) is int value ? value == on : defaultOn),
            enabled =>
            {
                var saved = WriteRegistryNumber(path, name, enabled ? on : off);
                if (saved && broadcast != null) BroadcastSettingChange(broadcast);
                return saved;
            });
    }

    FrameworkElement RegistryChoice(string label, string path, string name, (string Label, int Value)[] choices, int defaultValue, string? broadcast = null)
    {
        var current = ReadRegistryNumber(Registry.CurrentUser, path, name) ?? defaultValue;
        var index = Math.Max(0, Array.FindIndex(choices, choice => choice.Value == current));
        return Labelled(label, InstantChoice(choices.Select(choice => choice.Label).ToArray(), index, picked =>
        {
            var saved = WriteRegistryNumber(path, name, choices[picked].Value);
            if (saved && broadcast != null) BroadcastSettingChange(broadcast);
            return saved;
        }));
    }

    // ---- File Explorer options ----

    FrameworkElement BuildExplorerOptionsSection()
    {
        var body = new StackPanel();
        body.Children.Add(RegistryChoice("Open File Explorer to", ExplorerAdvancedKey, "LaunchTo", [("Home", 2), ("This PC", 1), ("Downloads", 3)], 2));
        body.Children.Add(RegistryToggle("Show hidden files, folders and drives", ExplorerAdvancedKey, "Hidden", on: 1, off: 2, broadcast: "ShellState"));
        body.Children.Add(RegistryToggle("Hide extensions for known file types", ExplorerAdvancedKey, "HideFileExt", defaultOn: true, broadcast: "ShellState"));
        body.Children.Add(RegistryToggle("Hide protected operating system files (Recommended)", ExplorerAdvancedKey, "ShowSuperHidden", on: 0, off: 1, defaultOn: true, broadcast: "ShellState"));
        body.Children.Add(RegistryToggle("Launch folder windows in a separate process", ExplorerAdvancedKey, "SeparateProcess"));
        body.Children.Add(RegistryToggle("Display the full path in the title bar", ExplorerKey + "\\CabinetState", "FullPath"));
        body.Children.Add(RegistryToggle("Show status bar", ExplorerAdvancedKey, "ShowStatusBar", defaultOn: true));
        body.Children.Add(RegistryToggle("Show preview handlers in the preview pane", ExplorerAdvancedKey, "ShowPreviewHandlers", defaultOn: true));
        body.Children.Add(RegistryToggle("Show pop-up description for folder and desktop items", ExplorerAdvancedKey, "ShowInfoTip", defaultOn: true));
        body.Children.Add(RegistryToggle("Show encrypted or compressed NTFS files in color", ExplorerAdvancedKey, "ShowEncryptCompressedColor"));
        body.Children.Add(RegistryToggle("Always show icons, never thumbnails", ExplorerAdvancedKey, "IconsOnly"));
        body.Children.Add(RegistryToggle("Use check boxes to select items", ExplorerAdvancedKey, "AutoCheckSelect"));
        body.Children.Add(RegistryToggle("Use Sharing Wizard (Recommended)", ExplorerAdvancedKey, "SharingWizardOn", defaultOn: true));
        body.Children.Add(RegistryToggle("Expand to open folder in the navigation pane", ExplorerAdvancedKey, "NavPaneExpandToCurrentFolder"));
        body.Children.Add(RegistryToggle("Show all folders in the navigation pane", ExplorerAdvancedKey, "NavPaneShowAllFolders"));
        body.Children.Add(RegistryToggle("Show recently used files in Home", ExplorerKey, "ShowRecent", defaultOn: true));
        body.Children.Add(RegistryToggle("Show frequently used folders in Home", ExplorerKey, "ShowFrequent", defaultOn: true));
        var clear = Capsule("", "Clear File Explorer history", () =>
        {
            var removed = 0;
            foreach (var folder in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Recent),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Recent), "AutomaticDestinations"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Recent), "CustomDestinations")
            })
            {
                if (!Directory.Exists(folder)) continue;
                foreach (var file in Directory.EnumerateFiles(folder))
                {
                    try { File.Delete(file); removed++; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
            prefs.Recent.Clear();
            Save();
            Notify(removed > 0 ? "File Explorer history cleared." : "There was no history to clear.");
        });
        clear.HorizontalAlignment = HorizontalAlignment.Left;
        clear.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(clear);
        return AppletSection("File Explorer (Windows)", body);
    }

    // ---- Taskbar ----

    FrameworkElement BuildTaskbarOptionsSection()
    {
        var body = new StackPanel();
        body.Children.Add(RegistryChoice("Taskbar alignment", ExplorerAdvancedKey, "TaskbarAl", [("Left", 0), ("Center", 1)], 1));
        body.Children.Add(RegistryChoice("Search on the taskbar", @"Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode",
            [("Hide", 0), ("Search icon only", 1), ("Search box", 2), ("Search icon and label", 3)], 1));
        body.Children.Add(RegistryChoice("Combine taskbar buttons", ExplorerAdvancedKey, "TaskbarGlomLevel", [("Always, hide labels", 0), ("When taskbar is full", 1), ("Never", 2)], 0));
        body.Children.Add(RegistryChoice("Combine taskbar buttons on other taskbars", ExplorerAdvancedKey, "MMTaskbarGlomLevel", [("Always, hide labels", 0), ("When taskbar is full", 1), ("Never", 2)], 0));
        body.Children.Add(RegistryToggle("Show the Task view button", ExplorerAdvancedKey, "ShowTaskViewButton", defaultOn: true));
        body.Children.Add(RegistryToggle("Show widgets", ExplorerAdvancedKey, "TaskbarDa", defaultOn: true));
        body.Children.Add(RegistryToggle("Show Chat", ExplorerAdvancedKey, "TaskbarMn", defaultOn: true));
        body.Children.Add(RegistryToggle("Select the far corner of the taskbar to show the desktop", ExplorerAdvancedKey, "TaskbarSd", defaultOn: true));
        body.Children.Add(RegistryToggle("Show badges (unread messages counter) on taskbar apps", ExplorerAdvancedKey, "TaskbarBadges", defaultOn: true));
        body.Children.Add(RegistryToggle("Show flashing on taskbar apps", ExplorerAdvancedKey, "TaskbarFlashing", defaultOn: true));
        body.Children.Add(RegistryToggle("Use small taskbar buttons", ExplorerAdvancedKey, "TaskbarSi", on: 0, off: 1));
        body.Children.Add(Text("Some changes appear after File Explorer restarts.", 12, Muted));
        var restart = Capsule("", "Restart File Explorer", () =>
        {
            if (!ConfirmWindowsChange("Microsoft.Taskbar", "Restart File Explorer", "The taskbar and desktop",
                "The taskbar disappears for a moment while Windows restarts it. Your open folders in Fylr are not affected.", "Restart", requiresElevation: false)) return;
            try
            {
                foreach (var process in Process.GetProcessesByName("explorer")) { try { process.Kill(); } finally { process.Dispose(); } }
                Notify("File Explorer is restarting.");
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException) { Notify("Windows could not restart File Explorer."); }
        });
        restart.HorizontalAlignment = HorizontalAlignment.Left;
        restart.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(restart);
        return AppletSection("Taskbar behavior", body);
    }

    // ---- Personalization ----

    FrameworkElement BuildPersonalizationOptionsSection()
    {
        var body = new StackPanel();
        body.Children.Add(RegistryChoice("Choose your default Windows mode", PersonalizeKey, "SystemUsesLightTheme", [("Dark", 0), ("Light", 1)], 0, "ImmersiveColorSet"));
        body.Children.Add(RegistryChoice("Choose your default app mode", PersonalizeKey, "AppsUseLightTheme", [("Dark", 0), ("Light", 1)], 0, "ImmersiveColorSet"));
        body.Children.Add(RegistryToggle("Transparency effects", PersonalizeKey, "EnableTransparency", defaultOn: true, broadcast: "ImmersiveColorSet"));
        body.Children.Add(RegistryToggle("Show accent color on Start and taskbar", PersonalizeKey, "ColorPrevalence", broadcast: "ImmersiveColorSet"));
        body.Children.Add(RegistryToggle("Show accent color on title bars and window borders", @"Software\Microsoft\Windows\DWM", "ColorPrevalence", broadcast: "ImmersiveColorSet"));
        return AppletSection("Colors and themes", body);
    }

    FrameworkElement BuildDesktopIconsSection()
    {
        var body = new StackPanel();
        const string path = ExplorerKey + "\\HideDesktopIcons\\NewStartPanel";
        (string Label, string Clsid)[] icons =
        [
            ("Computer (This PC)", "{20D04FE0-3AEA-1069-A2D8-08002B30309D}"), ("User's files", "{59031a47-3f72-44a7-89c5-5595fe6b30ee}"),
            ("Network", "{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}"), ("Recycle Bin", "{645FF040-5081-101B-9F08-00AA002F954E}"),
            ("Control Panel", "{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}")
        ];
        foreach (var (label, clsid) in icons)
            body.Children.Add(InstantToggle(label, () => ReadRegistryNumber(Registry.CurrentUser, path, clsid) is int hidden ? hidden == 0 : false,
                visible => { var saved = WriteRegistryNumber(path, clsid, visible ? 0 : 1); if (saved) BroadcastSettingChange("ShellState"); return saved; }));
        body.Children.Add(RegistryToggle("Show desktop icons", ExplorerAdvancedKey, "HideIcons", on: 0, off: 1, defaultOn: true));
        return AppletSection("Desktop icon settings", body);
    }

    // ---- Power Options ----

    static async Task<string> RunPowerCfg(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"))
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Windows did not start powercfg.");
        var text = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode == 0 ? text : "";
    }

    static int? PowerSetting(string output, string label)
    {
        var match = Regex.Match(output, label + @" Power Setting Index: 0x([0-9a-fA-F]+)");
        return match.Success ? Convert.ToInt32(match.Groups[1].Value, 16) : null;
    }

    FrameworkElement BuildPowerOptionsSection()
    {
        var body = new StackPanel();
        body.Children.Add(Text("Reading power settings…", 12.5, Muted));
        _ = Load();
        return AppletSection("Plan settings", body);

        async Task Load()
        {
            string video, sleep;
            try
            {
                video = await RunPowerCfg("/query", "SCHEME_CURRENT", "SUB_VIDEO", "VIDEOIDLE");
                sleep = await RunPowerCfg("/query", "SCHEME_CURRENT", "SUB_SLEEP", "STANDBYIDLE");
            }
            catch (Exception error) when (error is IOException or Win32Exception)
            {
                body.Children.Clear();
                body.Children.Add(Text("Windows could not read the power plan.", 12.5, Muted));
                return;
            }
            body.Children.Clear();
            (string Label, int Minutes)[] times =
            [
                ("1 minute", 1), ("2 minutes", 2), ("3 minutes", 3), ("5 minutes", 5), ("10 minutes", 10), ("15 minutes", 15), ("20 minutes", 20), ("25 minutes", 25),
                ("30 minutes", 30), ("45 minutes", 45), ("1 hour", 60), ("2 hours", 120), ("3 hours", 180), ("4 hours", 240), ("5 hours", 300), ("Never", 0)
            ];
            FrameworkElement Timeout(string label, string output, string field, string subgroup, string setting)
            {
                var seconds = PowerSetting(output, field);
                var minutes = seconds.HasValue ? seconds.Value / 60 : 0;
                var choices = times.ToList();
                if (seconds is > 0 && !choices.Any(item => item.Minutes == minutes)) choices.Add(($"{minutes} minutes", minutes));
                choices = choices.OrderBy(item => item.Minutes == 0 ? int.MaxValue : item.Minutes).ToList();
                var index = Math.Max(0, choices.FindIndex(item => item.Minutes == minutes));
                var ac = field == "Current AC";
                return Labelled(label, InstantChoice(choices.Select(item => item.Label).ToArray(), index, picked =>
                {
                    var run = RunPowerCfg(ac ? "/setacvalueindex" : "/setdcvalueindex", "SCHEME_CURRENT", subgroup, setting, (choices[picked].Minutes * 60).ToString());
                    var apply = RunPowerCfg("/setactive", "SCHEME_CURRENT");
                    return run.GetAwaiter().GetResult().Length >= 0 && apply.GetAwaiter().GetResult().Length >= 0;
                }));
            }
            body.Children.Add(Timeout("Turn off the display · on battery", video, "Current DC", "SUB_VIDEO", "VIDEOIDLE"));
            body.Children.Add(Timeout("Turn off the display · plugged in", video, "Current AC", "SUB_VIDEO", "VIDEOIDLE"));
            body.Children.Add(Timeout("Put the computer to sleep · on battery", sleep, "Current DC", "SUB_SLEEP", "STANDBYIDLE"));
            body.Children.Add(Timeout("Put the computer to sleep · plugged in", sleep, "Current AC", "SUB_SLEEP", "STANDBYIDLE"));
            var fast = InstantToggle("Turn on fast startup (recommended)", () => ReadRegistryNumber(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled") is int value ? value != 0 : null, enabled =>
            {
                try { return RunNetworkPowerShell($"Set-ItemProperty 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Power' HiberbootEnabled {(enabled ? 1 : 0)} -Type DWord").GetAwaiter().GetResult() == 0; }
                catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { return false; }
            });
            body.Children.Add(fast);
            var tools = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            tools.Children.Add(Capsule("", "Duplicate this plan", async () =>
            {
                var result = await RunPowerCfg("/duplicatescheme", "SCHEME_CURRENT");
                Notify(result.Length > 0 ? "Plan duplicated." : "Windows could not duplicate the plan.");
            }));
            tools.Children.Add(Capsule("", "Turn hibernation on", async () => Notify(await RunHibernate(true))));
            tools.Children.Add(Capsule("", "Turn hibernation off", async () => Notify(await RunHibernate(false))));
            foreach (var child in tools.Children.OfType<FrameworkElement>()) child.Margin = new Thickness(0, 0, 8, 8);
            body.Children.Add(tools);
        }
    }

    async Task<string> RunHibernate(bool on)
    {
        if (!ConfirmWindowsChange("Microsoft.PowerOptions", on ? "Turn hibernation on" : "Turn hibernation off", "Hibernation",
            on ? "Windows reserves disk space to save your session when it hibernates." : "Windows frees the hibernation file and turns off fast startup.", on ? "Turn on" : "Turn off")) return "Cancelled.";
        try
        {
            var exit = await WindowsManagementQuery.RunApprovedTool("powercfg.exe", ["/hibernate", on ? "on" : "off"]);
            return exit == 0 ? (on ? "Hibernation is on." : "Hibernation is off.") : "Windows could not change hibernation.";
        }
        catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { return ManagementOperationFailure(error); }
    }

    // ---- Devices and Printers ----

    FrameworkElement BuildPrinterListSection()
    {
        var page = new StackPanel();
        var printers = new StackPanel();
        var devices = new StackPanel();
        page.Children.Add(AppletSection("Printers and faxes", printers));
        page.Children.Add(AppletSection("Devices", devices));
        printers.Children.Add(Text("Reading printers…", 12.5, Muted));
        devices.Children.Add(Text("Reading devices…", 12.5, Muted));
        page.Loaded += (_, _) => { _ = LoadPrinters(); _ = LoadDevices(); };
        return page;

        async Task LoadPrinters()
        {
            List<JsonElement> rows;
            try { rows = JsonRows(await ReadPowerShell("Get-CimInstance Win32_Printer | ForEach-Object { [pscustomobject]@{ Name=$_.Name; Default=[bool]$_.Default; Offline=[bool]$_.WorkOffline; Port=$_.PortName; Driver=$_.DriverName; Jobs=[int]$_.JobCountSinceLastReset; Status=[string]$_.PrinterStatus } } | ConvertTo-Json -Compress")); }
            catch (Exception error) when (error is IOException or Win32Exception or JsonException)
            { printers.Children.Clear(); printers.Children.Add(Text("Windows could not read the printer list.", 12.5, Muted)); return; }
            printers.Children.Clear();
            if (rows.Count == 0) printers.Children.Add(Text("No printers are installed.", 12.5, Muted));
            foreach (var row in rows)
            {
                var name = Field(row, "Name");
                var quoted = PowerShellQuote(name);
                var isDefault = Field(row, "Default") == "True";
                var card = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
                var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
                Button Action(string glyph, string label, Action click) { var b = Capsule(glyph, label, click); b.Margin = new Thickness(6, 2, 0, 2); return b; }
                if (!isDefault)
                    actions.Children.Add(Action("", "Set as default", async () =>
                    {
                        var exit = await Task.Run(async () => { try { await ReadPowerShell($"(Get-CimInstance Win32_Printer -Filter \"Name='{name.Replace("'", "''")}'\") | Invoke-CimMethod -MethodName SetDefaultPrinter | Out-Null"); return 0; } catch (Exception error) when (error is IOException or Win32Exception) { return 1; } });
                        Notify(exit == 0 ? name + " is now the default printer." : "Windows could not change the default printer.");
                        await LoadPrinters();
                    }));
                actions.Children.Add(Action("", "Print a test page", async () =>
                {
                    try { await ReadPowerShell($"(Get-CimInstance Win32_Printer -Filter \"Name='{name.Replace("'", "''")}'\") | Invoke-CimMethod -MethodName PrintTestPage | Out-Null"); Notify("Test page sent to " + name + "."); }
                    catch (Exception error) when (error is IOException or Win32Exception) { Notify("Windows could not print a test page."); }
                }));
                actions.Children.Add(Action("", "See what's printing", async () => await ShowPrintQueue(name)));
                actions.Children.Add(Action("", "Remove device", async () =>
                {
                    if (!ConfirmWindowsChange("Microsoft.DevicesAndPrinters", "Remove printer", name, "The printer is removed from this PC. You can add it again later.", "Remove")) return;
                    try
                    {
                        var exit = await RunNetworkPowerShell("Remove-Printer -Name " + quoted);
                        Notify(exit == 0 ? name + " removed." : "Windows could not remove that printer.");
                    }
                    catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { Notify(ManagementOperationFailure(error)); }
                    await LoadPrinters();
                }));
                Put(card, actions, Dock.Right);
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(Text(name + (isDefault ? "  (default)" : ""), 13.5, Ink, FontWeights.SemiBold));
                text.Children.Add(Text($"{(Field(row, "Offline") == "True" ? "Offline" : "Ready")}  ·  {Field(row, "Driver")}  ·  {Field(row, "Port")}", 11.5, Muted));
                Put(card, text);
                printers.Children.Add(card);
            }
            var add = Capsule("", "Add a network printer…", async () =>
            {
                var path = Prompt("Add a printer", "Enter the printer's network path, for example \\\\server\\printer", "", "Add")?.Trim();
                if (string.IsNullOrWhiteSpace(path)) return;
                try
                {
                    var exit = await RunNetworkPowerShell("Add-Printer -ConnectionName " + PowerShellQuote(path));
                    Notify(exit == 0 ? "Printer added." : "Windows could not add that printer.");
                }
                catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { Notify(ManagementOperationFailure(error)); }
                await LoadPrinters();
            });
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Margin = new Thickness(0, 6, 0, 0);
            printers.Children.Add(add);
        }

        async Task LoadDevices()
        {
            try
            {
                var rows = JsonRows(await ReadPowerShell("Get-PnpDevice -PresentOnly -Class Mouse,Keyboard,Monitor,Bluetooth,Camera,AudioEndpoint,Image -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName } | Sort-Object Class,FriendlyName | ForEach-Object { [pscustomobject]@{ Name=$_.FriendlyName; Class=[string]$_.Class; Status=[string]$_.Status } } | ConvertTo-Json -Compress"));
                devices.Children.Clear();
                foreach (var group in rows.GroupBy(row => Field(row, "Class")))
                {
                    devices.Children.Add(Text(group.Key switch { "AudioEndpoint" => "Audio", "Image" => "Imaging devices", "Monitor" => "Monitors", "Mouse" => "Mice", "Keyboard" => "Keyboards", "Camera" => "Cameras", _ => group.Key }, 12.5, Muted, FontWeights.SemiBold));
                    foreach (var row in group)
                    {
                        var line = Text(Field(row, "Name") + (Field(row, "Status") is "OK" ? "" : "  ·  " + Field(row, "Status")), 13, Ink);
                        line.Margin = new Thickness(0, 3, 0, 3);
                        devices.Children.Add(line);
                    }
                }
                if (rows.Count == 0) devices.Children.Add(Text("Windows did not list any devices.", 12.5, Muted));
            }
            catch (Exception error) when (error is IOException or Win32Exception or JsonException)
            { devices.Children.Clear(); devices.Children.Add(Text("Windows could not read the device list.", 12.5, Muted)); }
        }
    }

    async Task ShowPrintQueue(string printer)
    {
        try
        {
            var rows = JsonRows(await ReadPowerShell($"Get-PrintJob -PrinterName {PowerShellQuote(printer)} | ForEach-Object {{ [pscustomobject]@{{ Id=$_.Id; Document=$_.DocumentName; Status=[string]$_.JobStatus; Pages=$_.TotalPages }} }} | ConvertTo-Json -Compress"));
            var message = rows.Count == 0 ? "There are no documents waiting to print." :
                string.Join(Environment.NewLine, rows.Select(row => $"{Field(row, "Document")}  ·  {Field(row, "Status")}  ·  {Field(row, "Pages")} pages"));
            ShowActionMessage("Printing on " + printer, message);
            if (rows.Count > 0 && ConfirmAction("Printing on " + printer, "Cancel all documents?", "Every waiting document for this printer is cancelled.", "Cancel all", "", destructive: true))
            {
                var exit = await RunNetworkPowerShell($"Get-PrintJob -PrinterName {PowerShellQuote(printer)} | Remove-PrintJob");
                Notify(exit == 0 ? "Print jobs cancelled." : "Windows could not cancel the print jobs.");
            }
        }
        catch (Exception error) when (error is IOException or Win32Exception or JsonException) { Notify("Windows could not read the print queue."); }
    }
}
