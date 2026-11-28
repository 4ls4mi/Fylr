using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    static TextBox PickerField(string name, string text = "")
    {
        var field = new TextBox { Text = text, MinHeight = 36, Padding = Box(10, 7) };
        AutomationProperties.SetName(field, name);
        return field;
    }

    Window PickerWindow(string title, FrameworkElement content, double width, double height, Window? owner,
        bool resizable = true)
    {
        var dialog = new Window
        {
            Title = title, Owner = owner, Width = width, Height = height, Background = Clear,
            Foreground = Ink, FontFamily = FontFamily, Icon = Icon, WindowStyle = WindowStyle.None,
            ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize,
            ShowInTaskbar = owner == null,
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner
        };
        AppTypography.SetBaseSize(dialog, 13);
        var windowChrome = new WindowChrome
        {
            CaptionHeight = 42, ResizeBorderThickness = new Thickness(resizable ? 6 : 0),
            GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false
        };
        WindowChrome.SetWindowChrome(dialog, windowChrome);

        var titleBar = Horizontal();
        titleBar.Height = 42;
        Put(titleBar, FrameButton("\uE8BB", "Close window", () => SystemCommands.CloseWindow(dialog)), Dock.Right);
        if (resizable)
        {
            var maximize = FrameButton("\uE922", "Maximize window", () =>
            {
                if (dialog.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(dialog);
                else SystemCommands.MaximizeWindow(dialog);
            });
            Put(titleBar, maximize, Dock.Right);
            if (owner == null)
                Put(titleBar, FrameButton("\uE921", "Minimize window", () => SystemCommands.MinimizeWindow(dialog)), Dock.Right);
            dialog.StateChanged += (_, _) =>
            {
                var maximized = dialog.WindowState == WindowState.Maximized;
                maximize.Content = Glyph(maximized ? "\uE923" : "\uE922", 15);
                maximize.ToolTip = maximized ? "Restore window" : "Maximize window";
                AutomationProperties.SetName(maximize, (string)maximize.ToolTip);
            };
        }
        Put(titleBar, new Image
        {
            Source = Icon, Width = 17, Height = 17, Margin = new Thickness(14, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        Put(titleBar, Text(title, 13, Ink, FontWeights.SemiBold));
        var header = Pill(titleBar, Clear, 0);
        header.BorderThickness = new Thickness(0, 0, 0, 1);
        header.BorderBrush = Edge;

        var backdrop = new Grid { ClipToBounds = true, IsHitTestVisible = false };
        var foreground = new DockPanel();
        Put(foreground, header, Dock.Top);
        Put(foreground, content);
        var frame = new Grid { UseLayoutRounding = true };
        frame.Children.Add(backdrop);
        frame.Children.Add(foreground);
        dialog.Content = frame;

        var media = BuildAppearanceMedia(prefs.Background, "background", ParseMediaFit(prefs.BackgroundFit), RefreshVideo);
        Border? shade = null;
        if (media != null)
        {
            shade = new Border();
            backdrop.Children.Add(media);
            backdrop.Children.Add(shade);
        }
        if (media is MediaElement video)
        {
            dialog.Activated += (_, _) => RefreshVideo(video);
            dialog.Deactivated += (_, _) => RefreshVideo(video);
            dialog.StateChanged += (_, _) => RefreshVideo(video);
            dialog.Closed += (_, _) => video.Close();
            video.MediaFailed += (_, _) =>
            {
                backdrop.Children.Clear();
                media = null;
                shade = null;
                RefreshBackdrop();
            };
        }

        dialog.SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(dialog) is HwndSource source)
            {
                if (resizable) source.AddHook(Native.FitMaximizedWindow);
                source.AddHook(HandlePickerMaterialChange);
            }
            RefreshBackdrop();
        };
        dialog.Activated += (_, _) => RefreshBackdrop();
        Paint(nativeBackdrop: false);
        return dialog;

        void RefreshVideo(MediaElement video) =>
            UpdatePlayback(video, dialog.IsVisible && dialog.WindowState != WindowState.Minimized &&
                (!prefs.PauseInactiveMedia || dialog.IsActive));

        IntPtr HandlePickerMaterialChange(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (IsBackdropChange(message))
                dialog.Dispatcher.BeginInvoke(() =>
                {
                    if (dialog.IsVisible && dialog.WindowState != WindowState.Minimized) RefreshBackdrop();
                }, DispatcherPriority.Loaded);
            return IntPtr.Zero;
        }

        void RefreshBackdrop() => Paint(ApplyWindowBackdrop(dialog, prefs.Material));

        void Paint(bool nativeBackdrop)
        {
            var blend = !SystemParameters.HighContrast && (nativeBackdrop || media != null);
            backdrop.Background = AppearanceBackgroundFill(nativeBackdrop, media != null);
            if (media != null && shade != null) ApplyAppearanceEffects(media, shade, nativeBackdrop);
            header.Background = SurfaceBrush("#171526", "#2618152B", blend);
            dialog.Resources["FylrPickerCardFill"] = SurfaceBrush("#242139", "#262B2443", blend).Clone();
            ApplyFieldTheme(dialog.Resources, blend);
        }
    }
}
