using System;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    static readonly string[] SharingStates = ["Leave unchanged", "Turn on", "Turn off"];

    FrameworkElement BuildNetworkSharingCenter()
    {
        var page = new StackPanel();
        var links = new StackPanel();
        var connections = new StackPanel();
        links.Children.Add(NetworkPageButton("Fylr.NetworkConnections", "Change adapter settings", "View adapters, addresses, and connection state."));
        links.Children.Add(NetworkPageButton("Fylr.AdvancedSharingSettings", "Change advanced sharing settings", "Control network discovery and file and printer sharing by profile."));
        links.Children.Add(NetworkPageButton("Fylr.MediaStreamingOptions", "Media streaming options", "Manage Windows media sharing from Fylr."));
        links.Children.Add(NetworkPageButton(ControlPanelView.FindApplet("Microsoft.PowerOptions")?.Canonical ?? "Fylr.PowerOptions",
            "Choose power options", "View and change the active Windows power plan."));

        page.Children.Add(AppletSection("Additional network settings", links));

        var active = new StackPanel();
        var refresh = ButtonFor("Refresh network status", RefreshActiveNetworks);
        refresh.HorizontalAlignment = HorizontalAlignment.Left;
        refresh.Margin = new Thickness(0, 0, 0, 8);
        active.Children.Add(refresh);
        active.Children.Add(connections);
        page.Children.Add(AppletSection("View your active networks", active));

        void RefreshActiveNetworks()
        {
            connections.Children.Clear();
            try
            {
                var adapters = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(adapter => adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                        adapter.OperationalStatus == OperationalStatus.Up)
                    .OrderBy(adapter => adapter.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToArray();
                foreach (var adapter in adapters)
                {
                    string? addresses = null;
                    string? gateway = null;
                    try
                    {
                        var properties = adapter.GetIPProperties();
                        addresses = string.Join(", ", properties.UnicastAddresses.Select(item => item.Address.ToString()));
                        gateway = string.Join(", ", properties.GatewayAddresses.Select(item => item.Address.ToString())
                            .Where(value => value != "0.0.0.0" && value != "::"));
                    }
                    catch (NetworkInformationException) { }
                    connections.Children.Add(AppletSection(adapter.Name, AppletFacts(
                        ("Status", "Connected"),
                        ("Network type", adapter.NetworkInterfaceType.ToString()),
                        ("IP addresses", addresses),
                        ("Default gateway", gateway))));
                }
                if (adapters.Length == 0)
                    connections.Children.Add(Text("No active network connections were found.", 13, Muted));
            }
            catch (NetworkInformationException)
            {
                connections.Children.Add(Text("Windows could not read the network adapter status.", 13, Muted));
            }
        }

        var seeAlso = new StackPanel();
        seeAlso.Children.Add(NetworkPageButton(ControlPanelView.FindApplet("Microsoft.InternetOptions")?.Canonical ?? "Fylr.InternetOptions",
            "Internet Options", "Manage browser and connection settings in Fylr."));
        var firewall = ControlPanelView.FindApplet("Microsoft.WindowsDefenderFirewall") ??
            ControlPanelView.FindApplet("Microsoft.WindowsFirewall");
        seeAlso.Children.Add(NetworkPageButton(firewall?.Canonical ?? "Fylr.WindowsDefenderFirewall",
            "Windows Defender Firewall", "Review Windows firewall settings in Fylr."));
        page.Children.Add(AppletSection("See also", seeAlso));

        RefreshActiveNetworks();
        return page;
    }

    FrameworkElement BuildNetworkConnections()
    {
        var page = new StackPanel();
        var adapters = new StackPanel();
        var refresh = ButtonFor("Refresh adapters", RefreshAdapters);
        refresh.HorizontalAlignment = HorizontalAlignment.Left;
        refresh.Margin = new Thickness(0, 0, 0, 8);
        page.Children.Add(refresh);
        page.Children.Add(adapters);

        void RefreshAdapters()
        {
            adapters.Children.Clear();
            NetworkInterface[] all;
            try { all = NetworkInterface.GetAllNetworkInterfaces(); }
            catch (NetworkInformationException)
            {
                adapters.Children.Add(Text("Windows could not enumerate network adapters.", 13, Muted));
                return;
            }

            foreach (var adapter in all.Where(item => item.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .OrderByDescending(item => item.OperationalStatus == OperationalStatus.Up)
                .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var details = new StackPanel();
                var facts = new System.Collections.Generic.List<(string, string?)>
                {
                    ("Adapter", adapter.Description),
                    ("Status", AdapterStatus(adapter.OperationalStatus)),
                    ("Type", adapter.NetworkInterfaceType.ToString())
                };
                if (adapter.OperationalStatus == OperationalStatus.Up)
                {
                    if (adapter.Speed > 0)
                        facts.Add(("Link speed", adapter.Speed >= 1_000_000_000
                            ? $"{adapter.Speed / 1_000_000_000d:0.##} Gbit/s"
                            : $"{adapter.Speed / 1_000_000d:0.##} Mbit/s"));
                    try
                    {
                        var properties = adapter.GetIPProperties();
                        var addresses = properties.UnicastAddresses.Select(item => item.Address.ToString()).ToArray();
                        if (addresses.Length > 0) facts.Add(("IP addresses", string.Join(", ", addresses)));
                        var gateways = properties.GatewayAddresses.Select(item => item.Address.ToString())
                            .Where(value => value != "0.0.0.0" && value != "::").ToArray();
                        if (gateways.Length > 0) facts.Add(("Default gateway", string.Join(", ", gateways)));
                        var dns = properties.DnsAddresses.Select(item => item.ToString()).ToArray();
                        if (dns.Length > 0) facts.Add(("DNS servers", string.Join(", ", dns)));
                    }
                    catch (NetworkInformationException) { }
                }
                details.Children.Add(AppletFacts(facts.ToArray()));
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 9, 0, 0) };
                var enable = adapter.OperationalStatus != OperationalStatus.Up;
                var action = Capsule(enable ? "\uE774" : "\uE711", enable ? "Enable adapter" : "Disable adapter", async () =>
                {
                    if (!ConfirmWindowsChange("Fylr.NetworkConnections", enable ? "Enable network adapter" : "Disable network adapter",
                        adapter.Name, enable ? "This will enable the selected Windows network adapter." : "This will disconnect the selected Windows network adapter.",
                        enable ? "Enable" : "Disable")) return;
                    try
                    {
                        var quoted = adapter.Name.Replace("'", "''", StringComparison.Ordinal);
                        var command = $"$ErrorActionPreference='Stop'; if ({(enable ? "$true" : "$false")}) {{ Enable-NetAdapter -Name '{quoted}' -Confirm:$false -ErrorAction Stop }} else {{ Disable-NetAdapter -Name '{quoted}' -Confirm:$false -ErrorAction Stop }}";
                        var exit = await RunNetworkPowerShell(command);
                        Notify(exit == 0 ? "Network adapter updated." : "Windows could not update the network adapter.");
                        RefreshAdapters();
                    }
                    catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
                    { Notify(ManagementOperationFailure(error)); }
                });
                action.Margin = new Thickness(0);
                actions.Children.Add(action);
                details.Children.Add(actions);
                adapters.Children.Add(AppletSection(adapter.Name, details));
            }
            if (adapters.Children.Count == 0) adapters.Children.Add(Text("No network adapters were found.", 13, Muted));
        }

        RefreshAdapters();
        return page;
    }

    FrameworkElement BuildAdvancedSharingSettings()
    {
        var page = new StackPanel();
        var profile = new ComboBox
        {
            ItemsSource = new[] { "Private", "Public", "Domain" },
            SelectedIndex = 0, MinWidth = 240, MaxWidth = 480, HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 0, 10)
        };
        AutomationProperties.SetName(profile, "Network profile");
        var discovery = SharingStatePicker("Network discovery");
        var fileSharing = SharingStatePicker("File and printer sharing");
        var controls = new StackPanel();
        controls.Children.Add(Text("Network profile", 13, Ink, FontWeights.SemiBold));
        controls.Children.Add(profile);
        AddSharingRule(controls, "Network discovery", discovery);
        AddSharingRule(controls, "File and printer sharing", fileSharing);
        var note = Text("Choose “Leave unchanged” for settings you do not want to modify. Windows asks for administrator approval when you apply changes.", 12, Muted);
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 3, 0, 10);
        controls.Children.Add(note);
        var apply = Capsule("\uE73E", "Apply sharing settings", async () =>
        {
            var selectedProfile = profile.SelectedItem as string;
            var changes = new[]
            {
                (Rule: "NETDIS-*", State: discovery.SelectedItem as string, Name: "Network discovery"),
                (Rule: "FPS-*", State: fileSharing.SelectedItem as string, Name: "File and printer sharing")
            }.Where(item => item.State is "Turn on" or "Turn off").ToArray();
            if (selectedProfile == null || changes.Length == 0)
            {
                Notify("Choose at least one sharing setting to change.");
                return;
            }
            var description = string.Join(" and ", changes.Select(item => item.Name));
            if (!ConfirmWindowsChange("Fylr.AdvancedSharingSettings", "Apply sharing settings", selectedProfile + " profile",
                "This updates the matching Windows Firewall sharing rules for the selected network profile.", "Apply")) return;
            try
            {
                var script = new StringBuilder("$ErrorActionPreference='Stop';\n");
                foreach (var change in changes)
                {
                    var enabled = change.State == "Turn on" ? "$true" : "$false";
                    script.Append("$rules = @(Get-NetFirewallRule -PolicyStore ActiveStore -ErrorAction Stop | Where-Object { $_.Name -like '")
                        .Append(change.Rule).Append("' -and (([string]$_.Profile -eq 'Any') -or (([string]$_.Profile -split ',\\s*') -contains '")
                        .Append(selectedProfile).Append("')) }); if ($rules.Count -eq 0) { throw 'Windows did not find the ")
                        .Append(change.Name).Append(" firewall rules for this profile.' }; $rules | Set-NetFirewallRule -Enabled ")
                        .Append(enabled).Append(" -ErrorAction Stop;\n");
                }
                var exit = await RunNetworkPowerShell(script.ToString());
                Notify(exit == 0 ? description + " updated for the " + selectedProfile + " profile." : "Windows could not update all selected sharing rules.");
                if (exit == 0) { discovery.SelectedIndex = 0; fileSharing.SelectedIndex = 0; }
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            { Notify(ManagementOperationFailure(error)); }
        });
        apply.HorizontalAlignment = HorizontalAlignment.Left;
        controls.Children.Add(apply);
        page.Children.Add(AppletSection("Network discovery", controls));
        var links = new StackPanel();
        links.Children.Add(NetworkPageButton("Fylr.NetworkConnections", "Change adapter settings", "View connection state and adapter details."));
        links.Children.Add(NetworkPageButton("Fylr.MediaStreamingOptions", "Media streaming options", "Manage Windows media sharing from Fylr."));
        links.Children.Add(NetworkPageButton(ControlPanelView.FindApplet("Microsoft.PowerOptions")?.Canonical ?? "Fylr.PowerOptions",
            "Choose power options", "Open the Fylr power plan settings."));
        page.Children.Add(AppletSection("More network settings", links));
        var seeAlso = new StackPanel();
        seeAlso.Children.Add(NetworkPageButton(ControlPanelView.FindApplet("Microsoft.InternetOptions")?.Canonical ?? "Fylr.InternetOptions",
            "Internet Options", "Manage browser and connection settings in Fylr."));
        var firewall = ControlPanelView.FindApplet("Microsoft.WindowsDefenderFirewall") ??
            ControlPanelView.FindApplet("Microsoft.WindowsFirewall");
        seeAlso.Children.Add(NetworkPageButton(firewall?.Canonical ?? "Fylr.WindowsDefenderFirewall",
            "Windows Defender Firewall", "Review Windows firewall settings in Fylr."));
        page.Children.Add(AppletSection("See also", seeAlso));
        return page;

        static ComboBox SharingStatePicker(string label)
        {
            var picker = new ComboBox
            {
                ItemsSource = SharingStates, SelectedIndex = 0, MinWidth = 180,
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 10)
            };
            AutomationProperties.SetName(picker, label);
            return picker;
        }

        static void AddSharingRule(Panel panel, string label, ComboBox picker)
        {
            panel.Children.Add(Text(label, 13, Ink, FontWeights.SemiBold));
            panel.Children.Add(picker);
        }
    }

    FrameworkElement BuildMediaStreamingOptions()
    {
        var page = new StackPanel();
        var status = Text("Checking Windows media sharing service…", 13, Muted);
        status.TextWrapping = TextWrapping.Wrap;
        Button? startButton = null;
        Button? stopButton = null;
        var statusCard = new StackPanel();
        statusCard.Children.Add(status);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        startButton = Capsule("\uE768", "Allow media streaming", () => ChangeMediaSharing(true));
        stopButton = Capsule("\uE71A", "Block media streaming", () => ChangeMediaSharing(false));
        startButton.Margin = new Thickness(0, 0, 8, 0);
        actions.Children.Add(startButton);
        actions.Children.Add(stopButton);
        statusCard.Children.Add(actions);
        var details = Text("Fylr controls the Windows Media Player Network Sharing Service directly here. Individual DLNA device permissions are available only when that Windows media component is installed.", 12, Muted);
        details.TextWrapping = TextWrapping.Wrap;
        details.Margin = new Thickness(0, 9, 0, 0);
        statusCard.Children.Add(details);
        page.Children.Add(AppletSection("Windows media streaming", statusCard));
        var links = new StackPanel();
        links.Children.Add(NetworkPageButton("Fylr.AdvancedSharingSettings", "Advanced sharing settings", "Configure discovery and file sharing by profile."));
        links.Children.Add(NetworkPageButton("Fylr.NetworkConnections", "Change adapter settings", "View network connections."));
        links.Children.Add(NetworkPageButton(ControlPanelView.FindApplet("Microsoft.PowerOptions")?.Canonical ?? "Fylr.PowerOptions",
            "Choose power options", "Open the Fylr power plan settings."));
        page.Children.Add(AppletSection("More network settings", links));
        var seeAlso = new StackPanel();
        seeAlso.Children.Add(NetworkPageButton(ControlPanelView.FindApplet("Microsoft.InternetOptions")?.Canonical ?? "Fylr.InternetOptions",
            "Internet Options", "Manage browser and connection settings in Fylr."));
        var firewall = ControlPanelView.FindApplet("Microsoft.WindowsDefenderFirewall") ??
            ControlPanelView.FindApplet("Microsoft.WindowsFirewall");
        seeAlso.Children.Add(NetworkPageButton(firewall?.Canonical ?? "Fylr.WindowsDefenderFirewall",
            "Windows Defender Firewall", "Review Windows firewall settings in Fylr."));
        page.Children.Add(AppletSection("See also", seeAlso));
        async Task RefreshServiceStatus()
        {
            try
            {
                var startInfo = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "sc.exe"))
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                startInfo.ArgumentList.Add("query");
                startInfo.ArgumentList.Add("WMPNetworkSvc");
                using var process = Process.Start(startInfo);
                if (process == null) throw new InvalidOperationException("Windows could not query the media sharing service.");
                var output = await process.StandardOutput.ReadToEndAsync();
                await process.WaitForExitAsync();
                if (process.ExitCode == 1060 || output.Contains("FAILED 1060", StringComparison.OrdinalIgnoreCase))
                {
                    status.Text = "Windows Media Player Network Sharing is not installed on this PC. Fylr keeps this page in its interface, but Windows cannot stream media until that optional component is installed.";
                    if (startButton != null) startButton.IsEnabled = false;
                    if (stopButton != null) stopButton.IsEnabled = false;
                }
                else if (process.ExitCode == 0)
                {
                    var running = output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
                    status.Text = running ? "Media streaming is allowed. The Windows media sharing service is running." :
                        "Media streaming is currently blocked. The Windows media sharing service is stopped.";
                    if (startButton != null) startButton.IsEnabled = !running;
                    if (stopButton != null) stopButton.IsEnabled = running;
                }
                else status.Text = "Windows did not report the media sharing service state.";
            }
            catch (Exception error) when (error is System.IO.IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
            { status.Text = "Windows could not read the media sharing service state."; }
        }

        async void ChangeMediaSharing(bool enabled)
        {
            if (!ConfirmWindowsChange("Fylr.MediaStreamingOptions", enabled ? "Allow media streaming" : "Block media streaming",
                "Windows media sharing", enabled ? "This starts the Windows media sharing service and enables it at sign-in." :
                "This stops the Windows media sharing service and disables automatic startup.", enabled ? "Allow" : "Block")) return;
            try
            {
                var script = enabled
                    ? "$ErrorActionPreference='Stop'; Set-Service -Name 'WMPNetworkSvc' -StartupType Automatic -ErrorAction Stop; Start-Service -Name 'WMPNetworkSvc' -ErrorAction Stop"
                    : "$ErrorActionPreference='Stop'; Stop-Service -Name 'WMPNetworkSvc' -Force -ErrorAction Stop; Set-Service -Name 'WMPNetworkSvc' -StartupType Disabled -ErrorAction Stop";
                var exit = await RunNetworkPowerShell(script);
                Notify(exit == 0 ? (enabled ? "Media streaming is allowed." : "Media streaming is blocked.") : "Windows could not change media streaming.");
                await RefreshServiceStatus();
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            { Notify(ManagementOperationFailure(error)); }
        }

        _ = RefreshServiceStatus();
        return page;
    }

    FrameworkElement NetworkPageButton(string canonical, string title, string description)
    {
        var content = new DockPanel();
        var icon = new Image
        {
            Source = ControlPanelIcons.Create(canonical), Width = 37, Height = 37,
            Margin = new Thickness(0, 0, 12, 0), IsHitTestVisible = false
        };
        DockPanel.SetDock(icon, Dock.Left);
        content.Children.Add(icon);
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(Text(title, 13, Ink, FontWeights.SemiBold));
        var note = Text(description, 11.5, Muted);
        note.TextWrapping = TextWrapping.Wrap;
        label.Children.Add(note);
        content.Children.Add(label);
        var button = new Button
        {
            Content = content, HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(11, 8, 12, 8), Margin = new Thickness(0, 0, 0, 6),
            Background = SurfaceBrush("#25233A", "#54312A48"), BorderBrush = ThemeBrush("#568391A8"),
            BorderThickness = new Thickness(1), Foreground = Ink
        };
        AutomationProperties.SetName(button, title);
        button.Click += (_, _) => Navigate(AppletLocation(canonical));
        button.MouseEnter += (_, _) => { button.Background = SurfaceBrush("#332B4A", "#74564B7D"); button.BorderBrush = ThemeBrush("#8D93BDFF"); };
        button.MouseLeave += (_, _) => { button.Background = SurfaceBrush("#25233A", "#54312A48"); button.BorderBrush = ThemeBrush("#568391A8"); };
        VividMotion.DecorateIcon(button, icon);
        return button;
    }

    static async Task<int> RunNetworkPowerShell(string command)
    {
        var script = "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; $env:PSModulePath=Join-Path $PSHOME 'Modules';\n" + command;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return await WindowsManagementQuery.RunApprovedTool("WindowsPowerShell\\v1.0\\powershell.exe",
            ["-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded]);
    }

}
