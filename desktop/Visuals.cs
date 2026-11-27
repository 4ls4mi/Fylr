using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    readonly List<(Border Panel, string Solid, string Tint)> frameSurfaces = [];

    bool IsAcrylic => prefs.Material.StartsWith("Acrylic", StringComparison.Ordinal);
    bool CanBlend => !SystemParameters.HighContrast && (prefs.Background.Length > 0 ||
        (prefs.Material != "Solid" && Native.TransparencyEnabled));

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
        // WPF can freeze resource dictionary brushes, so keep the shared visual brushes outside the dictionary.
        Application.Current.Resources["FylrFieldFill"] = SurfaceBrush("#211E35", "#3F242039").Clone();
        Application.Current.Resources["FylrFieldEdge"] = SurfaceBrush("#3A344E", "#629186A9").Clone();
        Application.Current.Resources["FylrScrollTrack"] = SurfaceBrush("#1426203A", "#161F1731").Clone();
    }

    ContextMenu AcrylicMenu()
    {
        var menu = new ContextMenu { FontFamily = FontFamily };
        menu.Opened += (_, _) => menu.Background = PopupSurface(menu);
        menu.AddHandler(MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((_, args) =>
        {
            if (args.Source is not MenuItem item || item.Template.FindName("PART_Popup", item) is not Popup { Child: Border surface }) return;
            void Paint()
            {
                if (PresentationSource.FromVisual(surface) != null) surface.Background = PopupSurface(surface);
            }
            Paint();
            if (PresentationSource.FromVisual(surface) == null) Dispatcher.BeginInvoke(Paint, System.Windows.Threading.DispatcherPriority.Loaded);
        }));
        return menu;
    }

    Brush PopupSurface(Visual popup)
    {
        if (!IsAcrylic || !Native.TransparencyEnabled || SystemParameters.HighContrast) return ThemeBrush("#241D35");
        if (PresentationSource.FromVisual(popup) is HwndSource source && Native.SetPopupAcrylic(source.Handle, prefs.Material))
            return ThemeBrush(prefs.Material == "Acrylic light" ? "#812B2540" : "#7517112B");
        return ThemeBrush("#EB241D35");
    }
}
