using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Device = Fylr.NativeDeviceManager.Device;

namespace Fylr;

sealed partial class FylrWindow
{
    FrameworkElement BuildMouseApplet()
    {
        var tabs = new TabControl();
        tabs.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Fylr.Desktop;component/ControlPanelMouseTheme.xaml")
        });
        tabs.Style = (Style)tabs.Resources["FylrMouseTabs"];
        var tabStyle = (Style)tabs.Resources["FylrMouseTab"];
        AutomationProperties.SetName(tabs, "Mouse Properties");
        AutomationProperties.SetAutomationId(tabs, "Fylr.Mouse.Tabs");
        var pages = new (string Header, FrameworkElement Content)[]
        {
            ("Buttons", BuildMouseButtons()),
            ("Pointers", BuildWindowsCursorAppearance()),
            ("Pointer Options", BuildMousePointerOptions()),
            ("Wheel", BuildMouseWheel()),
            ("Hardware", BuildMouseHardware())
        };
        foreach (var (header, content) in pages) tabs.Items.Add(new TabItem { Header = header, Style = tabStyle, Content = content });
        var visit = this.tabs[currentTab].Scroll;
        tabs.SelectedIndex = Math.Clamp(visit.AppletSection, 0, pages.Length - 1);
        tabs.SelectionChanged += (_, args) =>
        {
            if (args.Source == tabs && tabs.SelectedIndex >= 0) visit.AppletSection = tabs.SelectedIndex;
        };
        return tabs;
    }

    FrameworkElement BuildMouseHardware()
    {
        var content = new StackPanel();
        var list = ManagementTable("Mouse hardware",
            ("Device", nameof(Device.Name), 240), ("Device type", nameof(Device.Category), 220));
        list.Columns[1].MinWidth = 180;
        list.Columns[1].Width = new DataGridLength(1, DataGridLengthUnitType.Star);
        list.Height = 170;
        list.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        list.Margin = new Thickness(0, 0, 0, 10);
        content.Children.Add(list);
        var actions = new WrapPanel();
        var properties = Capsule("\uE946", "Open device properties in new window", () => { });
        var refresh = Capsule("\uE72C", "Refresh mouse devices", () => { });
        properties.Margin = new Thickness(0, 0, 7, 5);
        refresh.Margin = new Thickness(0, 0, 7, 5);
        actions.Children.Add(properties);
        actions.Children.Add(refresh);
        content.Children.Add(actions);
        var status = ManagementStatus();
        content.Children.Add(status);
        var details = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 8, 0, 0) };
        content.Children.Add(details);
        var busy = false;
        var initialized = false;
        properties.IsEnabled = false;
        properties.Click += (_, _) => OpenSelected();
        refresh.Click += (_, _) => _ = Reload();
        list.SelectionChanged += (_, _) => ShowSelection();
        content.Loaded += (_, _) =>
        {
            if (!initialized) _ = Reload();
        };
        return AppletSection("Mice and other pointing devices", content);

        void OpenSelected()
        {
            if (!busy && list.SelectedItem is Device selected) OpenDeviceProperties(selected);
        }

        void ShowSelection()
        {
            var selected = list.SelectedItem as Device;
            properties.IsEnabled = !busy && selected != null;
            details.Content = selected == null ? null : AppletSection("Selected device", AppletFacts(
                ("Device", selected.Name), ("Device type", selected.Category),
                ("Manufacturer", string.IsNullOrWhiteSpace(selected.Manufacturer) ? "Unavailable" : selected.Manufacturer),
                ("Location", string.IsNullOrWhiteSpace(selected.Location) ? "Unavailable" : selected.Location),
                ("Device status", selected.Status)));
        }

        async Task Reload()
        {
            if (busy) return;
            busy = true;
            refresh.IsEnabled = properties.IsEnabled = false;
            status.Text = "Reading mouse devices…";
            var selectedId = (list.SelectedItem as Device)?.InstanceId;
            try
            {
                var devices = await Task.Run(() => NativeDeviceManager.ReadDevices().Where(device => IsMouseDevice(device.Class))
                    .OrderBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
                list.ItemsSource = devices;
                list.SelectedItem = devices.FirstOrDefault(device => device.InstanceId == selectedId) ?? devices.FirstOrDefault();
                if (list.SelectedItem is Device selection) list.ScrollIntoView(selection);
                status.Text = devices.Length == 0 ? "Windows did not report any connected mouse devices." : "";
                initialized = true;
            }
            catch (Win32Exception error) { status.Text = $"Windows could not read mouse hardware (code {error.NativeErrorCode})."; }
            finally
            {
                busy = false;
                refresh.IsEnabled = true;
                properties.IsEnabled = list.SelectedItem is Device;
            }
        }
    }

    static bool IsMouseDevice(string setupClass) => setupClass.Equals("Mouse", StringComparison.OrdinalIgnoreCase);
}
