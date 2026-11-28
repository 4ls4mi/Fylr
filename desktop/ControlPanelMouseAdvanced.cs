using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    FrameworkElement BuildAdvancedWindowsMouse()
    {
        const uint readAcceleration = 0x0003, writeAcceleration = 0x0004;
        const uint setDoubleClickTime = 0x0020, getMouseTrails = 0x005E, setMouseTrails = 0x005D;
        const uint getClickLock = 0x101E, setClickLock = 0x101F, getClickLockTime = 0x2008, setClickLockTime = 0x2009;
        const uint getSonar = 0x101C, setSonar = 0x101D, getVanish = 0x1020, setVanish = 0x1021;
        const uint getSnap = 0x005F, setSnap = 0x0060, getHorizontalWheel = 0x006C, setHorizontalWheel = 0x006D;

        var buttons = new StackPanel();
        var pointer = new StackPanel();
        var wheel = new StackPanel();
        var saves = new List<Func<bool>>();

        Numeric(buttons, "Double-click interval (milliseconds)", 100, 5000, GetDoubleClickTime(),
            value => SetSystemUInt(setDoubleClickTime, value));
        var checkClickLock = Check(buttons, "ClickLock", ReadSystemUInt(getClickLock),
            value => SetPointerBoolean(setClickLock, value));
        var time = Numeric(buttons, "ClickLock hold time (milliseconds)", 200, 4000, ReadSystemUInt(getClickLockTime),
            value => WriteMouseSettingByReference(setClickLockTime, 0, ref value, PersistAndBroadcastSetting));
        var supportsHoldTime = time.IsEnabled;
        time.IsEnabled = supportsHoldTime && checkClickLock.IsChecked == true;
        checkClickLock.Checked += (_, _) => time.IsEnabled = supportsHoldTime;
        checkClickLock.Unchecked += (_, _) => time.IsEnabled = false;
        var test = ManagementButton("Double-click here to test");
        test.HorizontalAlignment = HorizontalAlignment.Left;
        test.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) Notify("Windows recognized the double-click.");
        };
        buttons.Children.Add(test);

        var acceleration = new int[3];
        uint? accelEnabled = MouseArraySetting(readAcceleration, 0, acceleration, 0) ? (acceleration[2] == 0 ? 0u : 1u) : null;
        Check(pointer, "Pointer acceleration", accelEnabled, value =>
        {
            var live = new int[3];
            if (!MouseArraySetting(readAcceleration, 0, live, 0)) return false;
            live[2] = value ? Math.Max(1, acceleration[2]) : 0;
            return MouseArraySetting(writeAcceleration, 0, live, PersistAndBroadcastSetting);
        });
        Numeric(pointer, "Pointer trails (0 turns trails off)", 0, 16, ReadSystemUInt(getMouseTrails),
            value => SetSystemUInt(setMouseTrails, value == 1 ? 2 : value));
        Check(pointer, "Move the pointer to the default button in Windows dialogs", ReadSystemUInt(getSnap),
            value => SetSystemUInt(setSnap, value ? 1u : 0u));
        Check(pointer, "Find the pointer by pressing Ctrl", ReadSystemUInt(getSonar), value => SetPointerBoolean(setSonar, value));
        Check(pointer, "Hide the pointer while typing", ReadSystemUInt(getVanish), value => SetPointerBoolean(setVanish, value));
        Numeric(wheel, "Horizontal scroll characters per notch", 0, 100, ReadSystemUInt(getHorizontalWheel),
            value => SetSystemUInt(setHorizontalWheel, value));

        var settings = new StackPanel();
        settings.Children.Add(AppletSection("Buttons and ClickLock", buttons));
        settings.Children.Add(AppletSection("Pointer options", pointer));
        settings.Children.Add(AppletSection("Horizontal wheel", wheel));
        AddApplyButton(settings, () =>
        {
            var success = true;
            foreach (var update in saves) success &= update();
            return success;
        });
        if (settings.Children[^1] is Button apply)
        {
            apply.Content = "Apply advanced mouse settings";
            System.Windows.Automation.AutomationProperties.SetName(apply, "Apply advanced mouse settings");
        }
        settings.Children.Add(BuildWindowsCursorAppearance());
        return settings;

        Slider Numeric(StackPanel owner, string label, uint min, uint max, uint? original, Func<uint, bool> save)
        {
            var field = AddSystemSlider(owner, label, min, max, original);
            var applied = (uint)field.Value;
            saves.Add(() =>
            {
                var value = (uint)field.Value;
                if (!field.IsEnabled || value == applied) return true;
                if (!save(value)) return false;
                applied = value;
                return true;
            });
            return field;
        }

        CheckBox Check(StackPanel owner, string label, uint? original, Func<bool, bool> save)
        {
            var applied = original.GetValueOrDefault() != 0;
            var field = new CheckBox { Content = label, IsChecked = applied, IsEnabled = original.HasValue, Margin = new Thickness(0, 0, 0, 8) };
            owner.Children.Add(field);
            saves.Add(() =>
            {
                var value = field.IsChecked == true;
                if (!field.IsEnabled || value == applied) return true;
                if (!save(value)) return false;
                applied = value;
                return true;
            });
            return field;
        }
    }

    static bool SetPointerBoolean(uint action, bool enabled) =>
        WriteSystemParameter(action, 0, enabled ? (IntPtr)1 : IntPtr.Zero, PersistAndBroadcastSetting);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool MouseArraySetting(uint action, uint parameter, [In, Out] int[] output, uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool WriteMouseSettingByReference(uint action, uint parameter, ref uint value, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern uint GetDoubleClickTime();
}
