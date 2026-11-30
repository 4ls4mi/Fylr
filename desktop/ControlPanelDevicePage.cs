using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Device = Fylr.NativeDeviceManager.Device;
using Operation = Fylr.NativeDeviceManager.Operation;

namespace Fylr;

sealed partial class FylrWindow
{
    FrameworkElement BuildDeviceManagerApplet()
    {
        var page = new StackPanel();
        var tools = Horizontal();
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var filter = new TextBox
        {
            ToolTip = "Search by name, category, driver, or device instance ID",
            MinHeight = 37, Margin = new Thickness(0, 0, 8, 0)
        };
        AutomationProperties.SetName(filter, "Search devices");
        var filterPlaceholder = Text("Search devices", 13, Muted);
        filterPlaceholder.VerticalAlignment = VerticalAlignment.Center;
        filterPlaceholder.Margin = new Thickness(12, 0, 12, 0);
        filterPlaceholder.IsHitTestVisible = false;
        var filterField = new Grid();
        filterField.Children.Add(filter);
        filterField.Children.Add(filterPlaceholder);
        var refresh = new Button { Content = Inline("\uE72C", "Refresh", Ink), ToolTip = "Refresh device status" };
        var scan = new Button
        {
            Content = Inline("\uE963", "Scan for hardware changes", Ink),
            ToolTip = "Scan for hardware changes with administrator approval"
        };
        var addDriver = new Button
        {
            Content = Inline("\uE710", "Add driver package", Ink),
            ToolTip = "Choose an INF file to stage or install its driver package", IsEnabled = NativeDeviceManager.CanImportDriver
        };
        AutomationProperties.SetName(refresh, "Refresh device status");
        AutomationProperties.SetName(scan, "Scan for hardware changes");
        AutomationProperties.SetName(addDriver, "Add driver package");
        refresh.Margin = new Thickness(0, 0, 6, 0);
        scan.Margin = new Thickness(0, 0, 6, 0);
        scan.IsEnabled = NativeDeviceManager.CanManage;
        actions.Children.Add(refresh);
        actions.Children.Add(scan);
        actions.Children.Add(addDriver);
        Put(tools, actions, Dock.Right);
        Put(tools, filterField);
        page.Children.Add(tools);
        var compactTools = false;
        tools.SizeChanged += (_, args) =>
        {
            var compact = args.NewSize.Width < 670;
            if (compact == compactTools) return;
            compactTools = compact;
            refresh.Content = compact ? Glyph("\uE72C", 15, Ink) : Inline("\uE72C", "Refresh", Ink);
            scan.Content = compact ? Glyph("\uE963", 15, Ink) : Inline("\uE963", "Scan for hardware changes", Ink);
            addDriver.Content = compact ? Glyph("\uE710", 15, Ink) : Inline("\uE710", "Add driver package", Ink);
        };

        var feedback = Text("Reading devices…", 13, Muted);
        feedback.Margin = new Thickness(0, 8, 0, 8);
        feedback.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        page.Children.Add(feedback);

        var tree = new TreeView
        {
            Height = 390, Background = Surface, Foreground = Ink, BorderBrush = Edge, Padding = new Thickness(4),
            BorderThickness = new Thickness(1)
        };
        tree.Resources[SystemColors.HighlightBrushKey] = Hover;
        tree.Resources[SystemColors.HighlightTextBrushKey] = Ink;
        tree.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = CardSurface;
        tree.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = Ink;
        VirtualizingPanel.SetIsVirtualizing(tree, true);
        VirtualizingPanel.SetVirtualizationMode(tree, VirtualizationMode.Recycling);
        AutomationProperties.SetName(tree, "Devices by category");

        var details = new ContentControl();
        var devicePanel = new Grid();
        devicePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        devicePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        devicePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        devicePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        devicePanel.Children.Add(tree);
        At(devicePanel, details, 1, 0);
        page.Children.Add(devicePanel);
        devicePanel.SizeChanged += (_, args) =>
        {
            var wide = args.NewSize.Width >= 820;
            devicePanel.ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            Grid.SetRow(details, wide ? 0 : 1);
            Grid.SetColumn(details, wide ? 1 : 0);
            details.Margin = wide ? new Thickness(12, 0, 0, 0) : new Thickness(0, 10, 0, 0);
        };
        var icons = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        List<Device> inventory = [];
        bool busy = false, loaded = false;
        Device? selected = null;

        FrameworkElement DeviceRow(Device device, bool isCategory)
        {
            var asset = DeviceCategoryIcon(device.Class);
            if (!icons.TryGetValue(asset, out var artwork))
                icons.Add(asset, artwork = CreateDeviceCategoryArtwork(asset));
            var row = Horizontal();
            row.Margin = new Thickness(0, 2, 0, 2);
            var edge = isCategory ? 23 : 19;
            Put(row, new Image { Source = artwork, Width = edge, Height = edge, Margin = new Thickness(0, 0, 7, 0) });
            var label = Text(isCategory ? device.Category : device.Name, 13, Ink,
                isCategory ? FontWeights.SemiBold : FontWeights.Normal);
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            if (!isCategory && device.Problem != null)
            {
                var problem = Text(device.Disabled ? "Disabled" : $"Code {device.Problem}", 11, Muted);
                problem.Margin = new Thickness(11, 0, 1, 0);
                Put(row, problem, Dock.Right);
            }
            Put(row, label);
            return row;
        }

        void RenderDetails()
        {
            if (selected is not { } device)
            {
                details.Content = Text("Select a device to view its status and driver.", 13, Muted);
                return;
            }
            var info = new StackPanel();
            info.Children.Add(AppletFacts(("Device status", device.Status), ("Category", device.Category),
                ("Manufacturer", device.Manufacturer), ("Location", device.Location), ("Driver provider", device.DriverProvider),
                ("Driver version", device.DriverVersion), ("Device instance ID", device.InstanceId)));
            var deviceActions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var properties = Capsule("\uE946", "Device properties", () => OpenDeviceProperties(device));
            properties.IsEnabled = !busy;
            deviceActions.Children.Add(properties);
            deviceActions.Children.Add(Capsule("\uE8C8", "Copy device instance ID", () => CopyText(device.InstanceId)));
            if (device.Disabled || device.CanDisable)
            {
                var op = device.Disabled ? Operation.Enable : Operation.Disable;
                var toggle = new Button { Content = device.Disabled ? "Enable device" : "Disable device" };
                toggle.IsEnabled = !busy && NativeDeviceManager.CanManage;
                toggle.Click += async (_, _) => await RunOperation(op, device);
                deviceActions.Children.Add(toggle);
            }
            if (!device.Disabled && device.IsStarted)
            {
                var restart = new Button { Content = "Restart device" };
                restart.IsEnabled = !busy && NativeDeviceManager.CanManage;
                restart.Click += async (_, _) => await RunOperation(Operation.Restart, device);
                deviceActions.Children.Add(restart);
            }
            info.Children.Add(deviceActions);
            details.Content = AppletSection(device.Name, info);
        }

        void RenderInventory()
        {
            var query = filter.Text.Trim();
            var keepSelected = selected?.InstanceId;
            var expanded = tree.Items.OfType<TreeViewItem>().Where(item => item.IsExpanded)
                .Select(item => (string)item.Tag).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            tree.Items.Clear();
            var matched = inventory.Where(device => DeviceMatches(device, query)).ToList();
            foreach (var category in matched.GroupBy(device => device.Category, StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase))
            {
                var group = new TreeViewItem { Header = DeviceRow(category.First(), true), Tag = category.Key };
                AutomationProperties.SetName(group, category.Key);
                tree.Items.Add(group);
                group.IsExpanded = query.Length > 0 || expanded.Contains(category.Key);
                foreach (var device in category.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    var row = new TreeViewItem { Header = DeviceRow(device, false), Tag = device, ToolTip = device.Status };
                    AutomationProperties.SetName(row, device.Name);
                    AutomationProperties.SetHelpText(row, device.Status);
                    row.MouseDoubleClick += (_, args) =>
                    {
                        if (busy || args.ChangedButton != System.Windows.Input.MouseButton.Left) return;
                        args.Handled = true;
                        OpenDeviceProperties(device);
                    };
                    group.Items.Add(row);
                    if (device.InstanceId.Equals(keepSelected, StringComparison.OrdinalIgnoreCase))
                    {
                        group.IsExpanded = true;
                        row.IsSelected = true;
                    }
                }
            }
            feedback.Text = $"{matched.Count:N0} {(matched.Count == 1 ? "device" : "devices")}";
        }

        void SetBusy(bool value)
        {
            busy = value;
            filter.IsEnabled = !value;
            refresh.IsEnabled = !value;
            scan.IsEnabled = !value && NativeDeviceManager.CanManage;
            addDriver.IsEnabled = !value && NativeDeviceManager.CanImportDriver;
            RenderDetails();
        }

        async Task UpdateInventory()
        {
            try
            {
                inventory = await Task.Run(NativeDeviceManager.ReadDevices);
                RenderInventory();
            }
            catch (Win32Exception error)
            {
                feedback.Text = $"Windows could not read the device list (code {error.NativeErrorCode}).";
            }
        }

        async Task RefreshDevices()
        {
            if (busy) return;
            SetBusy(true);
            feedback.Text = "Reading devices…";
            try { await UpdateInventory(); }
            finally { SetBusy(false); }
        }

        async Task RunOperation(Operation operation, Device? device = null)
        {
            if (busy || (device != null && !ConfirmDeviceAction(operation, device))) return;
            SetBusy(true);
            feedback.Text = "Waiting for the Windows device operation…";
            try
            {
                var result = await NativeDeviceManager.ApplyAsync(operation, device);
                await UpdateInventory();
                feedback.Text = $"{result} {feedback.Text}";
            }
            finally { SetBusy(false); }
        }

        tree.SelectedItemChanged += (_, args) =>
        {
            selected = (args.NewValue as TreeViewItem)?.Tag as Device;
            RenderDetails();
        };
        filter.TextChanged += (_, _) =>
        {
            filterPlaceholder.Visibility = filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            RenderInventory();
        };
        refresh.Click += async (_, _) => await RefreshDevices();
        scan.Click += async (_, _) => await RunOperation(Operation.Scan);
        addDriver.Click += async (_, _) =>
        {
            if (busy) return;
            var path = ChoosePath("Choose a driver package with Fylr", null, ("Driver setup information", [".inf"]));
            if (path == null) return;
            if (NativeDeviceManager.DriverPackageArguments(path, install: false) == null)
            {
                feedback.Text = "Choose an existing driver setup information (.inf) file.";
                return;
            }
            var install = ConfirmDriverPackageImport(path);
            if (install == null) return;
            SetBusy(true);
            feedback.Text = "Waiting for Windows to add the driver package…";
            try
            {
                var result = await NativeDeviceManager.ImportDriverPackage(path, install.Value);
                await UpdateInventory();
                feedback.Text = $"{result} {feedback.Text}";
            }
            finally { SetBusy(false); }
        };
        page.Loaded += async (_, _) =>
        {
            if (loaded) return;
            loaded = true;
            await RefreshDevices();
        };
        RenderDetails();
        return page;
    }

    static bool DeviceMatches(Device device, string query) =>
        query.Length == 0 || device.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        device.Category.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        device.InstanceId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        device.Manufacturer?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true ||
        device.DriverProvider?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true ||
        device.DriverVersion?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;

    static string DeviceCategoryIcon(string category) => category.ToUpperInvariant() switch
    {
        "AUDIOENDPOINT" or "MEDIA" or "AUDIOPROCESSINGOBJECT" => "Microsoft.Sound",
        "BATTERY" => "Microsoft.PowerOptions",
        "BLUETOOTH" => "Bluetooth",
        "CAMERA" or "IMAGE" => "Camera",
        "DISPLAY" or "MONITOR" => "Microsoft.System",
        "DISKDRIVE" or "VOLUME" or "SCSIADAPTER" or "HDC" or "WPD" => "Microsoft.StorageSpaces",
        "KEYBOARD" => "Microsoft.Keyboard",
        "MOUSE" => "Microsoft.Mouse",
        "NET" or "NETCLIENT" or "NETSERVICE" or "NETTRANS" => "Microsoft.NetworkAndSharingCenter",
        "PORTS" or "MODEM" => "Microsoft.PhoneAndModem",
        "PRINTER" or "PRINTQUEUE" => "Microsoft.DevicesAndPrinters",
        "SECURITYDEVICES" or "SMARTCARDREADER" => "Microsoft.CredentialManager",
        "USB" or "USBDEVICE" => "USB",
        _ => "Microsoft.DeviceManager"
    };

    static ImageSource CreateDeviceCategoryArtwork(string asset)
    {
        var symbol = asset switch
        {
            "Bluetooth" => "M 10,9 L 22,22 L 16,27 V 5 L 22,10 L 10,23",
            "Camera" => "M 6,12 H 11 L 13,9 H 19 L 21,12 H 26 V 23 H 6 Z M 16,13.5 A 3.5,3.5 0 1 0 16,20.5 A 3.5,3.5 0 1 0 16,13.5",
            "USB" => "M 16,7 V 25 M 13,10 L 16,7 L 19,10 M 16,20 L 10,15 V 12 M 16,17 L 22,12 V 11 M 9,10 H 11 V 12 H 9 Z M 21,9 H 23 V 11 H 21 Z M 14,25 A 2,2 0 1 0 18,25 A 2,2 0 1 0 14,25",
            _ => null
        };
        if (symbol == null) return ControlPanelIcons.Create(asset);

        var drawing = new DrawingGroup();
        var ink = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Violet;
        var paper = SystemParameters.HighContrast ? SystemColors.WindowBrush : ThemeBrush(FoundryTheme.Elevated);
        drawing.Children.Add(new GeometryDrawing(paper, new Pen(ink, 1), new RectangleGeometry(new Rect(.75, .75, 30.5, 30.5), 8, 8)));
        drawing.Children.Add(new GeometryDrawing(null, new Pen(ink, 1.7) { LineJoin = PenLineJoin.Round }, Geometry.Parse(symbol)));
        return new DrawingImage(drawing);
    }

    bool ConfirmDeviceAction(Operation operation, Device device)
    {
        var (title, button, prompt) = operation switch
        {
            Operation.Disable => ("Disable device", "Disable", "The device will stop working until it is enabled again."),
            Operation.Restart => ("Restart device", "Restart", "The device will be temporarily interrupted."),
            _ => ("Enable device", "Enable", "Windows will attempt to start the device.")
        };
        return ConfirmWindowsChange("Microsoft.DeviceManager", title, device.Name, prompt, button);
    }
}
