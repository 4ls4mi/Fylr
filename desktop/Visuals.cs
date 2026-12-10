using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    readonly List<(Border Panel, string Solid, string Tint)> frameSurfaces = [];
    DispatcherOperation? pendingMaterialRefresh;
    bool windowBackdropApplied;

    bool IsAcrylic => WindowMaterials.IsGlass(prefs.Material) || prefs.Material.StartsWith("Acrylic", StringComparison.Ordinal) || prefs.Material == "Frosted";
    // Carbon Satin and the glass materials paint dark surfaces of their own. The light design keeps its light surfaces
    // (its text is dark), so those materials do not repaint it.
    bool UsesDarkMaterialSurface => WindowMaterials.IsNew(prefs.Material) && !SystemParameters.HighContrast &&
        !(ModernDesign.Active && ModernDesign.Light);
    static bool DesktopEffectsEnabled => !SystemParameters.HighContrast && Native.TransparencyEnabled;
    bool CanBlend => !SystemParameters.HighContrast && (backgroundMedia != null || windowBackdropApplied);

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
        if (IsBackdropChange(message)) QueueMaterialRefresh();
        return IntPtr.Zero;
    }

    static bool IsBackdropChange(int message)
    {
        const int settingsChanged = 0x001A, themeChanged = 0x031A, compositionChanged = 0x031E;
        return message is settingsChanged or themeChanged or compositionChanged;
    }

    void QueueMaterialRefresh()
    {
        if (pendingMaterialRefresh?.Status == DispatcherOperationStatus.Pending) return;
        pendingMaterialRefresh = Dispatcher.InvokeAsync(() =>
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            RefreshWindowsAppearance();
            ApplyMaterial();
        }, DispatcherPriority.Loaded);
    }

    static bool ApplyWindowBackdrop(Window window, string style)
    {
        if (PresentationSource.FromVisual(window) is not HwndSource { CompositionTarget: { } target } source) return false;
        var material = DesktopEffectsEnabled && style != "Graphite" ? style
            : WindowsAppearance.Active && WindowsAppearance.Light ? "Solid light" : "Solid";
        var chrome = WindowChrome.GetWindowChrome(window);
        if (chrome != null) chrome.GlassFrameThickness = new Thickness(material.StartsWith("Solid", StringComparison.Ordinal) ? 0 : -1);
        var applied = Native.SetBackdrop(source.Handle, material);
        if (!applied && chrome != null) chrome.GlassFrameThickness = new Thickness(0);
        target.BackgroundColor = applied ? Colors.Transparent : WindowsAppearance.Active ? WindowsAppearance.Background : ThemeColors.Tint(Color.FromRgb(25, 23, 42));
        return applied;
    }

    void ApplyMaterial()
    {
        windowBackdropApplied = ApplyWindowBackdrop(this, EffectiveMaterial);
        RefreshMaterialSurfaces();
    }

    string EffectiveMaterial => FollowsWindowsAppearance ? "Mica" : prefs.Material;

    void RefreshMaterialSurfaces()
    {
        if (backgroundMedia != null && !SystemParameters.HighContrast)
            Resources["FylrTextShadow"] = FindResource("FylrWallpaperTextShadow");
        else if (Resources.Contains("FylrTextShadow")) Resources.Remove("FylrTextShadow");
        ApplySurfaceTheme();
        if (backgroundMedia == null) ApplyBackgroundSurface();
        else ApplyBackgroundOptions();
    }

    Brush SurfaceBrush(string solid, string tint) => SurfaceBrush(solid, tint, CanBlend);

    Brush SurfaceBrush(string solid, string tint, bool blend)
    {
        if (FollowsWindowsAppearance) return new SolidColorBrush(WindowsAppearance.Surface);
        Brush body = UsesDarkMaterialSurface ? WindowMaterials.Surface(prefs.Material, blend, true)
            : ModernDesign.Active ? ModernDesign.SurfaceBrush(solid)
            : GraphiteChrome ? GraphiteFrame(solid, tint)
            : ThemeBrush(!blend ? solid : prefs.Material switch
            {
                "Translucent" => WithMaterialAlpha(tint, .68),
                "Glass" => WithMaterialAlpha(tint, .81),
                "Blur" => WithMaterialAlpha(tint, 1.20),
                "Frosted" => WithMaterialAlpha(tint, .86),
                _ => tint
            });
        return SurfaceReflection(body);
    }

    Brush SurfaceReflection(Brush surface, double intensity = 1)
    {
        if (FollowsWindowsAppearance || SystemParameters.HighContrast) return surface;
        if (surface is SolidColorBrush { Color.A: > 0 } solid)
            return WindowMaterials.Reflect(solid.Color, solid.Color, intensity);
        if (surface is LinearGradientBrush { GradientStops.Count: 2 } linear)
            return WindowMaterials.Reflect(linear.GradientStops[0].Color, linear.GradientStops[1].Color, intensity);
        return surface;
    }

    static string WithMaterialAlpha(string value, double scale)
    {
        var color = ThemeColors.Parse(value);
        color.A = (byte)Math.Min(255, Math.Round(color.A * scale));
        return color.ToString();
    }

    SolidColorBrush MaterialTint() => ThemeBrush(prefs.Material switch
    {
        "Translucent" => "#331E142E",
        "Glass" => "#583C3254",
        "Blur" => "#84211932",
        "Mica" => Native.UsesLightBackdrop(prefs.Material) ? "#A0413754" : "#62201B33",
        "Mica light" => "#A8322943",
        "Mica dark" => "#90191229",
        "Mica Alt" => Native.UsesLightBackdrop(prefs.Material) ? "#98504367" : "#63403057",
        "Mica Alt light" => "#A83D3053",
        "Mica Alt dark" => "#953A274A",
        "Acrylic" => Native.UsesLightBackdrop(prefs.Material) ? "#98433755" : "#66221A39",
        "Frosted" => "#A0344C5E",
        "Acrylic light" => "#A8352946",
        "Acrylic dark" => "#9F140F25",
        _ => "#00151328"
    });

    Border FrameSurface(UIElement child, string solid, string tint, double radius = 0, Thickness? padding = null, Brush? outline = null)
    {
        var panel = Pill(child, SurfaceBrush(solid, tint), radius, padding, outline);
        frameSurfaces.Add((panel, solid, tint));
        return panel;
    }

    void ApplySurfaceTheme()
    {
        RefreshInteractionBrushes();
        Resources["HomeDriveFill"] = SurfaceBrush("#28282D", "#5137363E");
        foreach (var (panel, solid, tint) in frameSurfaces)
            panel.SetCurrentValue(Border.BackgroundProperty, SurfaceBrush(solid, tint));
        ApplyFieldTheme(Application.Current.Resources, CanBlend);
    }

    void ApplyFieldTheme(ResourceDictionary resources, bool blend)
    {
        // WPF can freeze resource dictionary brushes, so keep the shared visual brushes outside the dictionary.
        if (FollowsWindowsAppearance) return;
        if (ModernDesign.Active && !SystemParameters.HighContrast)
        {
            resources["FylrFieldFill"] = SurfaceReflection(new SolidColorBrush(ModernDesign.Base), .61);
            resources["FylrFieldEdge"] = new SolidColorBrush(ModernDesign.Edge);
            resources["FylrScrollTrack"] = new SolidColorBrush(ModernDesign.Base);
            return;
        }
        var aurora = prefs.WholeAppPreset == WholeAppPresets.Aurora;
        resources["FylrFieldFill"] = SurfaceReflection(ThemeBrush(aurora ? "#151C25" : blend ? "#3F242039" : "#211E35").Clone(), .61);
        resources["FylrFieldEdge"] = ThemeBrush(aurora ? "#343F4A" : blend ? "#629186A9" : "#3A344E").Clone();
        resources["FylrScrollTrack"] = ThemeBrush(aurora ? "#111720" : blend ? "#161F1731" : "#1426203A").Clone();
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
        if (FollowsWindowsAppearance) return new SolidColorBrush(WindowsAppearance.Surface);
        if (ModernDesign.Active) return SurfaceReflection(new SolidColorBrush(ModernDesign.Surface), .72);
        var baseSurface = prefs.WholeAppPreset == WholeAppPresets.Aurora ? "#1B2430" : "#241D35";
        if (!IsAcrylic || !Native.TransparencyEnabled || SystemParameters.HighContrast) return SurfaceReflection(ThemeBrush(baseSurface), .72);
        if (PresentationSource.FromVisual(popup) is HwndSource source && Native.SetPopupAcrylic(source.Handle, prefs.Material))
            return SurfaceReflection(ThemeBrush(prefs.Material == "Frosted" ? "#75415A6B" : Native.UsesLightBackdrop(prefs.Material) ? "#812B2540" : "#7517112B"), .72);
        return SurfaceReflection(ThemeBrush(prefs.WholeAppPreset == WholeAppPresets.Aurora ? "#EB1B2430" : "#EB241D35"), .72);
    }
}
