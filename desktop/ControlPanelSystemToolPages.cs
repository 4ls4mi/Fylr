using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Fylr;

// Control Panel items for security, backup, storage, devices and mail, drawn in Fylr's interface.
sealed partial class FylrWindow
{
    FrameworkElement? BuildSystemToolApplet(string canonical) => canonical.ToUpperInvariant() switch
    {
        "MICROSOFT.AUTOPLAY" => BuildAutoPlayApplet(),
        "MICROSOFT.COLORMANAGEMENT" => BuildColorManagementApplet(),
        "MICROSOFT.FILEHISTORY" => BuildFileHistoryApplet(),
        "MICROSOFT.BACKUPANDRESTORE" => BuildBackupAndRestoreApplet(),
        "MICROSOFT.PHONEANDMODEM" => BuildPhoneAndModemApplet(),
        "MICROSOFT.REMOTEAPPANDDESKTOPCONNECTIONS" => BuildRemoteAppApplet(),
        "MICROSOFT.ACTIONCENTER" or "MICROSOFT.SECURITYANDMAINTENANCE" => BuildSecurityAndMaintenanceApplet(),
        "MICROSOFT.STORAGESPACES" => BuildStorageSpacesApplet(),
        "MICROSOFT.SYNCCENTER" => BuildSyncCenterApplet(),
        "MICROSOFT.WORKFOLDERS" => BuildWorkFoldersApplet(),
        "MICROSOFT.MAIL" or "{A0D4CD32-5D5D-4F72-BAAA-767A7AD6BAC5}" => BuildMailApplet(),
        _ => null
    };

    // ---- Shared helpers ----

    static string? ReadRegistryString(RegistryKey root, string path, string? name)
    {
        try { using var key = root.OpenSubKey(path); return key?.GetValue(name)?.ToString(); }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    static int? ReadRegistryNumber(RegistryKey root, string path, string name)
    {
        try { using var key = root.OpenSubKey(path); return key?.GetValue(name) is int value ? value : null; }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    static bool WriteRegistryNumber(string path, string name, int value)
    {
        try { using var key = Registry.CurrentUser.CreateSubKey(path); key.SetValue(name, value, RegistryValueKind.DWord); return true; }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    // A switch that saves as soon as it is changed, the way Windows' own settings pages do.
    CheckBox InstantToggle(string label, Func<bool?> read, Func<bool, bool> write)
    {
        var box = new CheckBox { Content = label, Margin = new Thickness(0, 0, 0, 9) };
        var initial = read();
        box.IsChecked = initial == true;
        box.IsEnabled = initial.HasValue;
        var busy = false;
        void Changed()
        {
            if (busy) return;
            var wanted = box.IsChecked == true;
            if (write(wanted)) { Notify("Saved."); return; }
            busy = true;
            box.IsChecked = !wanted;
            busy = false;
            PlayFeedback(FeedbackCue.Error);
            Notify("Windows could not change “" + label + "”.");
        }
        box.Checked += (_, _) => Changed();
        box.Unchecked += (_, _) => Changed();
        return box;
    }

    ComboBox InstantChoice(string[] labels, int selected, Func<int, bool> write)
    {
        var combo = new ComboBox { ItemsSource = labels, SelectedIndex = selected, MinWidth = 260, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        var busy = false;
        var current = selected;
        combo.SelectionChanged += (_, _) =>
        {
            if (busy || combo.SelectedIndex < 0 || combo.SelectedIndex == current) return;
            if (write(combo.SelectedIndex)) { current = combo.SelectedIndex; Notify("Saved."); return; }
            busy = true;
            combo.SelectedIndex = current;
            busy = false;
            Notify("Windows could not save that choice.");
        };
        return combo;
    }

    FrameworkElement Labelled(string label, FrameworkElement control)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };
        panel.Children.Add(Text(label, 12.5, Muted));
        control.Margin = new Thickness(0, 3, 0, 8);
        panel.Children.Add(control);
        return panel;
    }

    static async Task<string> ReadPowerShell(string script)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell\\v1.0\\powershell.exe"))
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8
        };
        var wrapped = "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; $env:PSModulePath=Join-Path $PSHOME 'Modules';\n" + script;
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(wrapped)) })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Windows did not start the query.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        var text = await output.ConfigureAwait(false);
        await error.ConfigureAwait(false);
        if (process.ExitCode != 0) throw new IOException("Windows did not complete the query.");
        return text;
    }

    static List<JsonElement> JsonRows(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        using var document = JsonDocument.Parse(text);
        return (document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement.EnumerateArray().Select(e => e.Clone()) : [document.RootElement.Clone()]).ToList();
    }

    static string Field(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "";

    // ---- AutoPlay ----

    const string AutoPlayKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\AutoplayHandlers";
    const string AutoPlayMachineKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\AutoplayHandlers";

    static string AutoPlayHandlerName(string handler) => handler switch
    {
        "MSTakeNoAction" => "Take no action",
        "MSPromptEachTime" => "Ask me every time",
        "MSOpenFolder" => "Open folder to view files (File Explorer)",
        "MSPlayMediaOnArrival" => "Play (Windows Media Player)",
        "MSAutoRun" => "Run the program the disc provides",
        "MSCDBurningOnArrival" or "MSDVDBurningOnArrival" => "Burn files to disc (File Explorer)",
        "MSEnhancedStorageHandler" => "Open enhanced storage",
        "MSDoDxp" => "Import pictures and videos",
        _ => handler.StartsWith("MS", StringComparison.Ordinal) ? handler[2..] : handler
    };

    FrameworkElement BuildAutoPlayApplet()
    {
        var page = new StackPanel();
        var general = new StackPanel();
        general.Children.Add(InstantToggle("Use AutoPlay for all media and devices",
            () => ReadRegistryNumber(Registry.CurrentUser, AutoPlayKey, "DisableAutoplay") is int value ? value == 0 : true,
            enabled => WriteRegistryNumber(AutoPlayKey, "DisableAutoplay", enabled ? 0 : 1)));
        page.Children.Add(AppletSection("AutoPlay", general));

        var defaults = new StackPanel();
        (string Event, string Label)[] events =
        [
            ("StorageOnArrival", "Removable drive"), ("EnhancedStorageOnArrival", "Enhanced storage"), ("MixedContentOnArrival", "Mixed content"),
            ("ShowPicturesOnArrival", "Pictures"), ("PlayVideoFilesOnArrival", "Videos"), ("PlayMusicFilesOnArrival", "Music"),
            ("AutorunINFLegacyArrival", "Software and games"), ("UnknownContentOnArrival", "Unknown content"),
            ("PlayCDAudioOnArrival", "Audio CD"), ("PlayDVDMovieOnArrival", "DVD movie"), ("PlayBluRayOnArrival", "Blu-ray disc movie"),
            ("HandleCDBurningOnArrival", "Blank CD"), ("HandleDVDBurningOnArrival", "Blank DVD"), ("HandleBDBurningOnArrival", "Blank Blu-ray disc"),
            ("VideoCameraArrival", "Video camera"), ("WPD", "Portable devices and cameras")
        ];
        foreach (var (name, label) in events)
        {
            var handlers = new List<string> { "MSPromptEachTime", "MSTakeNoAction" };
            try
            {
                using var machine = Registry.LocalMachine.OpenSubKey(AutoPlayMachineKey + "\\EventHandlers\\" + name);
                if (machine != null)
                    foreach (var handler in machine.GetValueNames().Where(value => value.Length > 0))
                        if (!handlers.Contains(handler, StringComparer.OrdinalIgnoreCase)) handlers.Add(handler);
            }
            catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            var path = AutoPlayKey + "\\EventHandlersDefaultSelection\\" + name;
            var saved = ReadRegistryString(Registry.CurrentUser, path, null);
            if (string.IsNullOrEmpty(saved)) saved = "MSPromptEachTime";
            if (!handlers.Contains(saved, StringComparer.OrdinalIgnoreCase)) handlers.Add(saved);
            var index = handlers.FindIndex(value => value.Equals(saved, StringComparison.OrdinalIgnoreCase));
            defaults.Children.Add(Labelled(label, InstantChoice(handlers.Select(AutoPlayHandlerName).ToArray(), index, choice =>
            {
                try
                {
                    using var key = Registry.CurrentUser.CreateSubKey(path);
                    key.SetValue(null, handlers[choice], RegistryValueKind.String);
                    return true;
                }
                catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
            })));
        }
        page.Children.Add(AppletSection("Choose AutoPlay defaults", defaults));
        return page;
    }

    // ---- Color Management ----

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool InstallColorProfileW(string? machine, string profile);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool UninstallColorProfileW(string? machine, string profile, bool delete);

    FrameworkElement BuildColorManagementApplet()
    {
        var page = new StackPanel();
        var devices = new StackPanel();
        var list = new StackPanel();
        page.Children.Add(AppletSection("Display devices", devices));
        page.Children.Add(AppletSection("Installed color profiles", list));
        var folder = Path.Combine(Environment.SystemDirectory, "spool", "drivers", "color");
        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        void Reload()
        {
            list.Children.Clear();
            list.Children.Add(tools);
            string[] profiles;
            try
            {
                profiles = Directory.Exists(folder)
                    ? Directory.EnumerateFiles(folder).Where(file => file.EndsWith(".icm", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".icc", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(file => file, StringComparer.CurrentCultureIgnoreCase).ToArray()
                    : [];
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { profiles = []; }
            foreach (var profile in profiles)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var remove = Capsule("", "Remove", () =>
                {
                    if (!ConfirmWindowsChange("Microsoft.ColorManagement", "Remove color profile", Path.GetFileName(profile),
                        "The profile is uninstalled from this PC. Displays that use it fall back to another profile.", "Remove")) return;
                    Notify(UninstallColorProfileW(null, Path.GetFileName(profile), false) ? "Profile removed." : "Windows could not remove that profile. Try running Fylr as administrator.");
                    Reload();
                });
                remove.Margin = new Thickness(10, 0, 0, 0);
                Put(row, remove, Dock.Right);
                var size = new FileInfo(profile).Length;
                var text = new StackPanel();
                text.Children.Add(Text(Path.GetFileName(profile), 13, Ink, FontWeights.SemiBold));
                text.Children.Add(Text(SizeText(size), 11.5, Muted));
                Put(row, text);
                list.Children.Add(row);
            }
            if (profiles.Length == 0) list.Children.Add(Text("No color profiles were found.", 12.5, Muted));
        }
        var add = Capsule("", "Install a profile…", () =>
        {
            var path = ChoosePath("Choose a color profile to install", null, ("Color profiles", [".icc", ".icm"]));
            if (path == null) return;
            Notify(InstallColorProfileW(null, path) ? "Profile installed." : "Windows could not install that profile.");
            Reload();
        });
        add.Margin = new Thickness(0, 0, 8, 0);
        tools.Children.Add(add);
        tools.Children.Add(Capsule("", "Show the profile folder", () => Navigate(folder)));
        Reload();
        _ = LoadMonitors();
        return page;

        async Task LoadMonitors()
        {
            try
            {
                var rows = JsonRows(await ReadPowerShell("Get-CimInstance Win32_VideoController | ForEach-Object { [pscustomobject]@{ Name=$_.Name; Mode=\"$($_.CurrentHorizontalResolution) x $($_.CurrentVerticalResolution) at $($_.CurrentRefreshRate) Hz\"; Bits=$_.CurrentBitsPerPixel } } | ConvertTo-Json -Compress"));
                if (!page.IsLoaded && !devices.IsLoaded && false) return;
                devices.Children.Clear();
                foreach (var row in rows)
                    devices.Children.Add(AppletFacts(("Graphics adapter", Field(row, "Name")), ("Current mode", Field(row, "Mode")), ("Color depth", Field(row, "Bits") + " bits")));
                if (rows.Count == 0) devices.Children.Add(Text("Windows did not report any display adapters.", 12.5, Muted));
            }
            catch (Exception error) when (error is IOException or Win32Exception or JsonException) { devices.Children.Add(Text("Windows could not read the display devices.", 12.5, Muted)); }
        }
    }

    // ---- File History ----

    FrameworkElement BuildFileHistoryApplet()
    {
        var page = new StackPanel();
        var status = new StackPanel();
        page.Children.Add(AppletSection("File History", status));
        var service = ReadServiceState("fhsvc");
        status.Children.Add(AppletFacts(
            ("File History service", service ?? "Not available"),
            ("Backs up", "Libraries, Desktop, Contacts and Favorites"),
            ("Needs", "A drive or network location that is not your Windows drive")));
        var tools = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        tools.Children.Add(ToolCard("", "Turn on or configure File History", "Choose the backup drive, what to back up and how often. Windows runs its own setup for this.", () => StartWindowsTool("FileHistory.exe")));
        tools.Children.Add(ToolCard("", "Restore personal files", "Browse versions of your files and put back an earlier one.", () => StartWindowsTool("FileHistory.exe")));
        status.Children.Add(tools);
        return page;
    }

    static string? ReadServiceState(string name) => ReadRegistryNumber(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\" + name, "Start") switch
    {
        2 => "Starts automatically", 3 => "Starts when needed", 4 => "Disabled", 0 or 1 => "Starts with the system", _ => null
    };

    static IEnumerable<JsonElement> Items(JsonElement element) =>
        element.ValueKind == JsonValueKind.Array ? element.EnumerateArray().ToList() : [element];

    // ---- Backup and Restore (Windows 7) ----

    FrameworkElement BuildBackupAndRestoreApplet()
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        wrap.Children.Add(ToolCard("", "Set up or change backup", "Choose where to save backups and what to include.", () => StartWindowsTool("sdclt.exe", "/configure")));
        wrap.Children.Add(ToolCard("", "Back up now", "Run the configured backup immediately.", () => StartWindowsTool("sdclt.exe", "/kickoffjob")));
        wrap.Children.Add(ToolCard("", "Restore my files", "Put back files from a backup.", () => StartWindowsTool("sdclt.exe", "/restorewizard")));
        wrap.Children.Add(ToolCard("", "Create a system image", "Save a full copy of the drives Windows needs to run.", () => StartWindowsTool("sdclt.exe", "/blbbackupwizard")));
        wrap.Children.Add(ToolCard("", "Create a system repair disc", "Make a disc that can start the PC and repair Windows.", () => StartWindowsTool("recdisc.exe")));
        return AppletSection("Back up or restore your files", wrap);
    }

    // ---- Phone and Modem ----

    FrameworkElement BuildPhoneAndModemApplet()
    {
        var page = new StackPanel();
        var modems = new StackPanel();
        var rules = new StackPanel();
        page.Children.Add(AppletSection("Modems", modems));
        page.Children.Add(AppletSection("Dialing rules", rules));
        _ = Load();
        return page;

        async Task Load()
        {
            try
            {
                var rows = JsonRows(await ReadPowerShell("Get-CimInstance Win32_POTSModem | ForEach-Object { [pscustomobject]@{ Name=$_.Name; Port=$_.AttachedTo; Status=$_.Status } } | ConvertTo-Json -Compress"));
                foreach (var row in rows) modems.Children.Add(AppletFacts(("Modem", Field(row, "Name")), ("Attached to", Field(row, "Port")), ("Status", Field(row, "Status"))));
                if (rows.Count == 0) modems.Children.Add(Text("No modems are installed on this PC.", 12.5, Muted));
            }
            catch (Exception error) when (error is IOException or Win32Exception or JsonException) { modems.Children.Add(Text("Windows could not read the modem list.", 12.5, Muted)); }
            try
            {
                using var locations = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Telephony\Locations");
                var any = false;
                if (locations != null)
                    foreach (var name in locations.GetSubKeyNames())
                    {
                        using var location = locations.OpenSubKey(name);
                        if (location == null) continue;
                        any = true;
                        rules.Children.Add(AppletFacts(("Location", location.GetValue("Name")?.ToString()), ("Area code", location.GetValue("AreaCode")?.ToString()),
                            ("Country or region code", location.GetValue("Country")?.ToString()), ("Dial a prefix for outside lines", location.GetValue("OutsideAccess")?.ToString() is { Length: > 0 } outside ? outside : "None")));
                    }
                if (!any) rules.Children.Add(Text("No dialing locations are set up.", 12.5, Muted));
            }
            catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            { rules.Children.Add(Text("Windows could not read the dialing rules.", 12.5, Muted)); }
            rules.Children.Add(ToolCard("", "Edit dialing rules and add modems", "Opens Windows' dialing-rules editor.", () => StartWindowsTool("telephon.cpl")));
        }
    }

    // ---- RemoteApp and Desktop Connections ----

    FrameworkElement BuildRemoteAppApplet()
    {
        var page = new StackPanel();
        var list = new StackPanel();
        page.Children.Add(AppletSection("Your connections", list));
        var found = 0;
        try
        {
            using var feeds = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Workspaces\Feeds");
            if (feeds != null)
                foreach (var name in feeds.GetSubKeyNames())
                {
                    using var feed = feeds.OpenSubKey(name);
                    found++;
                    list.Children.Add(AppletFacts(("Name", feed?.GetValue("Name")?.ToString() ?? name), ("Feed", feed?.GetValue("FeedUrl")?.ToString() ?? feed?.GetValue("Url")?.ToString())));
                }
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        if (found == 0) list.Children.Add(Text("You have no RemoteApp or desktop connections.", 12.5, Muted));
        var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        wrap.Children.Add(ToolCard("", "Set up a new connection", "Enter the email address or feed URL your organization gave you.", () => StartWindowsTool("ms-settings:workplace")));
        wrap.Children.Add(ToolCard("", "Remote Desktop Connection", "Connect to another PC.", () => StartWindowsTool("mstsc.exe")));
        list.Children.Add(wrap);
        return page;
    }

    // ---- Security and Maintenance ----

    FrameworkElement BuildSecurityAndMaintenanceApplet()
    {
        var page = new StackPanel();
        var security = new StackPanel();
        var uac = new StackPanel();
        var maintenance = new StackPanel();
        page.Children.Add(AppletSection("Security", security));
        page.Children.Add(AppletSection("User Account Control", uac));
        page.Children.Add(AppletSection("Maintenance", maintenance));
        security.Children.Add(Text("Reading security status…", 12.5, Muted));
        _ = Load();
        BuildUac();
        return page;

        async Task Load()
        {
            try
            {
                var text = await ReadPowerShell(
                    "$av=@(Get-CimInstance -Namespace root/SecurityCenter2 -ClassName AntiVirusProduct | ForEach-Object { [pscustomobject]@{ Name=$_.displayName; State=[int]$_.productState } });" +
                    "$fw=@(Get-NetFirewallProfile | ForEach-Object { [pscustomobject]@{ Name=[string]$_.Name; Enabled=[string]$_.Enabled } });" +
                    "$smart=(Get-ItemProperty 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer' -Name SmartScreenEnabled -ErrorAction SilentlyContinue).SmartScreenEnabled;" +
                    "$upd=(Get-HotFix | Sort-Object InstalledOn -Descending | Select-Object -First 1);" +
                    "[pscustomobject]@{ AV=$av; FW=$fw; Smart=[string]$smart; Hotfix=[string]$upd.HotFixID; Installed=[string]$upd.InstalledOn } | ConvertTo-Json -Compress -Depth 4");
                using var document = JsonDocument.Parse(text);
                var root = document.RootElement;
                security.Children.Clear();
                var facts = new List<(string, string?)>();
                if (root.TryGetProperty("AV", out var av))
                    foreach (var item in Items(av))
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        var state = item.GetProperty("State").GetInt32();
                        var on = ((state >> 12) & 0xF) == 1;
                        var current = ((state >> 4) & 0xF) == 0;
                        facts.Add(("Virus protection · " + Field(item, "Name"), (on ? "On" : "Off") + (current ? ", up to date" : ", out of date")));
                    }
                if (!facts.Any()) facts.Add(("Virus protection", "No antivirus product was reported"));
                if (root.TryGetProperty("FW", out var fw))
                    foreach (var item in Items(fw))
                        if (item.ValueKind == JsonValueKind.Object)
                            facts.Add(("Firewall · " + Field(item, "Name"), Field(item, "Enabled") is "True" ? "On" : "Off"));
                facts.Add(("SmartScreen", Field(root, "Smart") switch { "Off" => "Off", "" => "Managed by Windows Security", var value => value }));
                facts.Add(("Latest installed update", Field(root, "Hotfix") is { Length: > 0 } fix ? fix + (Field(root, "Installed") is { Length: > 0 } when ? " (" + when.Split(' ')[0] + ")" : "") : "None reported"));
                security.Children.Add(AppletFacts(facts.ToArray()));
                security.Children.Add(ToolCard("", "Open Windows Security", "Virus and threat protection, account protection and device security.", () => StartWindowsTool("windowsdefender:")));
            }
            catch (Exception error) when (error is IOException or Win32Exception or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                security.Children.Clear();
                security.Children.Add(Text("Windows could not read the security status.", 12.5, Muted));
            }
            var wrap = new WrapPanel();
            wrap.Children.Add(ToolCard("", "Check for Windows updates", "", () => StartWindowsTool("ms-settings:windowsupdate")));
            wrap.Children.Add(ToolCard("", "Backup and Restore", "", () => Navigate(AppletLocation("Microsoft.BackupAndRestore"))));
            wrap.Children.Add(ToolCard("", "Troubleshooting", "", () => Navigate(AppletLocation("Microsoft.Troubleshooting"))));
            maintenance.Children.Add(wrap);
        }

        void BuildUac()
        {
            string[] levels = ["Never notify", "Notify me only when apps try to make changes (do not dim my desktop)", "Notify me only when apps try to make changes (default)", "Always notify"];
            const string systemKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
            var enabled = ReadRegistryNumber(Registry.LocalMachine, systemKey, "EnableLUA") != 0;
            var admin = ReadRegistryNumber(Registry.LocalMachine, systemKey, "ConsentPromptBehaviorAdmin") ?? 5;
            var secure = ReadRegistryNumber(Registry.LocalMachine, systemKey, "PromptOnSecureDesktop") ?? 1;
            var index = !enabled || admin == 0 ? 0 : admin == 5 && secure == 0 ? 1 : admin == 2 ? 3 : 2;
            var combo = new ComboBox { ItemsSource = levels, SelectedIndex = index, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8) };
            var apply = Capsule("", "Apply", () => { });
            apply.IsEnabled = false;
            apply.HorizontalAlignment = HorizontalAlignment.Left;
            combo.SelectionChanged += (_, _) => apply.IsEnabled = combo.SelectedIndex != index;
            apply.Click += async (_, _) =>
            {
                var choice = combo.SelectedIndex;
                var (admin2, secure2, lua) = choice switch { 0 => (0, 0, 1), 1 => (5, 0, 1), 2 => (5, 1, 1), _ => (2, 1, 1) };
                if (!ConfirmWindowsChange("Microsoft.ActionCenter", "Change User Account Control", levels[choice],
                    "This changes when Windows asks for permission before apps make changes. Some changes need a restart.", "Apply")) return;
                var script = $"$k='HKLM:\\{systemKey}'; Set-ItemProperty $k ConsentPromptBehaviorAdmin {admin2} -Type DWord; Set-ItemProperty $k PromptOnSecureDesktop {secure2} -Type DWord; Set-ItemProperty $k EnableLUA {lua} -Type DWord";
                try
                {
                    var exit = await RunNetworkPowerShell(script);
                    Notify(exit == 0 ? "User Account Control updated." : "Windows could not update User Account Control.");
                    if (exit == 0) { index = choice; apply.IsEnabled = false; }
                }
                catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { Notify(ManagementOperationFailure(error)); }
            };
            uac.Children.Add(Text("Choose when you are told about changes to your PC.", 12.5, Muted));
            uac.Children.Add(combo);
            uac.Children.Add(apply);
        }
    }

    // ---- Storage Spaces ----

    FrameworkElement BuildStorageSpacesApplet()
    {
        var page = new StackPanel();
        var pools = new StackPanel();
        var disks = new StackPanel();
        page.Children.Add(AppletSection("Storage pools and storage spaces", pools));
        page.Children.Add(AppletSection("Physical drives", disks));
        _ = Load();
        return page;

        async Task Load()
        {
            try
            {
                var poolRows = JsonRows(await ReadPowerShell("Get-StoragePool | Where-Object { -not $_.IsPrimordial } | ForEach-Object { [pscustomobject]@{ Name=$_.FriendlyName; Health=[string]$_.HealthStatus; Size=[string]$_.Size; Allocated=[string]$_.AllocatedSize } } | ConvertTo-Json -Compress"));
                foreach (var row in poolRows)
                    pools.Children.Add(AppletFacts(("Pool", Field(row, "Name")), ("Health", Field(row, "Health")),
                        ("Size", long.TryParse(Field(row, "Size"), out var size) ? SizeText(size) : ""), ("Used", long.TryParse(Field(row, "Allocated"), out var used) ? SizeText(used) : "")));
                if (poolRows.Count == 0) pools.Children.Add(Text("No storage pools are set up on this PC.", 12.5, Muted));
                var diskRows = JsonRows(await ReadPowerShell("Get-PhysicalDisk | ForEach-Object { [pscustomobject]@{ Name=$_.FriendlyName; Media=[string]$_.MediaType; Bus=[string]$_.BusType; Health=[string]$_.HealthStatus; Size=[string]$_.Size; Pool=[string]$_.CanPool } } | ConvertTo-Json -Compress"));
                foreach (var row in diskRows)
                    disks.Children.Add(AppletFacts(("Drive", Field(row, "Name")), ("Type", Field(row, "Media") + " · " + Field(row, "Bus")), ("Health", Field(row, "Health")),
                        ("Size", long.TryParse(Field(row, "Size"), out var bytes) ? SizeText(bytes) : ""), ("Can be pooled", Field(row, "Pool") == "True" ? "Yes" : "No")));
                if (diskRows.Count == 0) disks.Children.Add(Text("Windows did not report any physical drives.", 12.5, Muted));
            }
            catch (Exception error) when (error is IOException or Win32Exception or JsonException)
            { pools.Children.Add(Text("Windows could not read the storage configuration.", 12.5, Muted)); }
            pools.Children.Add(ToolCard("", "Create a new pool and storage space", "Pick the drives and the resiliency. Windows runs its own wizard because this erases the drives you choose.", () => ControlPanelView.OpenControlPanel("Microsoft.StorageSpaces")));
        }
    }

    // ---- Sync Center ----

    FrameworkElement BuildSyncCenterApplet()
    {
        var page = new StackPanel();
        var body = new StackPanel();
        page.Children.Add(AppletSection("Offline Files", body));
        _ = Load();
        return page;

        async Task Load()
        {
            try
            {
                var rows = JsonRows(await ReadPowerShell("Get-CimInstance Win32_OfflineFilesCache | ForEach-Object { [pscustomobject]@{ Enabled=[bool]$_.Enabled; Active=[bool]$_.Active; Location=[string]$_.Location } } | ConvertTo-Json -Compress"));
                var row = rows.FirstOrDefault();
                var on = row.ValueKind != JsonValueKind.Undefined && Field(row, "Enabled") == "True";
                body.Children.Add(AppletFacts(("Offline Files", on ? "Enabled" : "Disabled"), ("Cache location", row.ValueKind != JsonValueKind.Undefined ? Field(row, "Location") : ""),
                    ("Sync partnerships", "None set up")));
                var toggle = Capsule(on ? "" : "", on ? "Disable offline files" : "Enable offline files", async () =>
                {
                    if (!ConfirmWindowsChange("Microsoft.SyncCenter", on ? "Disable offline files" : "Enable offline files", "Offline Files",
                        "Windows needs to restart before this takes effect.", on ? "Disable" : "Enable")) return;
                    try
                    {
                        var exit = await RunNetworkPowerShell("$c=Get-CimInstance -ClassName Win32_OfflineFilesCache; Invoke-CimMethod -InputObject $c -MethodName Enable -Arguments @{ Enable=$" + (on ? "false" : "true") + " } | Out-Null");
                        Notify(exit == 0 ? "Done. Restart Windows to finish the change." : "Windows could not change Offline Files.");
                    }
                    catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { Notify(ManagementOperationFailure(error)); }
                });
                toggle.Margin = new Thickness(0, 10, 0, 0);
                toggle.HorizontalAlignment = HorizontalAlignment.Left;
                body.Children.Add(toggle);
            }
            catch (Exception error) when (error is IOException or Win32Exception or JsonException)
            { body.Children.Add(Text("Windows could not read the Offline Files status.", 12.5, Muted)); }
        }
    }

    // ---- Work Folders ----

    FrameworkElement BuildWorkFoldersApplet()
    {
        var page = new StackPanel();
        var body = new StackPanel();
        page.Children.Add(AppletSection("Work Folders", body));
        var root = ReadRegistryString(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\WorkFolders", "RootFolder")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Work Folders");
        var setUp = Directory.Exists(root) && ReadRegistryString(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\WorkFolders", "RootFolder") != null;
        body.Children.Add(AppletFacts(("Status", setUp ? "Set up" : "Not set up"), ("Folder", setUp ? root : "Created when you set up Work Folders")));
        var wrap = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (setUp) wrap.Children.Add(ToolCard("", "Open Work Folders", root, () => Navigate(root)));
        wrap.Children.Add(ToolCard("", setUp ? "Manage Work Folders" : "Set up Work Folders", "Sign in with the address your organization gave you.", () => StartWindowsTool("WorkFolders.exe")));
        body.Children.Add(wrap);
        return page;
    }

    // ---- Mail (Microsoft Outlook) ----

    FrameworkElement BuildMailApplet()
    {
        var page = new StackPanel();
        var body = new StackPanel();
        page.Children.Add(AppletSection("Mail profiles", body));
        string? profilesPath = null;
        foreach (var version in new[] { "16.0", "15.0", "14.0" })
        {
            var path = @"Software\Microsoft\Office\" + version + @"\Outlook\Profiles";
            using var key = Registry.CurrentUser.OpenSubKey(path);
            if (key != null) { profilesPath = path; break; }
        }
        void Reload()
        {
            body.Children.Clear();
            var names = new List<string>();
            if (profilesPath != null)
                using (var key = Registry.CurrentUser.OpenSubKey(profilesPath))
                    names = key?.GetSubKeyNames().OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList() ?? [];
            if (names.Count == 0) body.Children.Add(Text("No Microsoft Outlook mail profiles were found on this PC.", 12.5, Muted));
            foreach (var name in names)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var remove = Capsule("", "Remove", () =>
                {
                    if (!ConfirmWindowsChange("Microsoft.Mail", "Remove mail profile", name,
                        "The profile and its account settings are deleted from this PC. Mail stored on the server is not affected.", "Remove", requiresElevation: false)) return;
                    try { Registry.CurrentUser.DeleteSubKeyTree(profilesPath + "\\" + name, false); Notify("Profile removed."); }
                    catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { Notify("Windows could not remove that profile."); }
                    Reload();
                });
                remove.Margin = new Thickness(10, 0, 0, 0);
                Put(row, remove, Dock.Right);
                Put(row, Text(name, 13.5, Ink, FontWeights.SemiBold));
                body.Children.Add(row);
            }
            var startup = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            startup.Children.Add(Text("When starting Microsoft Outlook, use this profile:", 12.5, Muted));
            var prompt = ReadRegistryNumber(Registry.CurrentUser, profilesPath == null ? "" : profilesPath[..profilesPath.LastIndexOf('\\')], "PromptForProfile");
            startup.Children.Add(InstantChoice(["Prompt for a profile to be used", "Always use this profile"], prompt == 1 ? 0 : 1, choice =>
                profilesPath != null && WriteRegistryNumber(profilesPath[..profilesPath.LastIndexOf('\\')], "PromptForProfile", choice == 0 ? 1 : 0)));
            body.Children.Add(startup);
            var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            wrap.Children.Add(ToolCard("", "Add or edit profiles and accounts", "Opens Outlook's profile and account setup.", () => StartWindowsTool("outlook.exe", "/manageprofiles")));
            body.Children.Add(wrap);
        }
        Reload();
        return page;
    }
}
