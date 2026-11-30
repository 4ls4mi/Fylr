using System;
using System.Windows;
using System.Windows.Threading;
namespace Fylr;
sealed record PickerWindowState(double Width, double Height, bool Maximized);
sealed partial class FylrWindow
{
    void RememberPickerWindow(Window dialog, string key)
    {
        if (prefs.PickerWindows.TryGetValue(key, out var saved) && double.IsFinite(saved.Width) && double.IsFinite(saved.Height))
        {
            dialog.Width = Math.Clamp(saved.Width, dialog.MinWidth, Math.Max(dialog.MinWidth, SystemParameters.WorkArea.Width));
            dialog.Height = Math.Clamp(saved.Height, dialog.MinHeight, Math.Max(dialog.MinHeight, SystemParameters.WorkArea.Height));
            if (saved.Maximized) dialog.WindowState = WindowState.Maximized;
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        void Store()
        {
            if (dialog.WindowState == WindowState.Minimized) return;
            var bounds = dialog.WindowState == WindowState.Normal ? new Rect(dialog.Left, dialog.Top, dialog.Width, dialog.Height) : dialog.RestoreBounds;
            if (!double.IsFinite(bounds.Width) || bounds.Width < dialog.MinWidth || bounds.Height < dialog.MinHeight) return;
            prefs.PickerWindows[key] = new(bounds.Width, bounds.Height, dialog.WindowState == WindowState.Maximized);
            Save();
        }
        void Queue() { if (!dialog.IsLoaded) return; timer.Stop(); timer.Start(); }
        timer.Tick += (_, _) => { timer.Stop(); Store(); };
        dialog.SizeChanged += (_, _) => Queue();
        dialog.StateChanged += (_, _) => Queue();
        dialog.Closing += (_, _) => { timer.Stop(); Store(); };
        dialog.Closed += (_, _) => timer.Stop();
    }
}
