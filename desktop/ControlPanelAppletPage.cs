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
    const uint GetPointerSpeed = 0x70, SetPointerSpeed = 0x71, SetPrimaryMouseButton = 0x21;
    const uint GetWheelLines = 0x68, SetWheelLines = 0x69, ScrollOneScreen = uint.MaxValue;
    const uint GetKeyDelay = 0x16, SetKeyDelay = 0x17, GetKeyRate = 0x0A, SetKeyRate = 0x0B;
    const uint PersistAndBroadcastSetting = 3, EnumeratePowerSchemes = 16;

    FrameworkElement BuildControlPanelApplet(ControlPanelView.Applet applet)
    {
        var canonical = applet.Canonical.ToUpperInvariant();
        var fullHeight = canonical is "MICROSOFT.PROGRAMSANDFEATURES" or "MICROSOFT.DEVICEMANAGER" or "MICROSOFT.BITLOCKERDRIVEENCRYPTION";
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
            "MICROSOFT.KEYBOARD" => BuildKeyboardApplet(),
            "MICROSOFT.SOUND" => BuildSoundApplet(),
            "MICROSOFT.POWEROPTIONS" => BuildPowerApplet(),
            "MICROSOFT.FOLDEROPTIONS" => BuildFolderOptionsApplet(),
            "MICROSOFT.DEVICESANDPRINTERS" => BuildPrintersApplet(),
            "MICROSOFT.DEFAULTPROGRAMS" => BuildFylrDefaultsApplet(),
            "MICROSOFT.PROGRAMSANDFEATURES" => BuildProgramsApplet(),
            "MICROSOFT.DEVICEMANAGER" => BuildDeviceManagerApplet(),
            "MICROSOFT.BITLOCKERDRIVEENCRYPTION" => BuildBitLockerApplet(),
            "MICROSOFT.WINDOWSFIREWALL" or "MICROSOFT.WINDOWSDEFENDERFIREWALL" => BuildFirewallApplet(),
            "MICROSOFT.INTERNETOPTIONS" => BuildInternetOptionsApplet(),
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
            if (canonical != "MICROSOFT.PROGRAMSANDFEATURES") Put(pageLayout, windows, Dock.Bottom);
            Put(pageLayout, controls);
            return pageLayout;
        }

        var page = PageBody();
        page.Children.Add(identity);
        if (controls != null) page.Children.Add(controls);
        if (canonical != "MICROSOFT.MOUSE") page.Children.Add(windows);
        return new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    bool ConfirmWindowsChange(string artwork, string title, string subject, string explanation, string action)
    {
        var content = new StackPanel { Margin = new Thickness(19) };
        var heading = Text(subject, 17, Ink, FontWeights.SemiBold);
        heading.TextTrimming = TextTrimming.None;
        heading.TextWrapping = TextWrapping.Wrap;
        content.Children.Add(heading);
        var detail = Text(explanation + " Windows may ask for administrator approval.", 13, Muted);
        detail.TextTrimming = TextTrimming.None;
        detail.TextWrapping = TextWrapping.Wrap;
        detail.Margin = new Thickness(0, 10, 0, 14);
        content.Children.Add(detail);
        var dialog = Dialog(title, content, 484, 195);
        dialog.SizeToContent = SizeToContent.Height;
        dialog.Icon = ControlPanelIcons.Create(artwork);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = ButtonFor("Cancel", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        cancel.IsDefault = true;
        buttons.Children.Add(cancel);
        var apply = ButtonFor(action, () => dialog.DialogResult = true);
        apply.Margin = new Thickness(7, 0, 0, 0);
        buttons.Children.Add(apply);
        content.Children.Add(buttons);
        dialog.Loaded += (_, _) => cancel.Focus();
        return dialog.ShowDialog() == true;
    }

    FrameworkElement BuildMouseApplet()
    {
        var controls = new StackPanel();
        var leftHanded = new CheckBox { Content = "Use the right mouse button as primary", Margin = new Thickness(0, 0, 0, 12) };
        leftHanded.IsChecked = MouseButtonsSwapped() != 0;
        controls.Children.Add(leftHanded);
        var speed = AddSystemSlider(controls, "Pointer speed", 1, 20, ReadSystemUInt(GetPointerSpeed));
        var linesValue = ReadSystemUInt(GetWheelLines);
        var lines = AddSystemSlider(controls, "Lines to scroll per notch", 0, 100, linesValue == ScrollOneScreen ? 3 : linesValue);
        var initialLineSlider = (uint)lines.Value;
        var pageAtATime = new CheckBox { IsChecked = linesValue == ScrollOneScreen, Content = "Scroll one screen at a time", Margin = new Thickness(0, 2, 0, 10) };
        controls.Children.Add(pageAtATime);
        lines.IsEnabled = pageAtATime.IsChecked != true;
        pageAtATime.Checked += (_, _) => lines.IsEnabled = false;
        pageAtATime.Unchecked += (_, _) => lines.IsEnabled = linesValue.HasValue;
        AddApplyButton(controls, () =>
        {
            var swapped = leftHanded.IsChecked == true ? 1u : 0u;
            var success = swapped == MouseButtonsSwapped() || SetSystemUInt(SetPrimaryMouseButton, swapped);
            if (speed.IsEnabled && ReadSystemUInt(GetPointerSpeed) != (uint)speed.Value)
                success &= WriteSystemParameter(SetPointerSpeed, 0, (IntPtr)(int)speed.Value, PersistAndBroadcastSetting);
            if (linesValue != null && ((pageAtATime.IsChecked == true) != (linesValue == ScrollOneScreen) ||
                (pageAtATime.IsChecked != true && (uint)lines.Value != initialLineSlider)))
            {
                var linesNow = ReadSystemUInt(GetWheelLines);
                var requestedLines = pageAtATime.IsChecked == true ? ScrollOneScreen : (uint)lines.Value;
                if (requestedLines != linesNow) success &= SetSystemUInt(SetWheelLines, requestedLines);
            }
            return success;
        });
        pageAtATime.IsEnabled = linesValue.HasValue;
        var sections = new StackPanel();
        sections.Children.Add(AppletSection("Primary button, pointer speed, and vertical wheel", controls));
        sections.Children.Add(BuildAdvancedWindowsMouse());
        return sections;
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

    void AddApplyButton(Panel controls, Func<bool> apply)
    {
        var button = Capsule("\uE73E", "Apply", () => Notify(apply() ? "Settings applied." : "Windows could not apply every setting."));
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
        controls.Children.Add(Toggle("Show hidden and system items in Fylr", prefs.Hidden, value => prefs.Hidden = value));
        controls.Children.Add(Toggle("Always show the preview pane in Fylr", prefs.Preview, value => { prefs.Preview = value; RefreshSelection(); }));
        return controls;
    }

    FrameworkElement BuildPrintersApplet()
    {
        var action = Capsule("\uE749", "Browse printers in Fylr", () => OpenBrowserWindow(WindowsLocationPrefix + "shell:PrintersFolder"));
        action.HorizontalAlignment = HorizontalAlignment.Left;
        return action;
    }

    FrameworkElement BuildFylrDefaultsApplet()
    {
        var action = Capsule("\uE713", "Open Fylr’s default file manager settings", () => OpenBrowserWindow(Settings));
        action.HorizontalAlignment = HorizontalAlignment.Left;
        return action;
    }

    static uint? ReadSystemUInt(uint action) => ReadSystemParameter(action, 0, out var value, 0) ? value : null;

    static bool SetSystemUInt(uint action, uint value) => WriteSystemParameter(action, value, IntPtr.Zero, PersistAndBroadcastSetting);

    static int MouseButtonsSwapped() => GetMouseSystemMetric(SwapMouseButtons);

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
