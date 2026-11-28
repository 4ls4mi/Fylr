using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Device = Fylr.NativeDeviceManager.Device;
using DeviceProperties = Fylr.NativeDeviceManager.DeviceProperties;

namespace Fylr;

sealed partial class FylrWindow
{
    void OpenDeviceProperties(Device device) => BuildDevicePropertiesWindow(device).Show();

    Window BuildDevicePropertiesWindow(Device device)
    {
        var page = new DockPanel { Margin = new Thickness(19) };
        var icon = CreateDeviceCategoryArtwork(DeviceCategoryIcon(device.Class));
        var identity = Horizontal();
        Put(identity, new Image { Source = icon, Width = 46, Height = 46, Margin = new Thickness(0, 0, 12, 0) });
        var heading = Text(device.Name, 19, Ink, FontWeights.SemiBold);
        heading.TextWrapping = TextWrapping.Wrap;
        heading.VerticalAlignment = VerticalAlignment.Center;
        Put(identity, heading);
        identity.Margin = new Thickness(0, 0, 0, 12);
        Put(page, identity, Dock.Top);

        var dialog = Dialog(device.Name + " Properties", page, 780, 620);
        dialog.Icon = icon;
        dialog.MinWidth = 470;
        dialog.MinHeight = 430;
        var navigation = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10)
        };
        Put(page, navigation, Dock.Top);
        var close = ButtonFor("Close", dialog.Close);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 9, 0, 0);
        Put(page, close, Dock.Bottom);
        var content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Put(page, content);

        DeviceProperties? details = null;
        string? errorText = null;
        int section = 0;
        var names = new[] { "General", "Driver", "Hardware IDs" };
        var choices = new Button[names.Length];
        void Display()
        {
            for (var i = 0; i < choices.Length; i++)
                choices[i].Background = i == section ? Hover : CardSurface;
            content.Content = section switch
            {
                0 => AppletSection("Device information", AppletFacts(("Device status", device.Status),
                    ("Device category", device.Category), ("Manufacturer", device.Manufacturer), ("Location", device.Location),
                    ("Device instance ID", device.InstanceId), ("Enumerator", details?.Enumerator), ("Device service", details?.Service),
                    ("Device class GUID", details?.ClassId.ToString("B")))),
                1 when details != null => BuildDeviceDriverDetails(device, details, dialog.Close),
                2 when details != null => BuildDeviceIdentifierDetails(device, details),
                _ => Text(errorText ?? "Reading device properties…", 13, Muted)
            };
            content.ScrollToTop();
        }

        for (var index = 0; index < names.Length; index++)
        {
            var current = index;
            var action = ButtonFor(names[index], () =>
            {
                section = current;
                Display();
            });
            action.Margin = new Thickness(0, 0, 7, 0);
            choices[index] = action;
            navigation.Children.Add(action);
        }
        dialog.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            dialog.Close();
        };
        dialog.Loaded += async (_, _) =>
        {
            try { details = await Task.Run(() => NativeDeviceManager.ReadDeviceProperties(device.InstanceId)); }
            catch (Win32Exception error) { errorText = $"Windows could not read device properties (code {error.NativeErrorCode})."; }
            if (dialog.IsVisible) Display();
        };
        Display();
        return dialog;
    }

    FrameworkElement BuildDeviceDriverDetails(Device device, DeviceProperties details, Action closeProperties)
    {
        var panel = new StackPanel();
        var store = details.Store;
        panel.Children.Add(AppletSection("Installed driver", AppletFacts(("Driver", details.DriverName),
            ("Provider", device.DriverProvider), ("Version", device.DriverVersion), ("Driver date", details.DriverDate?.ToString("d")),
            ("Published INF", details.DriverInf), ("INF section", details.DriverSection),
            ("Matching device ID", details.MatchingId), ("Driver rank", details.Rank is uint rank ? $"0x{rank:X8}" : null))));
        var package = new StackPanel();
        package.Children.Add(AppletFacts(("Driver Store INF", store?.InfPath),
            ("Windows catalog signer", store?.Signature?.Signer), ("Catalog file", store?.Signature?.Catalog)));
        if (store != null && Path.GetDirectoryName(store.InfPath) is { } directory)
        {
            var folder = Capsule("\uE838", "Open driver package folder", () =>
            {
                Navigate(directory);
                closeProperties();
            });
            folder.HorizontalAlignment = HorizontalAlignment.Left;
            folder.Margin = new Thickness(0, 8, 0, 6);
            package.Children.Add(folder);
        }
        panel.Children.Add(AppletSection("Driver package", package));
        var filesTitle = store?.FileListTruncated == true ? $"Package files (first {store.Files.Length:N0})" : "Package files";
        panel.Children.Add(DevicePropertyList(filesTitle, store?.Files ?? []));
        return panel;
    }

    FrameworkElement BuildDeviceIdentifierDetails(Device device, DeviceProperties details)
    {
        var panel = new StackPanel();
        panel.Children.Add(DevicePropertyList("Device instance ID", [device.InstanceId]));
        panel.Children.Add(DevicePropertyList("Hardware IDs", details.HardwareIds));
        panel.Children.Add(DevicePropertyList("Compatible IDs", details.CompatibleIds));
        panel.Children.Add(DevicePropertyList("Location paths", details.LocationPaths));
        return panel;
    }

    FrameworkElement DevicePropertyList(string title, string[] values)
    {
        if (values.Length == 0) return AppletSection(title, Text("Windows did not report any values.", 13, Muted));
        var body = new StackPanel();
        var list = new TextBox
        {
            Text = string.Join(Environment.NewLine, values), IsReadOnly = true, AcceptsReturn = true,
            IsUndoEnabled = false, MaxHeight = 185, MinHeight = 36, TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top
        };
        AutomationProperties.SetName(list, title);
        body.Children.Add(list);
        var copy = Capsule("\uE8C8", "Copy all values", () => CopyText(list.Text));
        AutomationProperties.SetName(copy, "Copy " + title.ToLowerInvariant());
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        copy.Margin = new Thickness(0, 7, 0, 0);
        body.Children.Add(copy);
        return AppletSection(title, body);
    }

    bool? ConfirmDriverPackageImport(string path)
    {
        var body = new StackPanel { Margin = new Thickness(19) };
        var package = Text(Path.GetFileName(path), 17, Ink, FontWeights.SemiBold);
        package.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(package);
        var location = Text(path, 12, Muted);
        location.TextWrapping = TextWrapping.Wrap;
        location.Margin = new Thickness(0, 4, 0, 11);
        body.Children.Add(location);
        var signature = Text("Checking the driver’s Windows catalog signature…", 13, Muted);
        signature.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(signature);
        var install = new CheckBox { Content = "Also install or update on matching devices", Margin = new Thickness(0, 12, 0, 8) };
        body.Children.Add(install);
        var explanation = Text("Windows adds the package to its Driver Store. If requested, Windows applies it on matching devices where its driver ranking permits. Windows will ask for administrator approval.", 13, Muted);
        explanation.TextWrapping = TextWrapping.Wrap;
        explanation.Margin = new Thickness(0, 0, 0, 14);
        body.Children.Add(explanation);

        var dialog = Dialog("Add driver package", body, 510, 265);
        dialog.SizeToContent = SizeToContent.Height;
        dialog.Icon = ControlPanelIcons.Create("Microsoft.DeviceManager");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = ButtonFor("Cancel", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        cancel.IsDefault = true;
        actions.Children.Add(cancel);
        var add = ButtonFor("Add package", () => dialog.DialogResult = true);
        add.Margin = new Thickness(7, 0, 0, 0);
        actions.Children.Add(add);
        body.Children.Add(actions);
        dialog.Loaded += async (_, _) =>
        {
            cancel.Focus();
            var result = await Task.Run(() => NativeDeviceManager.ReadDriverSignature(path));
            if (!dialog.IsVisible) return;
            signature.Text = string.IsNullOrWhiteSpace(result?.Signer)
                ? "Signer unavailable in Fylr. Windows verifies the package during import."
                : $"Windows catalog signer · {result.Signer}";
        };
        return dialog.ShowDialog() == true ? install.IsChecked == true : null;
    }
}
