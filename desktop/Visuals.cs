using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    readonly List<(Border Panel, string Solid, string Tint)> frameSurfaces = [];
    DispatcherOperation? pendingMaterialRefresh;

    bool IsAcrylic => prefs.Material.StartsWith("Acrylic", StringComparison.Ordinal);
    bool CanBlend => !SystemParameters.HighContrast && (backgroundMedia != null ||
        (prefs.Material != "Solid" && Native.TransparencyEnabled));

    void InitializeMaterial()
    {
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source)
            {
                source.AddHook(Native.FitMaximizedWindow);
                source.AddHook(HandleMaterialChange);
            }
            ApplyMaterial();
            QueueMaterialRefresh();
        };
        Activated += (_, _) => QueueMaterialRefresh();
        IsVisibleChanged += (_, _) => QueueMaterialRefresh();
        StateChanged += (_, _) => QueueMaterialRefresh();
    }

    IntPtr HandleMaterialChange(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int settingsChanged = 0x001A, themeChanged = 0x031A, compositionChanged = 0x031E;
        if (message is settingsChanged or themeChanged or compositionChanged) QueueMaterialRefresh();
        return IntPtr.Zero;
    }

    void QueueMaterialRefresh()
    {
        if (pendingMaterialRefresh?.Status == DispatcherOperationStatus.Pending) return;
        pendingMaterialRefresh = Dispatcher.InvokeAsync(() =>
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            RefreshMaterialSurfaces();
            ApplyMaterial();
        }, DispatcherPriority.Loaded);
    }

    void RefreshMaterialSurfaces()
    {
        ApplySurfaceTheme();
        if (backgroundMedia == null) ApplyBackgroundSurface();
        else ApplyBackgroundOptions();
    }

    Brush SurfaceBrush(string solid, string tint) => ThemeBrush(CanBlend ? tint : solid);

    Border FrameSurface(UIElement child, string solid, string tint, double radius = 0, Thickness? padding = null, Brush? outline = null)
    {
        var panel = Pill(child, SurfaceBrush(solid, tint), radius, padding, outline);
        frameSurfaces.Add((panel, solid, tint));
        return panel;
    }

    void ApplySurfaceTheme()
    {
        foreach (var (panel, solid, tint) in frameSurfaces) panel.Background = SurfaceBrush(solid, tint);
        ApplyFieldTheme(Application.Current.Resources, CanBlend);
    }

    static void ApplyFieldTheme(ResourceDictionary resources, bool blend)
    {
        // WPF can freeze resource dictionary brushes, so keep the shared visual brushes outside the dictionary.
        resources["FylrFieldFill"] = ThemeBrush(blend ? "#3F242039" : "#211E35").Clone();
        resources["FylrFieldEdge"] = ThemeBrush(blend ? "#629186A9" : "#3A344E").Clone();
        resources["FylrScrollTrack"] = ThemeBrush(blend ? "#161F1731" : "#1426203A").Clone();
    }

    ContextMenu AcrylicMenu()
    {
        var menu = new ContextMenu { FontFamily = FontFamily };
        menu.Opened += (_, _) => PaintPopup(menu, () => menu.IsOpen, brush => menu.Background = brush);
        menu.AddHandler(MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((_, args) =>
        {
            if (args.Source is not MenuItem item || item.Template.FindName("PART_Popup", item) is not Popup { Child: Border surface }) return;
            PaintPopup(surface, () => item.IsSubmenuOpen, brush => surface.Background = brush);
        }));
        return menu;
    }

    void PaintPopup(Visual popup, Func<bool> isOpen, Action<Brush> paint)
    {
        paint(PopupSurface(popup));
        if (PresentationSource.FromVisual(popup) == null)
            Dispatcher.InvokeAsync(() =>
            {
                if (isOpen()) paint(PopupSurface(popup));
            }, DispatcherPriority.Loaded);
    }

    Brush PopupSurface(Visual popup)
    {
        if (!IsAcrylic || !Native.TransparencyEnabled || SystemParameters.HighContrast) return ThemeBrush("#241D35");
        if (PresentationSource.FromVisual(popup) is HwndSource source && Native.SetPopupAcrylic(source.Handle, prefs.Material))
            return ThemeBrush(Native.UsesLightBackdrop(prefs.Material) ? "#812B2540" : "#7517112B");
        return ThemeBrush("#EB241D35");
    }
}
