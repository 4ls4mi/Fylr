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
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    internal static bool IsAdapterFilter(string description) => new[] { "Npcap", "Packet Scheduler", "NDIS Light", "Lightweight Filter", "Light-Weight Filter", "WFP", "Loopback" }
        .Any(part => description.Contains(part, StringComparison.OrdinalIgnoreCase));
    static bool IsVirtualAdapter(NetworkInterface adapter) => adapter is NetworkConnectionInventory.Connection connection ? !connection.Physical
        : NetworkConnectionInventory.LooksVirtual(adapter);
    static bool IsConnectedPhysicalAdapter(NetworkInterface adapter)
    {
        if (adapter.OperationalStatus != OperationalStatus.Up || NetworkConnectionInventory.IsFilterBinding(adapter.Name, adapter.Description) || IsVirtualAdapter(adapter) ||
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

        var active = new StackPanel();
        var refresh = Capsule("\uE72C", "Refresh network status", RefreshActiveNetworks);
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
        page.Children.Add(AppletSection("Network settings", links));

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
        var page = new Grid();
        AutomationProperties.SetAutomationId(page, "Fylr.ControlPanel.NetworkAdapters");
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var toolbar = new WrapPanel();
        const string allConnections = "All connections";
        string[] scopes = [allConnections, "Connected", "Disconnected"];
        var filter = new ComboBox
        {
            ItemsSource = scopes,
            SelectedItem = scopes.Contains(prefs.NetworkAdapterFilter) ? prefs.NetworkAdapterFilter : allConnections,
            MinWidth = 150,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 2)
        };
        AutomationProperties.SetName(filter, "Filter network adapters");
        toolbar.Children.Add(filter);
        var searchBox = PickerField("Search network adapters");
        searchBox.Width = 180;
        searchBox.MinHeight = 34;
        var searchHost = new Grid { Margin = new Thickness(0, 0, 6, 2), Children = { searchBox } };
        var searchHint = ControlPanelPresentation.Label("Search adapters", 12, secondary: true);
        searchHint.IsHitTestVisible = false;
        searchHint.Margin = new Thickness(11, 0, 0, 0);
        searchHost.Children.Add(searchHint);
        toolbar.Children.Add(searchHost);
        var refresh = Capsule("\uE72C", "Refresh adapters", () => { });
        toolbar.Children.Add(refresh);
        // Physical adapters (Ethernet, Wi-Fi, Bluetooth) show by default; Hyper-V, WAN Miniport, VPN and similar software adapters are opt-in.
        var showVirtual = new CheckBox
        {
            Content = "Show virtual adapters", IsChecked = prefs.NetworkShowVirtualAdapters,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 2)
        };
        showVirtual.SetResourceReference(Control.ForegroundProperty, "FylrThemeText");
        AutomationProperties.SetName(showVirtual, "Show virtual adapters");
        toolbar.Children.Add(showVirtual);
        var commandBar = ControlPanelPresentation.Card(toolbar, new Thickness(7));
        commandBar.Margin = new Thickness(0, 0, 0, 8);
        page.Children.Add(commandBar);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4, GridUnitType.Star) });
        var cardPanel = new StackPanel();
        var adapterScroll = new ScrollViewer
        {
            Content = cardPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
            Background = Brushes.Transparent
        };
        AutomationProperties.SetName(adapterScroll, "Network adapters");
        body.Children.Add(adapterScroll);

        var detailsHost = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var detailScroller = new ScrollViewer
        {
            Content = detailsHost, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        AutomationProperties.SetName(detailScroller, "Selected adapter details");
        var details = ControlPanelPresentation.Card(detailScroller, new Thickness(10));
        details.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(details, 1);
        body.Children.Add(details);
        Grid.SetRow(body, 1);
        page.Children.Add(body);
        var wide = false;
        body.SizeChanged += (_, args) =>
        {
            var nextWide = args.NewSize.Width >= 630;
            if (wide == nextWide) return;
            wide = nextWide;
            body.ColumnDefinitions[1].Width = new GridLength(wide ? 288 : 0);
            body.RowDefinitions[1].Height = wide ? new GridLength(0) : new GridLength(4, GridUnitType.Star);
            Grid.SetColumn(details, wide ? 1 : 0);
            Grid.SetRow(details, wide ? 0 : 1);
            details.Margin = wide ? new Thickness(8, 0, 0, 0) : new Thickness(0, 8, 0, 0);
        };

        var footer = new DockPanel { Margin = new Thickness(2, 9, 2, 0) };
        var countText = Text("Loading adapters…", 11, Muted);
        footer.Children.Add(countText);
        Grid.SetRow(footer, 2);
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

        FrameworkElement AdapterArtwork(NetworkInterface adapter, double size)
        {
            var (glyph, tone) = (adapter.Name + " " + adapter.Description).Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
                ? ("\uE702", "#8AA6FA")
                : IsVirtualAdapter(adapter) ? ("\uE968", "#B79AEE")
                : adapter.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Wireless80211 => ("\uE701", "#77BCE6"),
                    NetworkInterfaceType.Tunnel => ("\uE774", "#E7A98A"),
                    _ => ("\uE839", "#75C7AE")
                };
            return NavigationArtwork.ThemeCommand(glyph, size, BrushOf(LightAppearance.Tone(tone)));
        }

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
            void Add(string label, string glyph, Action action, bool enabled = true)
            {
                var item = MenuAction(label, action, glyph: glyph);
                item.IsEnabled = enabled;
                menu.Items.Add(item);
            }
            bool? active = adapter is NetworkConnectionInventory.Connection connection ? connection.Enabled : null;
            Add("Properties", "\uE946", () =>
            {
                selectedId = adapter.Id;
                RenderDetails();
                UpdateCardVisuals();
                detailScroller.Focus();
            });
            menu.Items.Add(new Separator());
            Add("Enable adapter", "\uE768", () => SetAdapterEnabled(adapter, true), active != true);
            Add("Disable adapter", "\uE711", () => SetAdapterEnabled(adapter, false), active != false);
            Add("Restart adapter", "\uE72C", () => RestartAdapter(adapter), active != false);
            menu.Items.Add(new Separator());
            Add("Rename adapter…", "\uE8AC", () => RenameAdapter(adapter));
            Add("Diagnose connection", "\uE9D9", () => DiagnoseAdapter(adapter), active != false);
            Add("Copy adapter details", "\uE8C8", () => CopyAdapterDetails(adapter));
            menu.Items.Add(new Separator());
            Add("Refresh adapters", "\uE72C", RefreshAdapters);
            return menu;
        }

        void UpdateCardVisuals()
        {
            foreach (var (id, card) in cards)
            {
                bool selected = string.Equals(id, selectedId, StringComparison.OrdinalIgnoreCase);
                if (selected || card.IsMouseOver) PaintSelectionState(card, selected, card.IsMouseOver);
                else
                {
                    PaintSelectionState(card, false, false);
                    card.SetResourceReference(Border.BackgroundProperty, "FylrChromeSurface");
                    card.SetResourceReference(Border.BorderBrushProperty, "FylrPanelEdge");
                }
            }
        }

        void RenderDetails()
        {
            var adapter = all.FirstOrDefault(item => string.Equals(item.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            if (adapter == null)
            {
                detailsHost.Content = ControlPanelPresentation.Label("Select a network adapter to see its details.", 12, secondary: true);
                return;
            }

            var snapshot = Snapshot(adapter);
            bool? active = adapter is NetworkConnectionInventory.Connection connection ? connection.Enabled : null;
            var controls = new StackPanel();
            var summary = Horizontal();
            summary.Margin = new Thickness(0, 0, 0, 8);
            var icon = AdapterArtwork(adapter, 28);
            icon.Margin = new Thickness(0, 0, 8, 0);
            Put(summary, icon);
            var labels = new StackPanel();
            labels.Children.Add(ControlPanelPresentation.Label(adapter.Name, 14, emphasis: true));
            labels.Children.Add(ControlPanelPresentation.Label(snapshot.Status, 11, secondary: true));
            Put(summary, labels);
            controls.Children.Add(summary);
            var description = ControlPanelPresentation.Label(adapter.Description, 11, secondary: true);
            description.Margin = new Thickness(0, 0, 0, 6);
            controls.Children.Add(description);
            controls.Children.Add(AppletFacts(
                ("Network type", adapter.NetworkInterfaceType.ToString()),
                ("Link speed", snapshot.Speed),
                ("IP addresses", snapshot.Addresses),
                ("Default gateway", snapshot.Gateway),
                ("DNS servers", snapshot.Dns)));
            var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var enable = Capsule("\uE768", "Enable", () => SetAdapterEnabled(adapter, true));
            enable.IsEnabled = active != true;
            actions.Children.Add(enable);
            var disable = Capsule("\uE711", "Disable", () => SetAdapterEnabled(adapter, false));
            disable.IsEnabled = active != false;
            actions.Children.Add(disable);
            var restart = Capsule("\uE72C", "Restart", () => RestartAdapter(adapter));
            restart.IsEnabled = active != false;
            actions.Children.Add(restart);
            actions.Children.Add(Capsule("\uE9D9", "Diagnose", () => DiagnoseAdapter(adapter)));
            actions.Children.Add(Capsule("\uE8C8", "Copy details", () => CopyAdapterDetails(adapter)));
            controls.Children.Add(actions);
            detailsHost.Content = controls;
        }

        void RenderCards()
        {
            cardPanel.Children.Clear();
            cards.Clear();
            var query = searchBox.Text.Trim();
            var mode = filter.SelectedItem as string ?? allConnections;
            var includeVirtual = showVirtual.IsChecked == true;
            var visible = all.Where(adapter => (includeVirtual || !IsVirtualAdapter(adapter)) &&
                (mode == allConnections || mode == "Connected" && adapter.OperationalStatus == OperationalStatus.Up ||
                 mode == "Disconnected" && adapter.OperationalStatus != OperationalStatus.Up) &&
                (query.Length == 0 || adapter.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    adapter.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
                .ToArray();
            if (!visible.Any(item => string.Equals(item.Id, selectedId, StringComparison.OrdinalIgnoreCase)))
                selectedId = visible.FirstOrDefault()?.Id ?? "";

            foreach (var adapter in visible)
            {
                var snapshot = Snapshot(adapter);
                var content = Horizontal();
                var icon = AdapterArtwork(adapter, 28);
                icon.Margin = new Thickness(0, 0, 10, 0);
                Put(content, icon);
                var labels = new StackPanel();
                labels.Children.Add(ControlPanelPresentation.Label(adapter.Name, 13, emphasis: true));
                labels.Children.Add(ControlPanelPresentation.Label(adapter.Description, 11, secondary: true));
                labels.Children.Add(ControlPanelPresentation.Label(snapshot.Status + " · " + snapshot.Speed, 11, secondary: true));
                Put(content, labels);
                var card = ControlPanelPresentation.Card(content, new Thickness(9, 6, 9, 6));
                card.Margin = new Thickness(0, 0, 3, 5);
                card.Focusable = true;
                card.Cursor = System.Windows.Input.Cursors.Hand;
                card.ToolTip = adapter.Name + " · " + snapshot.Status;
                UseItemAccent(card, icon, Brushes.SteelBlue);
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
            var hiddenVirtual = includeVirtual ? 0 : all.Count(IsVirtualAdapter);
            countText.Text = (visible.Length == 1 ? "1 adapter" : $"{visible.Length} adapters") +
                (hiddenVirtual > 0 ? $" · {hiddenVirtual} virtual hidden" : "");
            RenderDetails();
            UpdateCardVisuals();
        }

        int inventoryRequest = 0;
        async void RefreshAdapters()
        {
            var generation = ++inventoryRequest;
            refresh.IsEnabled = false;
            NetworkInterface[]? inventory;
            try
            {
                inventory = await Task.Run(NetworkConnectionInventory.Read).ConfigureAwait(false);
            }
            catch (NetworkInformationException)
            {
                inventory = null;
            }
            if (page.Dispatcher.HasShutdownStarted) return;
            try
            {
                await page.Dispatcher.InvokeAsync(() =>
                {
                    if (generation != inventoryRequest) return;
                    refresh.IsEnabled = true;
                    if (inventory == null)
                    {
                        all = [];
                        selectedId = "";
                        cardPanel.Children.Clear();
                        detailsHost.Content = ControlPanelPresentation.Label("Windows could not enumerate network adapters.", 13, secondary: true);
                        countText.Text = "Adapter information unavailable";
                        return;
                    }
                    all = inventory
                        .OrderByDescending(item => item.OperationalStatus == OperationalStatus.Up)
                        .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                        .ToArray();
                    if (!all.Any(item => string.Equals(item.Id, selectedId, StringComparison.OrdinalIgnoreCase)))
                        selectedId = all.FirstOrDefault()?.Id ?? "";
                    RenderCards();
                }, DispatcherPriority.Background).Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (page.Dispatcher.HasShutdownStarted) { }
        }

        searchBox.TextChanged += (_, _) =>
        {
            searchHint.Visibility = searchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            RenderCards();
        };
        filter.SelectionChanged += (_, _) => { prefs.NetworkAdapterFilter = filter.SelectedItem as string ?? allConnections; Save(); RenderCards(); };
        void ShowVirtualChanged(object sender, RoutedEventArgs args) { prefs.NetworkShowVirtualAdapters = showVirtual.IsChecked == true; Save(); RenderCards(); }
        showVirtual.Checked += ShowVirtualChanged;
        showVirtual.Unchecked += ShowVirtualChanged;
        page.Loaded += (_, _) => RefreshAdapters();
        page.Unloaded += (_, _) => inventoryRequest++;
        refresh.Click += (_, _) => RefreshAdapters();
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
        var discoveryStatus = AddSharingRule(controls, "Network discovery", discovery);
        var sharingStatus = AddSharingRule(controls, "File and printer sharing", fileSharing);
        var busy = false;
        var statusRequest = 0;
        var apply = Capsule("\uE73E", "Apply sharing settings", () => { });
        var refresh = Capsule("\uE72C", "Refresh status", () => { });
        var actions = new WrapPanel();
        actions.Children.Add(apply);
        actions.Children.Add(refresh);
        controls.Children.Add(actions);
        var started = false;
        controls.Loaded += (_, _) =>
        {
            if (started) return;
            started = true;
            _ = ReadSharingStatus();
        };
        profile.SelectionChanged += (_, _) =>
        {
            discovery.SelectedIndex = 0;
            fileSharing.SelectedIndex = 0;
            _ = ReadSharingStatus();
        };
        discovery.SelectionChanged += (_, _) => UpdateApply();
        fileSharing.SelectionChanged += (_, _) => UpdateApply();
        refresh.Click += (_, _) => _ = ReadSharingStatus();
        UpdateApply();

        apply.Click += async (_, _) =>
        {
            var selectedProfile = profile.SelectedItem as string;
            if (busy || selectedProfile is not ("Private" or "Public" or "Domain")) return;
            var changes = new[]
            {
                (Rule: "NETDIS-*", State: discovery.SelectedItem as string, Name: "Network discovery"),
                (Rule: "FPS-*", State: fileSharing.SelectedItem as string, Name: "File and printer sharing")
            }.Where(item => item.State is "Turn on" or "Turn off").ToArray();
            if (changes.Length == 0) return;
            var description = string.Join(" and ", changes.Select(item => item.Name));
            if (!ConfirmWindowsChange("Fylr.AdvancedSharingSettings", "Apply sharing settings", selectedProfile + " profile",
                "This updates local Windows Firewall rules dedicated to the selected network profile.", "Apply")) return;
            busy = true;
            controls.IsEnabled = false;
            UpdateApply();
            try
            {
                var script = new StringBuilder("$rules = @(Get-NetFirewallRule -PolicyStore PersistentStore | Where-Object { ([string]$_.Profile) -eq '")
                    .Append(selectedProfile).Append("' });\n");
                for (int index = 0; index < changes.Length; index++)
                {
                    script.Append("$group").Append(index).Append(" = @($rules | Where-Object { $_.Name -like '")
                        .Append(changes[index].Rule).Append("' }); if ($group").Append(index)
                        .Append(".Count -eq 0) { throw 'Windows did not find local rules dedicated to this profile.' };\n");
                }
                for (int index = 0; index < changes.Length; index++)
                    script.Append("$group").Append(index).Append(" | Set-NetFirewallRule -Enabled ")
                        .Append(changes[index].State == "Turn on" ? "True" : "False").Append(" -ErrorAction Stop;\n");
                var exit = await RunNetworkPowerShell(script.ToString());
                Notify(exit == 0 ? description + " updated for the " + selectedProfile + " profile." :
                    "Windows could not update the profile-specific local rules.");
                if (exit == 0) { discovery.SelectedIndex = 0; fileSharing.SelectedIndex = 0; }
                await ReadSharingStatus();
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            { Notify(ManagementOperationFailure(error)); }
            finally { busy = false; controls.IsEnabled = true; UpdateApply(); }
        };
        page.Children.Add(AppletSection("Sharing by network profile", controls));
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

        void UpdateApply() => apply.IsEnabled = !busy && (discovery.SelectedIndex > 0 || fileSharing.SelectedIndex > 0);

        async Task ReadSharingStatus()
        {
            if (profile.SelectedItem is not string selectedProfile) return;
            var request = ++statusRequest;
            discoveryStatus.Text = sharingStatus.Text = "Checking effective rules…";
            try
            {
                var rows = JsonRows(await ReadPowerShell(
                    "Get-NetFirewallRule -PolicyStore ActiveStore | Where-Object { $_.Name -like 'NETDIS-*' -or $_.Name -like 'FPS-*' } | ForEach-Object { " +
                    "[pscustomobject]@{ Name=$_.Name; Profile=[string]$_.Profile; Enabled=([string]$_.Enabled -eq 'True') } } | ConvertTo-Json -Compress"));
                if (request != statusRequest) return;
                var rules = rows.Where(row =>
                {
                    var applies = Field(row, "Profile");
                    return applies == "Any" || applies.Split(',', StringSplitOptions.TrimEntries).Contains(selectedProfile, StringComparer.OrdinalIgnoreCase);
                }).ToArray();
                discoveryStatus.Text = Status("NETDIS-");
                sharingStatus.Text = Status("FPS-");

                string Status(string prefix)
                {
                    var group = rules.Where(row => Field(row, "Name").StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
                    var active = group.Count(row => bool.TryParse(Field(row, "Enabled"), out var enabled) && enabled);
                    return group.Length == 0 ? "Windows reports no matching rules." : active == 0 ? "Off" :
                        active == group.Length ? "On" : $"{active} of {group.Length} rules enabled";
                }
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            {
                if (request == statusRequest)
                    discoveryStatus.Text = sharingStatus.Text = "Windows did not report the current rules.";
            }
        }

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

        static TextBlock AddSharingRule(Panel panel, string label, ComboBox picker)
        {
            panel.Children.Add(Text(label, 13, Ink, FontWeights.SemiBold));
            var state = ControlPanelPresentation.Label("Checking effective rules…", 12, secondary: true);
            AutomationProperties.SetLiveSetting(state, AutomationLiveSetting.Polite);
            panel.Children.Add(state);
            panel.Children.Add(picker);
            return state;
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
        var icon = ControlPanelPresentation.Icon(AppletArtwork(canonical, 48), 27);
        icon.Margin = new Thickness(0, 0, 9, 0);
        DockPanel.SetDock(icon, Dock.Left);
        content.Children.Add(icon);
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(ControlPanelPresentation.Label(title, 13, emphasis: true));
        label.Children.Add(ControlPanelPresentation.Label(description, 11.5, secondary: true));
        content.Children.Add(label);
        var button = new Button
        {
            Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 5),
            BorderThickness = new Thickness(1)
        };
        button.SetResourceReference(Control.BackgroundProperty, "FylrChromeSurface");
        button.SetResourceReference(Control.BorderBrushProperty, "FylrPanelEdge");
        AutomationProperties.SetName(button, title);
        button.Click += (_, _) => OpenControlPanelLocation(AppletLocation(canonical), false);
        ControlPanelPresentation.Accent(button, icon);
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
