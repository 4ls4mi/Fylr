using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    const uint GetPointerSpeed = 0x70, SetPointerSpeed = 0x71, SetPrimaryMouseButton = 0x21;
    const uint GetWheelLines = 0x68, SetWheelLines = 0x69, ScrollOneScreen = uint.MaxValue;

    FrameworkElement BuildMouseButtons()
    {
        const uint setDoubleClickTime = 0x0020;
        const uint getClickLock = 0x101E, setClickLock = 0x101F, getClickLockTime = 0x2008, setClickLockTime = 0x2009;
        var buttons = new StackPanel();
        var saves = new List<Func<bool>>();
        AddMouseCheck(buttons, saves, "Use the right mouse button as primary", GetMouseSystemMetric(SwapMouseButtons) == 0 ? 0u : 1u,
            value => SetSystemUInt(SetPrimaryMouseButton, value ? 1u : 0u));

        var interval = AddMouseNumber(buttons, saves, "Double-click interval (milliseconds)", 100, 5000, GetDoubleClickTime(),
            value => SetSystemUInt(setDoubleClickTime, value));
        var test = ManagementButton("Double-click here to test");
        test.HorizontalAlignment = HorizontalAlignment.Left;
        var testStatus = ManagementStatus();
        const int widthMetric = 36, heightMetric = 37;
        long? previousClick = null;
        var previousPosition = new Point();
        test.PreviewMouseLeftButtonDown += (_, e) =>
        {
            var position = e.GetPosition(test);
            var now = Stopwatch.GetTimestamp();
            var dpi = VisualTreeHelper.GetDpi(test);
            if (previousClick is long start && MatchesMouseDoubleClick(Stopwatch.GetElapsedTime(start, now).TotalMilliseconds,
                interval.Value, (position.X - previousPosition.X) * dpi.DpiScaleX,
                (position.Y - previousPosition.Y) * dpi.DpiScaleY,
                GetMouseSystemMetric(widthMetric), GetMouseSystemMetric(heightMetric)))
            {
                previousClick = null;
                testStatus.Text = "Double-click matched the selected speed.";
            }
            else
            {
                previousClick = now;
                previousPosition = position;
                testStatus.Text = "Click again to test.";
            }
        };
        buttons.Children.Add(test);
        buttons.Children.Add(testStatus);
        var checkClickLock = AddMouseCheck(buttons, saves, "Turn on ClickLock", ReadSystemUInt(getClickLock),
            value => SetPointerBoolean(setClickLock, value));
        var time = AddMouseNumber(buttons, saves, "ClickLock hold time (milliseconds)", 200, 4000, ReadSystemUInt(getClickLockTime),
            value => WriteMouseSettingByReference(setClickLockTime, 0, ref value, PersistAndBroadcastSetting));
        var supportsHoldTime = time.IsEnabled;
        time.IsEnabled = supportsHoldTime && checkClickLock.IsChecked == true;
        checkClickLock.Checked += (_, _) => time.IsEnabled = supportsHoldTime;
        checkClickLock.Unchecked += (_, _) => time.IsEnabled = false;
        AddApplyButton(buttons, () => ApplyMouseChanges(saves), "Apply button settings");
        return AppletSection("Mouse buttons and ClickLock", buttons);
    }

    static bool MatchesMouseDoubleClick(double elapsedMs, double intervalMs, double dx, double dy, int width, int height) =>
        elapsedMs >= 0 && elapsedMs <= intervalMs && Math.Abs(dx) <= Math.Max(width, 1) / 2.0 &&
        Math.Abs(dy) <= Math.Max(height, 1) / 2.0;

    FrameworkElement BuildMousePointerOptions()
    {
        const uint readAcceleration = 0x0003, writeAcceleration = 0x0004, getMouseTrails = 0x005E, setMouseTrails = 0x005D;
        const uint getSonar = 0x101C, setSonar = 0x101D, getVanish = 0x1020, setVanish = 0x1021;
        const uint getSnap = 0x005F, setSnap = 0x0060;
        var pointer = new StackPanel();
        var saves = new List<Func<bool>>();
        AddMouseNumber(pointer, saves, "Pointer speed", 1, 20, ReadSystemUInt(GetPointerSpeed),
            value => WriteSystemParameter(SetPointerSpeed, 0, (IntPtr)(int)value, PersistAndBroadcastSetting));

        var acceleration = new int[3];
        uint? accelEnabled = MouseArraySetting(readAcceleration, 0, acceleration, 0) ? (acceleration[2] == 0 ? 0u : 1u) : null;
        AddMouseCheck(pointer, saves, "Enhance pointer precision", accelEnabled, value =>
        {
            var live = new int[3];
            if (!MouseArraySetting(readAcceleration, 0, live, 0)) return false;
            live[2] = value ? Math.Max(1, acceleration[2]) : 0;
            return MouseArraySetting(writeAcceleration, 0, live, PersistAndBroadcastSetting);
        });
        AddMouseCheck(pointer, saves, "Move the pointer to the default button in Windows dialogs", ReadSystemUInt(getSnap),
            value => SetSystemUInt(setSnap, value ? 1u : 0u));
        var currentTrails = ReadSystemUInt(getMouseTrails);
        var showTrails = new CheckBox
        {
            Content = "Show pointer trails", IsEnabled = currentTrails.HasValue, IsChecked = currentTrails is > 1,
            Margin = new Thickness(0, 0, 0, 6)
        };
        pointer.Children.Add(showTrails);
        var trailLength = AddSystemSlider(pointer, "Pointer trail length", 2, 16, currentTrails is > 1 ? currentTrails : 6u);
        var visible = showTrails.IsChecked == true;
        var length = (uint)trailLength.Value;
        trailLength.IsEnabled = showTrails.IsEnabled && visible;
        showTrails.Checked += (_, _) => trailLength.IsEnabled = showTrails.IsEnabled;
        showTrails.Unchecked += (_, _) => trailLength.IsEnabled = false;
        saves.Add(() =>
        {
            var next = showTrails.IsChecked == true;
            var size = (uint)trailLength.Value;
            if (!showTrails.IsEnabled || next == visible && (!next || size == length)) return true;
            if (!SetSystemUInt(setMouseTrails, next ? size : 0)) return false;
            visible = next;
            length = size;
            return true;
        });
        AddMouseCheck(pointer, saves, "Hide the pointer while typing", ReadSystemUInt(getVanish), value => SetPointerBoolean(setVanish, value));
        AddMouseCheck(pointer, saves, "Find the pointer by pressing Ctrl", ReadSystemUInt(getSonar), value => SetPointerBoolean(setSonar, value));
        AddApplyButton(pointer, () => ApplyMouseChanges(saves), "Apply pointer options");
        return AppletSection("Pointer motion and visibility", pointer);
    }

    FrameworkElement BuildMouseWheel()
    {
        const uint getHorizontalWheel = 0x006C, setHorizontalWheel = 0x006D;
        var wheel = new StackPanel();
        var saves = new List<Func<bool>>();
        var original = ReadSystemUInt(GetWheelLines);
        var fullPage = new CheckBox
        {
            Content = "Scroll one screen at a time", IsEnabled = original.HasValue, IsChecked = original == ScrollOneScreen,
            Margin = new Thickness(0, 0, 0, 8)
        };
        wheel.Children.Add(fullPage);
        var rows = AddSystemSlider(wheel, "Lines to scroll per notch", 0, 100, original == ScrollOneScreen ? 3u : original);
        var page = fullPage.IsChecked == true;
        var lines = (uint)rows.Value;
        rows.IsEnabled = fullPage.IsEnabled && !page;
        fullPage.Checked += (_, _) => rows.IsEnabled = false;
        fullPage.Unchecked += (_, _) => rows.IsEnabled = fullPage.IsEnabled;
        saves.Add(() =>
        {
            var next = fullPage.IsChecked == true;
            var count = (uint)rows.Value;
            if (!fullPage.IsEnabled || next == page && (next || count == lines)) return true;
            if (!SetSystemUInt(SetWheelLines, next ? ScrollOneScreen : count)) return false;
            page = next;
            lines = count;
            return true;
        });
        AddMouseNumber(wheel, saves, "Horizontal scroll characters per notch", 0, 100, ReadSystemUInt(getHorizontalWheel),
            value => SetSystemUInt(setHorizontalWheel, value));
        AddApplyButton(wheel, () => ApplyMouseChanges(saves), "Apply wheel settings");
        return AppletSection("Vertical and horizontal scrolling", wheel);
    }

    static bool ApplyMouseChanges(IEnumerable<Func<bool>> saves)
    {
        var success = true;
        foreach (var update in saves) success &= update();
        return success;
    }

    static Slider AddMouseNumber(Panel owner, List<Func<bool>> saves, string label, uint min, uint max, uint? original, Func<uint, bool> save)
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

    static CheckBox AddMouseCheck(Panel owner, List<Func<bool>> saves, string label, uint? original, Func<bool, bool> save)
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
