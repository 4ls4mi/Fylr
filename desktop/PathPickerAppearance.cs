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
        var field = new TextBox
        {
            Text = text, MinHeight = 39, Padding = Box(11, 4),
            VerticalContentAlignment = VerticalAlignment.Center, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden
        };
        AutomationProperties.SetName(field, name);
        return field;
    }

    static Border PickerBand(UIElement content, string background, Thickness border, Thickness padding)
    {
        var band = new Border { Child = content, BorderBrush = Edge, BorderThickness = border, Padding = padding };
        band.SetResourceReference(Border.BackgroundProperty, background);
        return band;
    }

    Button PickerAction(string icon, string name, Action action)
    {
        var button = Capsule(icon, name, action);
        button.Margin = new Thickness(0);
        button.SetResourceReference(BackgroundProperty, "FylrPickerActionFill");
        return button;
    }

    Window PickerWindow(string title, FrameworkElement content, double width, double height, Window? owner,
        bool resizable = true, IntPtr nativeOwner = default)
    {
        if (owner is FylrWindow browser) owner = browser.BrowserOwner;
        // A window that was never shown (the hidden picker host, a tray-only window) cannot own a dialog.
        owner = ShownOwner(owner) ?? ShownOwner(openPicker);
        const double titleHeight = 53;
        var owned = owner != null || nativeOwner != IntPtr.Zero;
        var dialog = new Window
        {
            Title = title, Owner = owner, Width = width, Height = height, Background = Clear,
            Foreground = Ink, FontFamily = FontFamily, Icon = Icon, WindowStyle = WindowStyle.None,
            ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize,
            ShowInTaskbar = !owned,
            WindowStartupLocation = owned ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
        };
        if (nativeOwner != IntPtr.Zero) new WindowInteropHelper(dialog).Owner = nativeOwner;
        AppTypography.SetBaseSize(dialog, 13);
        var windowChrome = new WindowChrome
        {
            CaptionHeight = titleHeight - 1, ResizeBorderThickness = new Thickness(resizable ? 6 : 0),
            GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false
        };
        WindowChrome.SetWindowChrome(dialog, windowChrome);

        var titleBar = Horizontal();
        titleBar.Height = titleHeight - 1;
        var close = FrameButton("\uE8BB", "Close window", () => SystemCommands.CloseWindow(dialog), "#FF6478", "#FFC0CA");
        close.Style = (Style)FindResource("CloseButton");
        close.VerticalAlignment = VerticalAlignment.Top;
        Put(titleBar, close, Dock.Right);
        if (resizable)
        {
            var maximize = FrameButton("\uE922", "Maximize window", () =>
            {
                if (dialog.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(dialog);
                else SystemCommands.MaximizeWindow(dialog);
            }, "#42E6A0", "#C4FFE7");
            maximize.VerticalAlignment = VerticalAlignment.Top;
            Put(titleBar, maximize, Dock.Right);
            if (!owned)
            {
                var minimize = FrameButton("\uE921", "Minimize window", () => SystemCommands.MinimizeWindow(dialog), "#FFC34F", "#FFE6A4");
                minimize.VerticalAlignment = VerticalAlignment.Top;
                Put(titleBar, minimize, Dock.Right);
            }
            dialog.StateChanged += (_, _) =>
            {
                var maximized = dialog.WindowState == WindowState.Maximized;
                if (maximize.Content is TextBlock mark) mark.Text = maximized ? "\uE923" : "\uE922";
                maximize.ToolTip = maximized ? "Restore window" : "Maximize window";
                AutomationProperties.SetName(maximize, (string)maximize.ToolTip);
            };
        }
        Put(titleBar, new Image
        {
            Source = Icon, Width = 34, Height = 34, Margin = new Thickness(16, 0, 11, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        Put(titleBar, Text(title, 17, Ink, FontWeights.SemiBold));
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

        DispatcherOperation? pendingBackdrop = null;
        var media = FollowsWindowsAppearance ? null : BuildAppearanceMedia(prefs.Background, "background", ParseMediaFit(prefs.BackgroundFit), RefreshVideo);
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
            QueueBackdrop();
        };
        dialog.Activated += (_, _) => QueueBackdrop();
        dialog.IsVisibleChanged += (_, _) => QueueBackdrop();
        dialog.StateChanged += (_, _) => QueueBackdrop();
        dialog.Closed += (_, _) => pendingBackdrop?.Abort();
        Paint(nativeBackdrop: false);
        AttachInteractionFeedback(dialog);
        return dialog;

        void RefreshVideo(MediaElement video) =>
            UpdatePlayback(video, dialog.IsVisible && dialog.WindowState != WindowState.Minimized &&
                (!prefs.PauseInactiveMedia || dialog.IsActive));

        IntPtr HandlePickerMaterialChange(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (IsBackdropChange(message)) QueueBackdrop();
            return IntPtr.Zero;
        }

        void QueueBackdrop()
        {
            if (pendingBackdrop?.Status == DispatcherOperationStatus.Pending) return;
            pendingBackdrop = dialog.Dispatcher.InvokeAsync(() =>
            {
                if (dialog.IsVisible && dialog.WindowState != WindowState.Minimized) RefreshBackdrop();
            }, DispatcherPriority.Loaded);
        }

        void RefreshBackdrop() => Paint(ApplyWindowBackdrop(dialog, EffectiveMaterial));

        void Paint(bool nativeBackdrop)
        {
            var blend = !SystemParameters.HighContrast && (nativeBackdrop || media != null);
            backdrop.Background = AppearanceBackgroundFill(nativeBackdrop, media != null);
            if (media != null && shade != null) ApplyAppearanceEffects(media, shade, nativeBackdrop);
            header.Background = SurfaceBrush("#20262D", "#262B343C", blend);
            dialog.Resources["FylrPickerToolFill"] = SurfaceBrush("#20262D", "#222B343C", blend);
            dialog.Resources["FylrPickerFooterFill"] = SurfaceBrush("#1B2027", "#22252D36", blend);
            // Tracked brushes follow accent changes even while this picker remains open.
            dialog.Resources["FylrPickerActionFill"] = ThemeColors.Brush("#252D35");
            dialog.Resources["FylrPickerPrimaryFill"] = ThemeColors.Brush("#29444A");
            ApplyFieldTheme(dialog.Resources, blend);
        }
    }
}
