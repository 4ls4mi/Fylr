using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Fylr;

// The tray meter's quick panel (CPU, memory, network, busiest apps, shortcuts) and the taskbar readout: a slim strip
// placed on the taskbar next to the notification area. Both read the engine's own vitals sampler.
sealed partial class FylrWindow
{
    static Window? quickPanel, taskbarReadout;
    static DispatcherTimer? readoutTimer;

    internal readonly record struct TrayVitals(double Cpu, double Memory, long MemoryUsed, double Down, double Up);

    static TrayVitals ReadVitals()
    {
        using var document = TaskManagerNative.Query(TaskManagerNative.Vitals);
        var root = document.RootElement;
        return new(root.Number("cpu"), root.Number("mem"), root.Long("mu"), root.Number("down"), root.Number("up"));
    }

    static string Bits(double bits) => bits >= 1e6 ? (bits / 1e6).ToString("0.0", CultureInfo.CurrentCulture) + " Mbps" : (bits / 1e3).ToString("0", CultureInfo.CurrentCulture) + " Kbps";

    // The hover card: Windows shows up to 127 characters as the tray icon's tooltip.
    static string HoverText(TrayVitals vitals)
    {
        var text = $"CPU {vitals.Cpu:0}%  ·  Memory {vitals.Memory:0}%\n↓ {Bits(vitals.Down)}  ↑ {Bits(vitals.Up)}";
        return text.Length > 127 ? text[..127] : text;
    }

    void ShowQuickPanel()
    {
        if (quickPanel != null) { var open = quickPanel; quickPanel = null; open.Close(); return; }
        var panel = new StackPanel { Margin = new Thickness(14) };
        var title = Text("Fylr · Task Manager", 13, Ink, FontWeights.SemiBold);
        panel.Children.Add(title);
        var cards = new UniformGrid { Columns = 2, Margin = new Thickness(0, 10, 0, 8) };
        TextBlock Card(string name, Brush tone)
        {
            var value = Text("—", 18, Ink, FontWeights.SemiBold);
            var stack = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
            stack.Children.Add(Text(name, 11, tone));
            stack.Children.Add(value);
            var border = new Border { Child = stack, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 6, 6), BorderThickness = new Thickness(1) };
            border.SetResourceReference(Border.BackgroundProperty, "FylrFieldFill");
            border.SetResourceReference(Border.BorderBrushProperty, "FylrFieldEdge");
            cards.Children.Add(border);
            return value;
        }
        var cpu = Card("CPU", BrushOf("#4FB6FF"));
        var memory = Card("Memory", BrushOf("#B58CFF"));
        var down = Card("Download", BrushOf("#FFB066"));
        var up = Card("Upload", BrushOf("#FFB066"));
        panel.Children.Add(cards);
        panel.Children.Add(Text("Busiest apps", 11, Muted));
        var busiest = new StackPanel { Margin = new Thickness(0, 4, 0, 10) };
        panel.Children.Add(busiest);
        var buttons = new WrapPanel();
        Button Action(string glyph, string label, Action click)
        {
            var button = Capsule(glyph, label, () => { var panel = quickPanel; quickPanel = null; panel?.Close(); click(); });
            button.Margin = new Thickness(0, 0, 6, 6);
            buttons.Children.Add(button);
            return button;
        }
        Action("", "Open Task Manager", () => OpenTaskManagerAnywhere());
        Action("", "Task Manager settings", () => { OpenTaskManagerAnywhere(); });
        Action("", "Hide CPU meter", () => { prefs.TaskManagerTrayCpu = false; Save(); UpdateCpuMeter(); });
        panel.Children.Add(buttons);

        var surface = new Border { Child = panel, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Width = 320 };
        surface.SetResourceReference(Border.BackgroundProperty, "FylrThemeMenuFill");
        surface.SetResourceReference(Border.BorderBrushProperty, "FylrFieldEdge");
        var window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, Content = surface, FontFamily = FontFamily,
            Title = "Fylr quick panel"
        };
        var closing = false;
        window.Closing += (_, _) => closing = true;
        window.Deactivated += (_, _) => { if (!closing) window.Close(); };
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape && !closing) window.Close(); };
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        void Fill()
        {
            var vitals = ReadVitals();
            cpu.Text = $"{vitals.Cpu:0}%";
            memory.Text = $"{vitals.Memory:0}%";
            down.Text = Bits(vitals.Down);
            up.Text = Bits(vitals.Up);
            busiest.Children.Clear();
            foreach (var group in TaskManagerData.ReadProcesses(null, quick: true).Where(item => item.Pid > 4)
                .GroupBy(item => item.GroupKey).Select(group => (Lead: group.First(), Cpu: group.Sum(item => item.Cpu)))
                .OrderByDescending(entry => entry.Cpu).Take(3))
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var value = Text($"{group.Cpu:0.0}%", 12, Muted);
                DockPanel.SetDock(value, Dock.Right);
                row.Children.Add(value);
                var name = group.Lead.Description is { Length: > 0 } description ? description : group.Lead.Name;
                row.Children.Add(Text(name, 12, Ink));
                busiest.Children.Add(row);
            }
        }
        refresh.Tick += (_, _) => Fill();
        window.Closed += (_, _) => { refresh.Stop(); quickPanel = null; };
        Fill();
        refresh.Start();
        // Next to the notification area: just above (or beside) the cursor, kept on the screen.
        var cursor = Forms.Cursor.Position;
        var area = Forms.Screen.FromPoint(cursor).WorkingArea;
        window.Loaded += (_, _) =>
        {
            var scale = VisualTreeHelper.GetDpi(window);
            var width = window.ActualWidth * scale.DpiScaleX;
            var height = window.ActualHeight * scale.DpiScaleY;
            var x = Math.Clamp(cursor.X - width / 2, area.Left + 8, area.Right - width - 8);
            var y = Math.Clamp(cursor.Y - height - 12, area.Top + 8, area.Bottom - height - 8);
            window.Left = x / scale.DpiScaleX;
            window.Top = y / scale.DpiScaleY;
        };
        window.Left = -10000;
        quickPanel = window;
        window.Show();
        window.Activate();
    }

    static void OpenTaskManagerAnywhere()
    {
        foreach (Window window in Application.Current.Windows)
            if (window is FylrWindow fylr)
            {
                fylr.ToggleTaskManagerFromHotkey();
                return;
            }
    }

    // ---- Taskbar readout ----

    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string className, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string className, string? title);
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] static extern bool ReadoutWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr window, int index);
    [DllImport("user32.dll")] static extern int SetWindowLongW(IntPtr window, int index, int value);

    internal void UpdateTaskbarReadout()
    {
        if (!prefs.TaskManagerTaskbarReadout)
        {
            readoutTimer?.Stop();
            readoutTimer = null;
            taskbarReadout?.Close();
            taskbarReadout = null;
            return;
        }
        if (taskbarReadout != null) return;
        var cpu = Text("CPU —", 11, Ink, FontWeights.SemiBold);
        var memory = Text("MEM —", 11, Ink, FontWeights.SemiBold);
        var network = Text("↓ — ↑ —", 10.5, Muted);
        var grid = new Grid { Margin = new Thickness(8, 2, 8, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition());
        cpu.Margin = new Thickness(0, 0, 10, 0);
        grid.Children.Add(cpu);
        Grid.SetColumn(memory, 1); grid.Children.Add(memory);
        Grid.SetRow(network, 1); Grid.SetColumnSpan(network, 2); grid.Children.Add(network);
        var window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight,
            Content = grid, FontFamily = FontFamily, Title = "Fylr taskbar readout", ShowActivated = false,
            ToolTip = "Fylr Task Manager · click to open"
        };
        window.MouseLeftButtonUp += (_, _) => OpenTaskManagerAnywhere();
        window.SourceInitialized += (_, _) =>
        {
            // A tool window that never takes focus, so it does not appear in Alt+Tab or steal clicks from the taskbar.
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            const int exStyle = -20, toolWindow = 0x80, noActivate = 0x08000000;
            SetWindowLongW(handle, exStyle, GetWindowLongW(handle, exStyle) | toolWindow | noActivate);
        };
        void Place()
        {
            var taskbar = FindWindowW("Shell_TrayWnd", null);
            var tray = taskbar == IntPtr.Zero ? IntPtr.Zero : FindWindowExW(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            if (taskbar == IntPtr.Zero || !ReadoutWindowRect(taskbar, out var bar)) { window.Visibility = Visibility.Hidden; return; }
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            var scale = VisualTreeHelper.GetDpi(window);
            var width = (int)Math.Ceiling(window.ActualWidth * scale.DpiScaleX);
            var height = (int)Math.Ceiling(window.ActualHeight * scale.DpiScaleY);
            var right = tray != IntPtr.Zero && ReadoutWindowRect(tray, out var notify) ? notify.Left : bar.Right - 200;
            var horizontal = bar.Right - bar.Left > bar.Bottom - bar.Top;
            var x = horizontal ? right - width - 8 : bar.Left + (bar.Right - bar.Left - width) / 2;
            var y = horizontal ? bar.Top + (bar.Bottom - bar.Top - height) / 2 : (tray != IntPtr.Zero && ReadoutWindowRect(tray, out var vertical) ? vertical.Top : bar.Bottom - 200) - height - 8;
            const uint noActivate = 0x10, showWindow = 0x40;
            SetWindowPos(handle, new IntPtr(-1), x, y, width, height, noActivate | showWindow);
        }
        readoutTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        readoutTimer.Tick += (_, _) =>
        {
            var vitals = ReadVitals();
            cpu.Text = $"CPU {vitals.Cpu:0}%";
            memory.Text = $"MEM {vitals.Memory:0}%";
            network.Text = $"↓ {Bits(vitals.Down)}  ↑ {Bits(vitals.Up)}";
            Place();
        };
        window.Loaded += (_, _) => Place();
        taskbarReadout = window;
        window.Show();
        readoutTimer.Start();
    }
}
