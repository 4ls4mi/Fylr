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
    internal static bool IsAdapterFilter(string description) => new[] { "Npcap", "Packet Scheduler", "NDIS Light", "Lightweight Filter", "Light-Weight Filter", "WFP", "Loopback" }
        .Any(part => description.Contains(part, StringComparison.OrdinalIgnoreCase));
    static bool IsVirtualAdapter(NetworkInterface adapter) => adapter is NetworkConnectionInventory.Connection connection ? !connection.Physical
        : new[] { "Hyper-V", "VirtualBox", "Virtual Ethernet", "VMware", "WireGuard", "TAP-Windows", "TUN Adapter", "VPN", "Wi-Fi Direct" }
            .Any(part => adapter.Description.Contains(part,StringComparison.OrdinalIgnoreCase));
    static bool IsConnectedPhysicalAdapter(NetworkInterface adapter)
    {
        if (adapter.OperationalStatus != OperationalStatus.Up || IsAdapterFilter(adapter.Description) || IsVirtualAdapter(adapter) ||
            adapter.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT)) return false;
        try { return adapter.GetIPProperties().UnicastAddresses.Any(address => !System.Net.IPAddress.IsLoopback(address.Address)); }
        catch (NetworkInformationException) { return false; }
    }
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
                    .Where(adapter => IsConnectedPhysicalAdapter(adapter))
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
        var page = new Grid { Height = 650, MinHeight = 500, Margin = new Thickness(0, 0, 0, 8) };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 12), LastChildFill = true };
        var headingIcon = Pill(Glyph("\uE968", 24, ThemeBrush("#78E7E2")), CardSurface, 10, new Thickness(12), Edge);
        headingIcon.Margin = new Thickness(0, 0, 12, 0);
        Put(heading, headingIcon);
        var headingText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        headingText.Children.Add(Text("Adapter Settings", 21, Ink, FontWeights.SemiBold));
        headingText.Children.Add(Text("View and manage your network adapters and connection details.", 12, Muted));
        heading.Children.Add(headingText);
        Grid.SetRow(heading, 0);
        page.Children.Add(heading);

        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 10), LastChildFill = true };
        var refresh = ButtonFor("Refresh adapters", () => { });
        refresh.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(refresh, Dock.Right);
        toolbar.Children.Add(refresh);
        var filter = new ComboBox
        {
            ItemsSource = new[] { "All connections", "Connected", "Disconnected", "Connected physical adapters" },
            SelectedItem = prefs.NetworkAdapterFilter, MinWidth = 142, Height = 34,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        AutomationProperties.SetName(filter, "Filter network adapters");
        DockPanel.SetDock(filter, Dock.Left);
        toolbar.Children.Add(filter);
        var searchBox = new TextBox
        {
            Height = 34, MinWidth = 180, Padding = new Thickness(10, 5, 10, 5),
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "Search adapters by name or description"
        };
        searchBox.SetResourceReference(Control.BackgroundProperty, "FylrFieldFill");
        searchBox.SetResourceReference(Control.BorderBrushProperty, "FylrFieldEdge");
        searchBox.SetResourceReference(Control.ForegroundProperty, "FylrThemeText");
        AutomationProperties.SetName(searchBox, "Search network adapters");
        toolbar.Children.Add(searchBox);
        Grid.SetRow(toolbar, 1);
        page.Children.Add(toolbar);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 320 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        var cardPanel = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 0) };
        var adapterScroll = new ScrollViewer
        {
            Content = cardPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
            CanContentScroll = false,
            Background = Brushes.Transparent,
            MinHeight = 360
        };
        Grid.SetColumn(adapterScroll, 0);
        body.Children.Add(adapterScroll);

        var detailsHost = new Border
        {
            Background = CardSurface, BorderBrush = Edge, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(14),
            Margin = new Thickness(8, 0, 0, 0), MinWidth = 270
        };
        Grid.SetColumn(detailsHost, 1);
        body.Children.Add(detailsHost);
        Grid.SetRow(body, 2);
        page.Children.Add(body);

        var footer = new DockPanel { Margin = new Thickness(2, 9, 2, 0) };
        var countText = Text("Loading adapters…", 11, Muted);
        footer.Children.Add(countText);
        Grid.SetRow(footer, 3);
        page.Children.Add(footer);

        NetworkInterface[] all = [];
        string selectedId = "";
        var cards = new System.Collections.Generic.List<(string Id, Border Card)>();

        (string Status, string Speed, string Addresses, string Gateway, string Dns) Snapshot(NetworkInterface adapter)
        {
            var status = adapter is NetworkConnectionInventory.Connection { Enabled:false } ? "Disabled"
                : adapter.OperationalStatus == OperationalStatus.Up ? "Connected" : "Not connected";
            var speed = adapter.Speed > 0
                ? adapter.Speed >= 1_000_000_000 ? $"{adapter.Speed / 1_000_000_000d:0.##} Gbit/s" : $"{adapter.Speed / 1_000_000d:0.##} Mbit/s"
                : "Unavailable";
            string addresses = "—", gateway = "—", dns = "—";
            try
            {
                var properties = adapter.GetIPProperties();
                var addressValues = properties.UnicastAddresses.Select(item => item.Address.ToString()).Take(3).ToArray();
                if (addressValues.Length > 0) addresses = string.Join(", ", addressValues);
                var gatewayValues = properties.GatewayAddresses.Select(item => item.Address.ToString())
                    .Where(value => value != "0.0.0.0" && value != "::").ToArray();
                if (gatewayValues.Length > 0) gateway = string.Join(", ", gatewayValues);
                var dnsValues = properties.DnsAddresses.Select(item => item.ToString()).ToArray();
                if (dnsValues.Length > 0) dns = string.Join(", ", dnsValues);
            }
            catch (NetworkInformationException) { }
            return (status, speed, addresses, gateway, dns);
        }

        string AdapterGlyph(NetworkInterface adapter) => adapter.NetworkInterfaceType switch
        {
            NetworkInterfaceType.Wireless80211 => "\uE701",
            NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet => "\uE839",
            NetworkInterfaceType.Tunnel => "\uE774",
            NetworkInterfaceType.Ppp => "\uE968",
            _ => "\uE968"
        };

        string QuotePowerShell(string value) => value.Replace("'", "''", StringComparison.Ordinal);

        async void RunAdapterCommand(NetworkInterface adapter, string operation, string command, string successMessage)
        {
            if (!ConfirmWindowsChange("Fylr.NetworkConnections", operation, adapter.Name,
                $"{operation} will change the selected Windows network adapter. Your connection may be interrupted.",
                operation.Split(' ')[0])) return;
            try
            {
                var exit = await RunNetworkPowerShell(command);
                if (exit == 0)
                {
                    Notify(successMessage);
                    await Task.Delay(900);
                    RefreshAdapters();
                }
                else
                    Notify($"Windows could not {operation.ToLowerInvariant()} '{adapter.Name}' (exit code {exit}). Try running Fylr as administrator.");
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            {
                Notify(ManagementOperationFailure(error));
            }
        }

        void SetAdapterEnabled(NetworkInterface adapter, bool enabled)
        {
            var name = QuotePowerShell(adapter.Name);
            var verb = enabled ? "Enable" : "Disable";
            var command = $"$ErrorActionPreference='Stop'; {verb}-NetAdapter -Name '{name}' -Confirm:$false -ErrorAction Stop | Out-Null";
            RunAdapterCommand(adapter, verb + " adapter", command,
                enabled ? $"'{adapter.Name}' enabled." : $"'{adapter.Name}' disabled.");
        }

        void RestartAdapter(NetworkInterface adapter)
        {
            var name = QuotePowerShell(adapter.Name);
            var command = $"$ErrorActionPreference='Stop'; Restart-NetAdapter -Name '{name}' -Confirm:$false -ErrorAction Stop | Out-Null";
            RunAdapterCommand(adapter, "Restart adapter", command, $"'{adapter.Name}' restarted.");
        }

        void RenameAdapter(NetworkInterface adapter)
        {
            var nextName = Prompt("Rename network adapter", "Enter a new adapter name", adapter.Name)?.Trim();
            if (string.IsNullOrWhiteSpace(nextName) || string.Equals(nextName, adapter.Name, StringComparison.Ordinal)) return;
            if (nextName.Length > 64 || nextName.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
            {
                Notify("Enter a valid adapter name (1–64 characters).");
                return;
            }
            var oldName = QuotePowerShell(adapter.Name);
            var safeName = QuotePowerShell(nextName);
            var command = $"$ErrorActionPreference='Stop'; Rename-NetAdapter -Name '{oldName}' -NewName '{safeName}' -Confirm:$false -ErrorAction Stop | Out-Null";
            RunAdapterCommand(adapter, "Rename adapter", command, $"Adapter renamed to '{nextName}'.");
        }

        async void DiagnoseAdapter(NetworkInterface adapter)
        {
            try
            {
                var gateway = adapter.GetIPProperties().GatewayAddresses
                    .Select(item => item.Address)
                    .FirstOrDefault(address => address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ||
                                               address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6);
                if (gateway == null)
                {
                    Notify($"'{adapter.Name}' has no default gateway. Check its IP configuration.");
                    return;
                }
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(gateway, 1800);
                Notify(reply.Status == IPStatus.Success
                    ? $"'{adapter.Name}': gateway {gateway} responded in {reply.RoundtripTime} ms."
                    : $"'{adapter.Name}': gateway {gateway} did not respond ({reply.Status}).");
            }
            catch (Exception error) when (error is NetworkInformationException or InvalidOperationException or ArgumentException)
            {
                Notify($"Windows could not diagnose '{adapter.Name}': {error.Message}");
            }
        }

        void CopyAdapterDetails(NetworkInterface adapter)
        {
            var snapshot = Snapshot(adapter);
            var mac = adapter.GetPhysicalAddress().ToString();
            var formattedMac = mac.Length == 0 ? "—" :
                string.Join("-", Enumerable.Range(0, mac.Length / 2).Select(index => mac.Substring(index * 2, 2)));
            var report = string.Join(Environment.NewLine,
                $"Adapter: {adapter.Name}",
                $"Description: {adapter.Description}",
                $"Status: {snapshot.Status}",
                $"Type: {adapter.NetworkInterfaceType}",
                $"Link speed: {snapshot.Speed}",
                $"MAC address: {formattedMac}",
                $"IP addresses: {snapshot.Addresses}",
                $"Default gateway: {snapshot.Gateway}",
                $"DNS servers: {snapshot.Dns}");
            try { Clipboard.SetText(report); Notify("Adapter details copied."); }
            catch (Exception error) when (error is System.Runtime.InteropServices.ExternalException or UnauthorizedAccessException)
            { Notify("Windows could not access the clipboard."); }
        }

        ContextMenu AdapterContextMenu(NetworkInterface adapter)
        {
            var menu = new ContextMenu();
            void Add(string label, Action action)
            {
                var item = new MenuItem { Header = label };
                AutomationProperties.SetName(item, label);
                item.Click += (_, _) => action();
                menu.Items.Add(item);
            }
            Add("Properties", () =>
            {
                selectedId = adapter.Id;
                RenderDetails();
                UpdateCardVisuals();
            });
            menu.Items.Add(new Separator());
            Add("Enable adapter", () => SetAdapterEnabled(adapter, true));
            Add("Disable adapter", () => SetAdapterEnabled(adapter, false));
            Add("Restart adapter", () => RestartAdapter(adapter));
            menu.Items.Add(new Separator());
            Add("Rename adapter…", () => RenameAdapter(adapter));
            Add("Diagnose connection", () => DiagnoseAdapter(adapter));
            Add("Copy adapter details", () => CopyAdapterDetails(adapter));
            menu.Items.Add(new Separator());
            Add("Refresh adapters", RefreshAdapters);
            return menu;
        }

        void UpdateCardVisuals()
        {
            foreach (var (id, card) in cards)
            {
                bool selected = string.Equals(id, selectedId, StringComparison.OrdinalIgnoreCase);
                card.BorderBrush = selected ? ThemeBrush("#51E4D1") : card.IsMouseOver ? ThemeBrush("#6BCFEA") : Edge;
                card.Background = selected ? ThemeBrush("#203A3D") : card.IsMouseOver ? ThemeBrush("#202D38") : CardSurface;
                card.BorderThickness = new Thickness(selected ? 1.6 : 1);
            }
        }

        void RenderDetails()
        {
            detailsHost.Child = null;
            var adapter = all.FirstOrDefault(item => string.Equals(item.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            if (adapter == null)
            {
                detailsHost.Child = Text("Select a network adapter to see its details.", 12, Muted);
                return;
            }

            var snapshot = Snapshot(adapter);
            var details = new StackPanel();
            var icon = Pill(Glyph(AdapterGlyph(adapter), 29, ThemeBrush("#79E7E5")), Surface, 11, new Thickness(15), Edge);
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.Margin = new Thickness(0, 0, 0, 12);
            details.Children.Add(icon);
            details.Children.Add(Text(adapter.Name, 18, Ink, FontWeights.SemiBold));
            var description = Text(adapter.Description, 11, Muted);
            description.TextWrapping = TextWrapping.Wrap;
            description.Margin = new Thickness(0, 3, 0, 8);
            details.Children.Add(description);
            var statusColor = adapter.OperationalStatus == OperationalStatus.Up ? "#35D6A0" : "#A3A7B3";
            var status = Pill(Text(snapshot.Status, 11, ThemeBrush(statusColor), FontWeights.SemiBold), Surface, 7, new Thickness(9, 5, 9, 5), ThemeBrush(statusColor));
            status.HorizontalAlignment = HorizontalAlignment.Left;
            status.Margin = new Thickness(0, 0, 0, 12);
            details.Children.Add(status);
            details.Children.Add(AppletFacts(
                ("Network type", adapter.NetworkInterfaceType.ToString()),
                ("Operational status", adapter.OperationalStatus.ToString()),
                ("Link speed", snapshot.Speed),
                ("IP addresses", snapshot.Addresses),
                ("Default gateway", snapshot.Gateway),
                ("DNS servers", snapshot.Dns)));
            var actions = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            actions.Children.Add(Capsule("\uE774", "Enable adapter", () => SetAdapterEnabled(adapter, true)));
            actions.Children.Add(Capsule("\uE711", "Disable adapter", () => SetAdapterEnabled(adapter, false)));
            actions.Children.Add(Capsule("\uE72C", "Restart", () => RestartAdapter(adapter)));
            actions.Children.Add(Capsule("\uE8A7", "Diagnose", () => DiagnoseAdapter(adapter)));
            actions.Children.Add(Capsule("\uE8CB", "Copy details", () => CopyAdapterDetails(adapter)));
            details.Children.Add(actions);
            detailsHost.Child = details;
        }

        void RenderCards()
        {
            cardPanel.Children.Clear();
            cards.Clear();
            var query = searchBox.Text.Trim();
            var mode = filter.SelectedItem as string ?? "All connections";
            var visible = all.Where(adapter =>
                (mode == "All connections" || mode == "Connected" && adapter.OperationalStatus == OperationalStatus.Up ||
                 mode == "Disconnected" && adapter.OperationalStatus != OperationalStatus.Up ||
                 mode == "Connected physical adapters" && IsConnectedPhysicalAdapter(adapter)) &&
                (query.Length == 0 || adapter.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    adapter.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
                .ToArray();
            if (!visible.Any(item => string.Equals(item.Id, selectedId, StringComparison.OrdinalIgnoreCase)))
                selectedId = visible.FirstOrDefault()?.Id ?? "";

            foreach (var adapter in visible)
            {
                var snapshot = Snapshot(adapter);
                var content = new StackPanel();
                var top = new DockPanel { LastChildFill = true };
                var icon = Pill(Glyph(AdapterGlyph(adapter), 24, ThemeBrush("#7DE8E5")), Surface, 10, new Thickness(11), Edge);
                icon.Margin = new Thickness(0, 0, 10, 0);
                Put(top, icon);
                var statusColor = adapter.OperationalStatus == OperationalStatus.Up ? "#35D6A0" : "#A3A7B3";
                var statusText = Text(snapshot.Status, 10, ThemeBrush(statusColor), FontWeights.SemiBold);
                DockPanel.SetDock(statusText, Dock.Right);
                top.Children.Add(statusText);
                content.Children.Add(top);
                var name = Text(adapter.Name, 15, Ink, FontWeights.SemiBold);
                name.Margin = new Thickness(0, 9, 0, 2);
                content.Children.Add(name);
                var description = Text(adapter.Description, 10, Muted);
                description.TextWrapping = TextWrapping.Wrap;
                description.MaxHeight = 34;
                content.Children.Add(description);
                var separator = new Border { Height = 1, Background = Edge, Margin = new Thickness(0, 10, 0, 8) };
                content.Children.Add(separator);
                content.Children.Add(Text("Link speed  ·  " + snapshot.Speed, 10, Muted));
                content.Children.Add(Text("IP  ·  " + snapshot.Addresses, 10, Muted));
                var card = new Border
                {
                    Child = content, Width = 276, MinHeight = 154, Padding = new Thickness(13),
                    Margin = new Thickness(6), CornerRadius = new CornerRadius(11),
                    Background = CardSurface, BorderBrush = Edge, BorderThickness = new Thickness(1),
                    Focusable = true, Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = adapter.Name + " · " + snapshot.Status
                };
                AutomationProperties.SetName(card, adapter.Name + ", " + snapshot.Status);
                card.ContextMenu = AdapterContextMenu(adapter);
                card.PreviewMouseRightButtonDown += (_, _) =>
                {
                    selectedId = adapter.Id;
                    RenderDetails();
                    UpdateCardVisuals();
                };
                card.MouseLeftButtonUp += (_, args) => { selectedId = adapter.Id; RenderDetails(); UpdateCardVisuals(); args.Handled = true; };
                card.KeyDown += (_, args) =>
                {
                    if (args.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space)
                    { selectedId = adapter.Id; RenderDetails(); UpdateCardVisuals(); args.Handled = true; }
                };
                card.MouseEnter += (_, _) => UpdateCardVisuals();
                card.MouseLeave += (_, _) => UpdateCardVisuals();
                cards.Add((adapter.Id, card));
                cardPanel.Children.Add(card);
            }
            countText.Text = $"{visible.Length} of {all.Length} adapters";
            RenderDetails();
            UpdateCardVisuals();
        }

        int inventoryRequest = 0;
        async void RefreshAdapters()
        {
            var generation = ++inventoryRequest;
            refresh.IsEnabled = false;
            try
            {
                var inventory = await Task.Run(NetworkConnectionInventory.Read);
                if (generation != inventoryRequest) return;
                all = inventory
                    .OrderByDescending(item => item.OperationalStatus == OperationalStatus.Up)
                    .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToArray();
                if (!all.Any(item => string.Equals(item.Id, selectedId, StringComparison.OrdinalIgnoreCase)))
                    selectedId = all.FirstOrDefault()?.Id ?? "";
                RenderCards();
            }
            catch (NetworkInformationException)
            {
                if (generation != inventoryRequest) return;
                all = [];
                selectedId = "";
                cardPanel.Children.Clear();
                detailsHost.Child = Text("Windows could not enumerate network adapters.", 13, Muted);
                countText.Text = "Adapter information unavailable";
            }
            finally { if (generation == inventoryRequest) refresh.IsEnabled = true; }
        }

        searchBox.TextChanged += (_, _) => RenderCards();
        filter.SelectionChanged += (_, _) => { prefs.NetworkAdapterFilter = filter.SelectedItem as string ?? "All connections"; Save(); RenderCards(); };
        page.Unloaded += (_, _) => inventoryRequest++;
        refresh.Click += (_, _) => RefreshAdapters();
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
