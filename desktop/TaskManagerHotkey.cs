using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Fylr;

// Task Manager reach from anywhere: the Ctrl+Alt+Esc hotkey shows or hides Fylr's Task Manager, and an optional tray
// meter shows live CPU use (from the engine's own sampler, so it runs while the page is closed).
sealed partial class FylrWindow
{
    const int TaskManagerHotkeyId = 0x46544D; // "FTM"
    const uint ModControl = 0x2, ModAlt = 0x1, ModNoRepeat = 0x4000, VirtualKeyEscape = 0x1B;
    const int HotkeyMessage = 0x0312;
    static bool taskManagerHotkeyOwned;
    static Forms.NotifyIcon? cpuMeter;
    static DispatcherTimer? cpuMeterTimer;
    static IntPtr cpuMeterIcon;

    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    void InitializeTaskManagerReach()
    {
        SourceInitialized += (_, _) =>
        {
            if (!prefs.TaskManagerHotkey || taskManagerHotkeyOwned || PresentationSource.FromVisual(this) is not HwndSource source) return;
            // One Fylr window owns the hotkey; another program that already uses Ctrl+Alt+Esc keeps it.
            if (!RegisterHotKey(source.Handle, TaskManagerHotkeyId, ModControl | ModAlt | ModNoRepeat, VirtualKeyEscape)) return;
            taskManagerHotkeyOwned = true;
            source.AddHook(HandleTaskManagerHotkey);
            Closed += (_, _) =>
            {
                UnregisterHotKey(source.Handle, TaskManagerHotkeyId);
                taskManagerHotkeyOwned = false;
            };
        };
        Loaded += (_, _) => { UpdateCpuMeter(); UpdateTaskbarReadout(); };
    }

    IntPtr HandleTaskManagerHotkey(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != HotkeyMessage || wParam.ToInt32() != TaskManagerHotkeyId) return IntPtr.Zero;
        handled = true;
        ToggleTaskManagerFromHotkey();
        return IntPtr.Zero;
    }

    void ToggleTaskManagerFromHotkey()
    {
        // Showing: open (or bring forward) the Task Manager. Hiding: a focused Task Manager window is minimized.
        foreach (Window window in Application.Current.Windows)
            if (window is FylrWindow fylr && IsTaskManagerLocation(fylr.Location) && fylr.IsVisible)
            {
                if (fylr.IsActive && fylr.WindowState != WindowState.Minimized) { fylr.WindowState = WindowState.Minimized; return; }
                if (fylr.WindowState == WindowState.Minimized) fylr.WindowState = WindowState.Normal;
                fylr.Activate();
                return;
            }
        OpenTaskManager();
    }

    internal void UpdateCpuMeter()
    {
        if (!prefs.TaskManagerTrayCpu)
        {
            cpuMeterTimer?.Stop();
            cpuMeterTimer = null;
            if (cpuMeter != null) { cpuMeter.Visible = false; cpuMeter.Dispose(); cpuMeter = null; }
            return;
        }
        if (cpuMeter != null) return;
        cpuMeter = new Forms.NotifyIcon { Text = "CPU", Visible = true };
        cpuMeter.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowQuickPanel(); };
        cpuMeter.MouseDoubleClick += (_, _) => ToggleTaskManagerFromHotkey();
        cpuMeterTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        cpuMeterTimer.Tick += (_, _) => { var vitals = ReadVitals(); PaintCpuMeter(vitals.Cpu); if (cpuMeter != null) cpuMeter.Text = HoverText(vitals); };
        cpuMeterTimer.Start();
        PaintCpuMeter(ReadVitals().Cpu);
    }

    static void PaintCpuMeter(double cpu)
    {
        if (cpuMeter == null) return;
        var percent = (int)Math.Round(Math.Clamp(cpu, 0, 100));
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var fill = percent >= 90 ? Color.FromArgb(255, 165, 184) : percent >= 60 ? Color.FromArgb(255, 208, 137) : Color.FromArgb(91, 227, 168);
            using var back = new SolidBrush(Color.FromArgb(220, 22, 28, 34));
            graphics.FillRectangle(back, 0, 0, 32, 32);
            using var bar = new SolidBrush(Color.FromArgb(150, fill));
            var height = (int)Math.Round(32 * percent / 100d);
            graphics.FillRectangle(bar, 0, 32 - height, 32, height);
            using var font = new Font("Segoe UI", percent >= 100 ? 11 : 15, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            using var ink = new SolidBrush(Color.White);
            var text = percent.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var size = graphics.MeasureString(text, font);
            graphics.DrawString(text, font, ink, (32 - size.Width) / 2, (32 - size.Height) / 2);
        }
        var handle = bitmap.GetHicon();
        cpuMeter.Icon = System.Drawing.Icon.FromHandle(handle);
        if (cpuMeterIcon != IntPtr.Zero) DestroyIcon(cpuMeterIcon);
        cpuMeterIcon = handle;
    }
}
