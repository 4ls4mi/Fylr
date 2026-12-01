using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;

namespace Fylr;

sealed partial class FylrWindow
{
    FrameworkElement? BuildAdditionalControlPanelApplet(string canonical) => canonical.ToUpperInvariant() switch
    {
        "MICROSOFT.EASEOFACCESSCENTER" => Compose(BuildWindowsAccessibilityApplet(), BuildEaseOfAccessOptionsSection()),
        "MICROSOFT.PERSONALIZATION" => Compose(BuildDesktopPersonalizationApplet(), BuildPersonalizationOptionsSection(), BuildDesktopIconsSection()),
        "MICROSOFT.TASKBAR" or "MICROSOFT.TASKBARANDNAVIGATION" => Compose(BuildWindowsTaskbarApplet(), BuildTaskbarOptionsSection()),
        "MICROSOFT.TEXTTOSPEECH" => BuildWindowsSpeechApplet(),
        "MICROSOFT.INDEXINGOPTIONS" => Compose(BuildWindowsIndexingApplet(), BuildIndexedLocationsSection()),
        "MICROSOFT.PENANDTOUCH" or "MICROSOFT.TABLETPCSETTINGS" => BuildPenAndTouchApplet(),
        _ => BuildWindowsToolApplet(canonical)
    };

    const uint GetKeyboardCues = 0x100A, SetKeyboardCues = 0x100B;
    const uint GetClientAnimations = 0x1042, SetClientAnimations = 0x1043;
    const uint GetStickyKeys = 0x003A, SetStickyKeys = 0x003B, GetToggleKeys = 0x0034, SetToggleKeys = 0x0035;
    const uint AccessibilityKeyEnabled = 1, AccessibilityKeyAvailable = 2;

    FrameworkElement BuildWindowsAccessibilityApplet()
    {
        var body = new StackPanel();
        var options = new (CheckBox Control, Func<bool?> Read, Func<bool, bool> Write, bool? Original)[]
        {
            AccessibilityOption("Underline keyboard access keys", () => ReadSystemUInt(GetKeyboardCues) is uint value ? value != 0 : null,
                enabled => WriteSystemParameter(SetKeyboardCues, 0, new IntPtr(enabled ? 1 : 0), PersistAndBroadcastSetting)),
            AccessibilityOption("Show animations in apps that use the Windows setting", () => ReadSystemUInt(GetClientAnimations) is uint value ? value != 0 : null,
                enabled => WriteSystemParameter(SetClientAnimations, 0, new IntPtr(enabled ? 1 : 0), PersistAndBroadcastSetting)),
            AccessibilityOption("Sticky Keys", () => ReadAccessibilityKeys(GetStickyKeys),
                enabled => WriteAccessibilityKeys(GetStickyKeys, SetStickyKeys, enabled)),
            AccessibilityOption("Toggle Keys sounds", () => ReadAccessibilityKeys(GetToggleKeys),
                enabled => WriteAccessibilityKeys(GetToggleKeys, SetToggleKeys, enabled))
        };

        var buttons = new WrapPanel();
        var apply = Capsule("\uE73E", "Apply accessibility settings", () => { });
        apply.IsEnabled = false;
        apply.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(apply);
        buttons.Children.Add(Capsule("\uE72C", "Refresh", Refresh));
        apply.Click += (_, _) => Apply();
        foreach (var option in options)
        {
            body.Children.Add(option.Control);
            option.Control.Checked += (_, _) => UpdateApply();
            option.Control.Unchecked += (_, _) => UpdateApply();
        }
        body.Children.Add(buttons);
        Refresh();
        return AppletSection("Windows accessibility", body);

        void Refresh()
        {
            for (var i = 0; i < options.Length; i++)
            {
                var value = options[i].Read();
                options[i].Original = value;
                options[i].Control.IsChecked = value == true;
                options[i].Control.IsEnabled = value.HasValue;
            }
            UpdateApply();
        }

        void UpdateApply() => apply.IsEnabled = options.Any(option => option.Original is bool original && option.Control.IsChecked != original);

        void Apply()
        {
            var failed = new List<string>();
            foreach (var option in options)
            {
                var desired = option.Control.IsChecked == true;
                if (option.Original is bool original && desired != original && !option.Write(desired))
                    failed.Add((string)option.Control.Content);
            }
            Refresh();
            Notify(failed.Count == 0 ? "Windows accessibility settings saved." : "Windows could not change " + string.Join(", ", failed) + ".");
        }
    }

    static (CheckBox Control, Func<bool?> Read, Func<bool, bool> Write, bool? Original) AccessibilityOption(
        string label, Func<bool?> read, Func<bool, bool> write) =>
        (new CheckBox { Content = label, Margin = new Thickness(0, 0, 0, 9) }, read, write, null);

    static bool? ReadAccessibilityKeys(uint action)
    {
        var keys = new AccessibilityKeyFlags { Size = (uint)Marshal.SizeOf<AccessibilityKeyFlags>() };
        return SystemAccessibilityKeyFlags(action, keys.Size, ref keys, 0) && (keys.Flags & AccessibilityKeyAvailable) != 0
            ? (keys.Flags & AccessibilityKeyEnabled) != 0 : null;
    }

    static bool WriteAccessibilityKeys(uint readAction, uint writeAction, bool enabled)
    {
        var keys = new AccessibilityKeyFlags { Size = (uint)Marshal.SizeOf<AccessibilityKeyFlags>() };
        if (!SystemAccessibilityKeyFlags(readAction, keys.Size, ref keys, 0) || (keys.Flags & AccessibilityKeyAvailable) == 0) return false;
        // Preserve the shortcut, sounds, and all other choices in the Windows dialog.
        keys.Flags = enabled ? keys.Flags | AccessibilityKeyEnabled : keys.Flags & ~AccessibilityKeyEnabled;
        return SystemAccessibilityKeyFlags(writeAction, keys.Size, ref keys, PersistAndBroadcastSetting);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AccessibilityKeyFlags { public uint Size; public uint Flags; }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SystemAccessibilityKeyFlags(uint action, uint size, ref AccessibilityKeyFlags value, uint flags);

    const uint GetContactFeedback = 0x2018, SetContactFeedback = 0x2019, GetPenFeedback = 0x201E, SetPenFeedback = 0x201F;
    const int DigitizerMetric = 94, MaximumTouchesMetric = 95, TouchDigitizerMask = 3, PenDigitizerMask = 12;
    static readonly (uint Flag, string Label)[] PenFeedbackOptions = [(1, "Pen taps"), (2, "Pen double taps"), (0x20, "Pen cursor")];
    enum ContactFeedback { Off, On, Presentation }

    FrameworkElement BuildPenAndTouchApplet()
    {
        var body = new StackPanel();
        var hardware = new ContentControl();
        body.Children.Add(hardware);
        body.Children.Add(Text("Touch feedback", 14, Ink, FontWeights.SemiBold));
        var contact = new ComboBox
        {
            ItemsSource = Enum.GetValues<ContactFeedback>(), MinWidth = 150,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 10)
        };
        AutomationProperties.SetName(contact, "Touch contact feedback");
        body.Children.Add(contact);
        body.Children.Add(Text("Pen feedback", 14, Ink, FontWeights.SemiBold));
        var pen = PenFeedbackOptions.Select(option => (option.Flag, Control: new CheckBox
        {
            Content = option.Label, Margin = new Thickness(0, 5, 0, 3)
        })).ToArray();
        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var apply = Capsule("\uE73E", "Apply pen and touch settings", () => { });
        apply.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(apply);
        uint? originalContact = null, originalPen = null;
        buttons.Children.Add(Capsule("\uE72C", "Refresh", Refresh));
        apply.Click += (_, _) => Apply();
        contact.SelectionChanged += (_, _) => UpdateApply();
        foreach (var item in pen)
        {
            item.Control.Checked += (_, _) => UpdateApply();
            item.Control.Unchecked += (_, _) => UpdateApply();
            body.Children.Add(item.Control);
        }
        body.Children.Add(buttons);
        Refresh();
        return AppletSection("Windows pen and touch feedback", body);

        void Refresh()
        {
            var hardwareFlags = GetMouseSystemMetric(DigitizerMetric);
            var maximumTouches = GetMouseSystemMetric(MaximumTouchesMetric);
            hardware.Content = AppletFacts(
                ("Touch digitizer", (hardwareFlags & TouchDigitizerMask) != 0 ? "Detected" : "No device detected"),
                ("Pen digitizer", (hardwareFlags & PenDigitizerMask) != 0 ? "Detected" : "No device detected"),
                ("Simultaneous touch points", maximumTouches > 0 ? maximumTouches.ToString() : "None reported"));
            originalContact = ReadSystemUInt(GetContactFeedback);
            contact.IsEnabled = originalContact is uint feedback && Enum.IsDefined((ContactFeedback)feedback);
            contact.SelectedItem = contact.IsEnabled ? (ContactFeedback)originalContact!.Value : null;
            originalPen = ReadSystemUInt(GetPenFeedback);
            foreach (var item in pen)
            {
                item.Control.IsEnabled = originalPen.HasValue;
                item.Control.IsChecked = (originalPen.GetValueOrDefault() & item.Flag) != 0;
            }
            UpdateApply();
        }

        bool PenChoiceChanged(uint mask, CheckBox box) => originalPen != null && box.IsChecked != ((originalPen.Value & mask) != 0);
        bool ContactChoiceChanged() => contact.SelectedItem is ContactFeedback choice && (uint)choice != originalContact;
        void UpdateApply() => apply.IsEnabled = ContactChoiceChanged() || pen.Any(item => PenChoiceChanged(item.Flag, item.Control));

        void Apply()
        {
            var saved = true;
            if (ContactChoiceChanged() && contact.SelectedItem is ContactFeedback choice)
            {
                var value = (uint)choice;
                saved = WriteAdditionalSystemValue(SetContactFeedback, 0, ref value, PersistAndBroadcastSetting);
            }
            if (pen.Any(item => PenChoiceChanged(item.Flag, item.Control)))
            {
                if (ReadSystemUInt(GetPenFeedback) is uint penFlags)
                {
                    foreach (var item in pen.Where(item => PenChoiceChanged(item.Flag, item.Control)))
                        penFlags = item.Control.IsChecked == true ? penFlags | item.Flag : penFlags & ~item.Flag;
                    saved &= WriteAdditionalSystemValue(SetPenFeedback, 0, ref penFlags, PersistAndBroadcastSetting);
                }
                else saved = false;
            }
            Refresh();
            Notify(saved ? "Windows pen and touch settings saved." : "Windows could not apply every pen and touch setting.");
        }
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool WriteAdditionalSystemValue(uint action, uint input, ref uint value, uint flags);

    FrameworkElement BuildDesktopPersonalizationApplet()
    {
        var body = new StackPanel();
        var current = Text("", 13, Muted);
        current.TextTrimming = TextTrimming.CharacterEllipsis;
        current.Margin = new Thickness(0, 0, 0, 10);
        body.Children.Add(current);
        body.Children.Add(Text("Picture fit", 13, Ink));
        var position = new ComboBox
        {
            ItemsSource = Enum.GetValues<WallpaperPosition>(), MaxWidth = 250, MinWidth = 150,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 10)
        };
        AutomationProperties.SetName(position, "Desktop wallpaper fit");
        body.Children.Add(position);
        DesktopWallpaperState? baseline = null;
        string? selectedPicture = null;
        var buttons = new WrapPanel();
        var browse = Capsule("\uEB9F", "Choose picture", () => { });
        var apply = Capsule("\uE73E", "Apply wallpaper", () => { });
        var refresh = Capsule("\uE72C", "Refresh", Refresh);
        browse.Click += (_, _) => ChoosePicture();
        apply.Click += (_, _) => Apply();
        browse.Margin = apply.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(browse);
        buttons.Children.Add(apply);
        buttons.Children.Add(refresh);
        body.Children.Add(buttons);
        position.SelectionChanged += (_, _) => UpdateApply();
        Refresh();
        return AppletSection("Windows desktop wallpaper", body);

        void Refresh()
        {
            selectedPicture = null;
            baseline = ReadDesktopWallpaper();
            var label = baseline == null ? "Windows did not provide the desktop wallpaper settings." :
                baseline.Slideshow ? "Current background is a slideshow." :
                baseline.Image is { Length: > 0 } picture ? "Current picture · " + Path.GetFileName(picture) :
                baseline.Enabled ? "Windows reports independent monitor backgrounds." : "Desktop pictures are disabled.";
            current.Text = label;
            current.ToolTip = baseline?.Image;
            position.SelectedItem = baseline?.Position;
            position.IsEnabled = browse.IsEnabled = baseline != null;
            UpdateApply();
        }

        void ChoosePicture()
        {
            var start = baseline?.Image == null ? null : Path.GetDirectoryName(baseline.Image);
            var picture = ChoosePath("Choose a desktop wallpaper", start,
                ("Desktop images", [".bmp", ".jpg", ".jpeg", ".png", ".gif", ".tif", ".tiff"]));
            if (picture == null) return;
            selectedPicture = picture;
            current.Text = "Selected picture · " + Path.GetFileName(picture);
            current.ToolTip = picture;
            UpdateApply();
        }

        void UpdateApply() => apply.IsEnabled = baseline != null && position.SelectedItem is WallpaperPosition selected &&
            (selectedPicture != null || selected != baseline.Position);

        void Apply()
        {
            if (position.SelectedItem is not WallpaperPosition choice || baseline == null) return;
            if (selectedPicture != null && !File.Exists(selectedPicture))
            {
                Notify("The selected desktop picture is unavailable.");
                return;
            }
            var newPosition = choice != baseline.Position ? choice : (WallpaperPosition?)null;
            bool saved;
            try
            {
                var wallpaper = (DesktopWallpaperInterop)new DesktopWallpaperComClass();
                try
                {
                    if (selectedPicture != null)
                    {
                        wallpaper.SetWallpaper(null, selectedPicture);
                        if (!baseline.Enabled) wallpaper.Enable(true);
                    }
                    if (newPosition != null) wallpaper.SetPosition(newPosition.Value);
                    saved = true;
                }
                finally { Release(wallpaper); }
            }
            catch (Exception error) when (error is COMException or InvalidCastException or UnauthorizedAccessException) { saved = false; }
            Refresh();
            Notify(saved ? "Windows desktop wallpaper saved." : "Windows could not apply every wallpaper setting.");
        }
    }

    enum WallpaperPosition { Center, Tile, Stretch, Fit, Fill, Span }

    sealed record DesktopWallpaperState(WallpaperPosition Position, string? Image, bool Slideshow, bool Enabled);

    static DesktopWallpaperState? ReadDesktopWallpaper()
    {
        try
        {
            var wallpaper = (DesktopWallpaperInterop)new DesktopWallpaperComClass();
            try
            {
                wallpaper.GetPosition(out var position);
                wallpaper.GetStatus(out var state);
                wallpaper.GetWallpaper(null, out var image);
                return new(position, image, (state & 2) != 0, (state & 1) != 0);
            }
            finally { Release(wallpaper); }
        }
        catch (Exception error) when (error is COMException or InvalidCastException or UnauthorizedAccessException) { return null; }
    }

    [ComImport, Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")]
    class DesktopWallpaperComClass;

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface DesktopWallpaperInterop
    {
        // Keep the Windows SDK method order for the native COM vtable.
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] string picture);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] out string picture);
        void GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string monitor);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRect([MarshalAs(UnmanagedType.LPWStr)] string monitor, out TaskbarRectangle rectangle);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(WallpaperPosition position);
        void GetPosition(out WallpaperPosition position);
        void SetSlideshow(IntPtr items);
        void GetSlideshow(out IntPtr items);
        void SetSlideshowOptions(uint options, uint duration);
        void GetSlideshowOptions(out uint options, out uint duration);
        void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string? monitor, uint direction);
        void GetStatus(out uint state);
        void Enable([MarshalAs(UnmanagedType.Bool)] bool enabled);
    }

    const uint TaskbarGetState = 4, TaskbarGetPosition = 5, TaskbarSetState = 10, TaskbarAutoHide = 1;

    FrameworkElement BuildWindowsTaskbarApplet()
    {
        var body = new StackPanel();
        var autoHide = new CheckBox { Content = "Automatically hide the Windows taskbar", IsEnabled = false, Margin = new Thickness(0, 0, 0, 9) };
        var unavailable = Text("Windows did not expose taskbar settings in this session.", 13, Muted);
        unavailable.TextWrapping = TextWrapping.Wrap;
        unavailable.Visibility = Visibility.Collapsed;
        body.Children.Add(autoHide);
        body.Children.Add(unavailable);
        var buttons = new WrapPanel();
        var apply = Capsule("\uE73E", "Apply taskbar setting", () => { });
        apply.Margin = new Thickness(0, 0, 8, 0);
        apply.IsEnabled = false;
        buttons.Children.Add(apply);
        uint? baseline = null;
        buttons.Children.Add(Capsule("\uE72C", "Refresh", Refresh));
        body.Children.Add(buttons);
        apply.Click += (_, _) => Apply();
        autoHide.Checked += (_, _) => UpdateApply();
        autoHide.Unchecked += (_, _) => UpdateApply();
        body.Loaded += (_, _) => Refresh();
        return AppletSection("Windows taskbar", body);

        void Refresh()
        {
            baseline = ReadTaskbarState();
            autoHide.IsChecked = (baseline.GetValueOrDefault() & TaskbarAutoHide) != 0;
            autoHide.IsEnabled = baseline.HasValue;
            unavailable.Visibility = baseline.HasValue ? Visibility.Collapsed : Visibility.Visible;
            UpdateApply();
        }

        void UpdateApply() => apply.IsEnabled = baseline is uint state && autoHide.IsChecked != ((state & TaskbarAutoHide) != 0);

        void Apply()
        {
            if (ReadTaskbarState() is not uint state) return;
            var expected = autoHide.IsChecked == true;
            var desired = expected ? state | TaskbarAutoHide : state & ~TaskbarAutoHide;
            var data = TaskbarDataForThisWindow();
            data.State = (IntPtr)desired;
            _ = SHAppBarMessage(TaskbarSetState, ref data);
            Refresh();
            Notify(baseline is uint actual && ((actual & TaskbarAutoHide) != 0) == expected
                ? "Windows taskbar setting saved." : "Windows did not confirm the taskbar change.");
        }
    }

    TaskbarAppBarData TaskbarDataForThisWindow() => new()
    {
        Size = (uint)Marshal.SizeOf<TaskbarAppBarData>(),
        Window = new WindowInteropHelper(BrowserOwner).Handle
    };

    uint? ReadTaskbarState()
    {
        var data = TaskbarDataForThisWindow();
        if (data.Window == IntPtr.Zero || SHAppBarMessage(TaskbarGetPosition, ref data) == 0) return null;
        data = TaskbarDataForThisWindow();
        return (uint)SHAppBarMessage(TaskbarGetState, ref data);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TaskbarAppBarData
    {
        public uint Size;
        public IntPtr Window;
        public uint Callback;
        public uint Edge;
        public TaskbarRectangle Rectangle;
        public IntPtr State;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TaskbarRectangle { public int Left, Top, Right, Bottom; }

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern UIntPtr SHAppBarMessage(uint message, ref TaskbarAppBarData data);
}
