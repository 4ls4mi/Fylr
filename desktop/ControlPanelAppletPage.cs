using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    const uint GetKeyDelay = 0x16, SetKeyDelay = 0x17, GetKeyRate = 0x0A, SetKeyRate = 0x0B;
    const uint PersistAndBroadcastSetting = 3, EnumeratePowerSchemes = 16;

    FrameworkElement BuildControlPanelApplet(ControlPanelView.Applet applet)
    {
        var canonical = applet.Canonical.ToUpperInvariant();
        if (canonical == "FYLR.TASKMANAGER") return BuildTaskManagerPage();
        var fullHeight = canonical is "MICROSOFT.PROGRAMSANDFEATURES" or "MICROSOFT.DEVICEMANAGER" or "MICROSOFT.BITLOCKERDRIVEENCRYPTION" or
            "MICROSOFT.NETWORKANDSHARINGCENTER" or "FYLR.NETWORKCONNECTIONS" or "FYLR.ADVANCEDSHARINGSETTINGS" or "FYLR.MEDIASTREAMINGOPTIONS";
        var identity = Horizontal();
        identity.Margin = new Thickness(0, 0, 0, 16);
        Put(identity, new Image
        {
            Source = ControlPanelIcons.Create(applet.Canonical), Width = 48, Height = 48,
            Margin = new Thickness(0, 0, 12, 0), IsHitTestVisible = false
        });
        Put(identity, Text(applet.Label, 23, Ink, FontWeights.SemiBold));

        var controls = canonical switch
        {
            "MICROSOFT.MOUSE" => BuildMouseApplet(),
            "MICROSOFT.KEYBOARD" => Compose(BuildKeyboardApplet(), BuildKeyboardOptionsSection()),
            "MICROSOFT.SOUND" => Compose(BuildSoundApplet(), BuildSoundDevicesSection()),
            "MICROSOFT.POWEROPTIONS" => Compose(BuildPowerApplet(), BuildPowerOptionsSection()),
            "FYLR.POWEROPTIONS" => Compose(BuildPowerApplet(), BuildPowerOptionsSection()),
            "FYLR.INTERNETOPTIONS" => Compose(BuildInternetOptionsApplet(), BuildInternetOptionsExtras()),
            "FYLR.WINDOWSDEFENDERFIREWALL" => Compose(BuildFirewallApplet(), BuildFirewallExtrasSection()),
            "MICROSOFT.NETWORKANDSHARINGCENTER" => Compose(BuildNetworkSharingCenter(), BuildNetworkProfileSection()),
            "FYLR.NETWORKCONNECTIONS" => BuildNetworkConnections(),
            "FYLR.ADVANCEDSHARINGSETTINGS" => BuildAdvancedSharingSettings(),
            "FYLR.MEDIASTREAMINGOPTIONS" => BuildMediaStreamingOptions(),
            "MICROSOFT.FOLDEROPTIONS" => Compose(BuildFolderOptionsApplet(), BuildExplorerOptionsSection()),
            "MICROSOFT.DEVICESANDPRINTERS" => Compose(BuildPrintersApplet(), BuildPrinterListSection()),
            "MICROSOFT.DEFAULTPROGRAMS" => Compose(BuildFylrDefaultsApplet(), BuildDefaultAppsReadout()),
            "MICROSOFT.PROGRAMSANDFEATURES" => BuildProgramsApplet(),
            "MICROSOFT.DEVICEMANAGER" => BuildDeviceManagerApplet(),
            "MICROSOFT.BITLOCKERDRIVEENCRYPTION" => BuildBitLockerApplet(),
            "MICROSOFT.WINDOWSFIREWALL" or "MICROSOFT.WINDOWSDEFENDERFIREWALL" => Compose(BuildFirewallApplet(), BuildFirewallExtrasSection()),
            "MICROSOFT.INTERNETOPTIONS" => Compose(BuildInternetOptionsApplet(), BuildInternetOptionsExtras()),
            _ => BuildAdditionalControlPanelApplet(applet.Canonical) ?? BuildSystemApplet(applet.Canonical)
        };

        var windows = Capsule("\uE8A7", controls == null ? "Open Windows controls" : "Open additional controls in Windows", () =>
        {
            if (!ControlPanelView.OpenControlPanel(applet.Canonical)) Notify("Windows could not open " + applet.Label + ".");
        });
        windows.HorizontalAlignment = HorizontalAlignment.Left;
        windows.Margin = new Thickness(0, 12, 0, 0);
        if (fullHeight && controls != null)
        {
            var pageLayout = new DockPanel { Margin = new Thickness(30, 0, 30, 14) };
            Put(pageLayout, identity, Dock.Top);
            if (controls == null && canonical is not ("MICROSOFT.PROGRAMSANDFEATURES" or "MICROSOFT.NETWORKANDSHARINGCENTER" or
                "FYLR.NETWORKCONNECTIONS" or "FYLR.ADVANCEDSHARINGSETTINGS" or "FYLR.MEDIASTREAMINGOPTIONS" or
                "FYLR.INTERNETOPTIONS" or "FYLR.WINDOWSDEFENDERFIREWALL")) Put(pageLayout, windows, Dock.Bottom);
            Put(pageLayout, controls);
            return pageLayout;
        }

        var page = PageBody();
        page.Children.Add(identity);
        if (controls != null) page.Children.Add(controls);
        if (controls == null && canonical is not ("MICROSOFT.MOUSE" or "MICROSOFT.NETWORKANDSHARINGCENTER" or "FYLR.NETWORKCONNECTIONS" or
            "FYLR.ADVANCEDSHARINGSETTINGS" or "FYLR.MEDIASTREAMINGOPTIONS" or "FYLR.INTERNETOPTIONS" or
            "FYLR.WINDOWSDEFENDERFIREWALL")) page.Children.Add(windows);
        return new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    bool ConfirmWindowsChange(string artwork, string title, string subject, string explanation, string action, bool requiresElevation = true)
    {
        var detail = requiresElevation ? explanation + " Windows may ask for administrator approval." : explanation;
        return ConfirmAction(title, subject, detail, action, "\uE7BA", artwork: ControlPanelIcons.Create(artwork));
    }

    FrameworkElement BuildKeyboardApplet()
    {
        var controls = new StackPanel();
        var delay = AddSystemSlider(controls, "Repeat delay (short to long)", 0, 3, ReadSystemUInt(GetKeyDelay));
        var speed = AddSystemSlider(controls, "Repeat rate (slow to fast)", 0, 31, ReadSystemUInt(GetKeyRate));
        var trial = new TextBox { Margin = new Thickness(0, 6, 0, 10), MaxWidth = 400, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 220, MinHeight = 34 };
        AutomationProperties.SetName(trial, "Type here to test keyboard repeat");
        controls.Children.Add(Text("Type here to test keyboard repeat", 13, Muted));
        controls.Children.Add(trial);
        AddApplyButton(controls, () =>
        {
            var success = !delay.IsEnabled || ReadSystemUInt(GetKeyDelay) == (uint)delay.Value || SetSystemUInt(SetKeyDelay, (uint)delay.Value);
            return (!speed.IsEnabled || ReadSystemUInt(GetKeyRate) == (uint)speed.Value || SetSystemUInt(SetKeyRate, (uint)speed.Value)) && success;
        });
        return controls;
    }

    static Slider AddSystemSlider(Panel controls, string label, uint min, uint max, uint? current)
    {
        var heading = Text(label, 14, Ink, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 4, 0, 2);
        controls.Children.Add(heading);
        var slider = new Slider
        {
            Minimum = min, Maximum = max, Value = Math.Clamp(current ?? min, min, max), TickFrequency = 1, IsSnapToTickEnabled = true,
            Width = 260, Margin = new Thickness(0, 3, 0, 12), HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = current.HasValue, AutoToolTipPlacement = System.Windows.Controls.Primitives.AutoToolTipPlacement.TopLeft
        };
        AutomationProperties.SetName(slider, label);
        controls.Children.Add(slider);
        return slider;
    }

    void AddApplyButton(Panel controls, Func<bool> apply, string label = "Apply")
    {
        var button = Capsule("\uE73E", label, () => Notify(apply() ? "Settings applied." : "Windows could not apply every setting."));
        button.Margin = new Thickness(0, 8, 0, 0);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        controls.Children.Add(button);
    }

    FrameworkElement BuildPowerApplet()
    {
        var controls = new StackPanel();
        var plans = PowerPlans().ToArray();
        if (plans.Length == 0)
        {
            controls.Children.Add(Text("Windows did not report any power plans.", 13, Muted));
            return controls;
        }
        var choices = new ComboBox
        {
            ItemsSource = plans, DisplayMemberPath = nameof(PowerPlan.Name), MaxWidth = 400, MinWidth = 230,
            Margin = new Thickness(0, 6, 0, 4), HorizontalAlignment = HorizontalAlignment.Left
        };
        var active = ActivePowerPlan();
        choices.SelectedItem = plans.FirstOrDefault(plan => plan.Id == active);
        controls.Children.Add(Text("Active power plan", 14, Ink, FontWeights.SemiBold));
        controls.Children.Add(choices);
        AutomationProperties.SetName(choices, "Active power plan");
        AddApplyButton(controls, () =>
        {
            if (choices.SelectedItem is not PowerPlan choice) return false;
            var id = choice.Id;
            return PowerSetActiveScheme(IntPtr.Zero, ref id) == 0;
        });
        return controls;
    }

    FrameworkElement BuildFolderOptionsApplet()
    {
        var controls = new StackPanel();
        controls.Children.Add(Toggle("Show hidden items in Fylr", prefs.Hidden, value => SetExplorerDisplay(() => prefs.Hidden = value)));
        controls.Children.Add(Toggle("Show protected operating system files in Fylr", prefs.ShowProtectedSystemFiles,
            value => SetExplorerDisplay(() => prefs.ShowProtectedSystemFiles = value)));
        controls.Children.Add(Toggle("Always show the preview pane in Fylr", IsPreviewPaneEnabled, SetPreviewPane));
        return controls;
    }

    FrameworkElement BuildPrintersApplet()
    {
        var action = Capsule("\uE749", "Browse printers in Fylr", () => NavigateWindowsLocation("shell:PrintersFolder"));
        action.HorizontalAlignment = HorizontalAlignment.Left;
        return action;
    }

    FrameworkElement BuildFylrDefaultsApplet()
    {
        var action = Capsule("\uE713", "Open Fylr’s default file manager settings", OpenSettings);
        action.HorizontalAlignment = HorizontalAlignment.Left;
        return action;
    }

    static uint? ReadSystemUInt(uint action) => ReadSystemParameter(action, 0, out var value, 0) ? value : null;

    static bool SetSystemUInt(uint action, uint value) => WriteSystemParameter(action, value, IntPtr.Zero, PersistAndBroadcastSetting);

    sealed record PowerPlan(Guid Id, string Name);

    static Guid? ActivePowerPlan()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var id) != 0 || id == IntPtr.Zero) return null;
        try { return Marshal.PtrToStructure<Guid>(id); }
        finally { LocalFree(id); }
    }

    static IEnumerable<PowerPlan> PowerPlans()
    {
        var id = new byte[16];
        for (uint index = 0; index < 128; index++)
        {
            uint bytes = (uint)id.Length;
            if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, EnumeratePowerSchemes, index, id, ref bytes) != 0) yield break;
            if (bytes != id.Length) yield break;
            var guid = new Guid(id);
            uint required = 0;
            PowerReadFriendlyName(IntPtr.Zero, ref guid, IntPtr.Zero, IntPtr.Zero, null, ref required);
            if (required is < 2 or > 65536) continue;
            var name = new byte[required];
            if (PowerReadFriendlyName(IntPtr.Zero, ref guid, IntPtr.Zero, IntPtr.Zero, name, ref required) == 0)
                yield return new PowerPlan(guid, Encoding.Unicode.GetString(name).TrimEnd('\0'));
        }
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool ReadSystemParameter(uint action, uint input, out uint output, uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool WriteSystemParameter(uint action, uint input, IntPtr value, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetSystemMetrics", ExactSpelling = true)]
    static extern int GetMouseSystemMetric(int index);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr subgroup, uint type, uint index, [Out] byte[] output, ref uint size);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr subgroup, IntPtr setting, [Out] byte[]? output, ref uint size);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern IntPtr LocalFree(IntPtr address);
}
