using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Fylr;

static class ThemeColors
{
    public const string DefaultAccent = "#C6AAFF";
    public const string NeutralAccent = "#B3B3B3";
    static readonly Color DefaultColor = Parse(DefaultAccent);
    static readonly Dictionary<(string Baseline, string? Vivid, bool IsText), (Color Original, Color? Vivid, ThemeColorSource Source, SolidColorBrush Brush)> BrushesByColor = new();
    static Color accent = DefaultColor;
    internal static bool Vivid { get; set; } = true;
    internal static string FileStyle { get; set; } = TileStyles.MintGlass;
    internal static Color? CustomText { get; set; }
    internal static bool CustomTextIsTint { get; set; }

    static Color TintText(Color original, Color tint)
    {
        const double strength = .34;
        return Color.FromArgb(original.A,
            (byte)Math.Round(original.R * (1 - strength) + tint.R * strength),
            (byte)Math.Round(original.G * (1 - strength) + tint.G * strength),
            (byte)Math.Round(original.B * (1 - strength) + tint.B * strength));
    }

    static readonly Dictionary<string, Color> VividHighlightColors = new()
    {
        ["FylrThemeWindowFocus"] = Parse("#E9C2FF"),
        ["FylrThemeButtonHover"] = Parse("#583C87"),
        ["FylrThemeButtonHoverEdge"] = Parse("#BA8BFA"),
        ["FylrThemeButtonPressed"] = Parse("#703DA2"),
        ["FylrThemeButtonTextHighlight"] = Parse("#FFF1FB"),
        ["FylrThemeFieldSelection"] = Parse("#7650AB"),
        ["FylrThemeToggleEnabled"] = Parse("#7C4CAF"),
        ["FylrThemeToggleEnabledEdge"] = Parse("#BF8BF5"),
    };

    sealed class ThemeColorSource : DependencyObject
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            "Value", typeof(Color), typeof(ThemeColorSource));

        public Color Value { set => SetValue(ValueProperty, value); }
    }

    public static string Normalize(string? value) => NormalizeHex(value) ?? NeutralAccent;

    internal static string? NormalizeHex(string? value) =>
        value is { Length: 7 } && value[0] == '#' &&
        uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            ? "#" + rgb.ToString("X6", CultureInfo.InvariantCulture) : null;

    public static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value);

    public static SolidColorBrush Brush(string value) => IconBrush(value, null);

    internal static SolidColorBrush IconBrush(string baseline, string? vivid) => TrackedBrush(baseline, vivid, false);

    internal static SolidColorBrush TextBrush(string baseline, string? vivid = null) => TrackedBrush(baseline, vivid, true);

    static SolidColorBrush TrackedBrush(string baseline, string? vivid, bool isText)
    {
        var key = (baseline, vivid, isText);
        if (BrushesByColor.TryGetValue(key, out var entry)) return entry.Brush;
        var original = Parse(baseline);
        Color? vibrant = vivid == null ? null : Parse(vivid);
        var source = new ThemeColorSource { Value = BrushColor(original, vibrant, isText) };
        var brush = new SolidColorBrush();
        // A live color binding keeps shared brushes mutable when WPF seals a Style that uses them.
        BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty,
            new Binding { Source = source, Path = new PropertyPath(ThemeColorSource.ValueProperty), Mode = BindingMode.OneWay });
        BrushesByColor.Add(key, (original, vibrant, source, brush));
        return brush;
    }

    static Color BrushColor(Color original, Color? vivid, bool isText)
    {
        if (WindowsAppearance.Active) return WindowsAppearance.Map(original, isText);
        if (SystemParameters.HighContrast) return original;
        if (ModernDesign.Active) return ModernDesign.Map(original, isText);
        if (isText && CustomText is Color custom) return CustomTextIsTint ? TintText(original, custom) : custom;
        return Vivid && vivid is Color color ? color : Tint(original);
    }

    public static void Apply(string value, ResourceDictionary resources)
    {
        accent = Parse(Normalize(value));
        foreach (var (key, (original, vivid, source, _)) in BrushesByColor) source.Value = BrushColor(original, vivid, key.IsText);
        foreach (var defaults in resources.MergedDictionaries)
        {
            foreach (var key in defaults.Keys.OfType<string>().Where(key => key.StartsWith("FylrTheme", StringComparison.Ordinal)))
            {
                if (defaults[key] is SolidColorBrush brush)
                {
                    Color? vivid = VividHighlightColors.TryGetValue(key, out var highlight) ? highlight : null;
                    var isText = key is "FylrThemeText" or "FylrThemeButtonTextHighlight" or "FylrThemeMenuShortcut";
                    resources[key] = new SolidColorBrush(BrushColor(brush.Color, vivid, isText));
                }
                else if (defaults[key] is Color color) resources[key] = Tint(color);
            }
        }
    }

    public static Color Tint(Color original)
    {
        if (accent == DefaultColor || SystemParameters.HighContrast) return original;

        var min = Math.Min(accent.ScR, Math.Min(accent.ScG, accent.ScB));
        var max = Math.Max(accent.ScR, Math.Max(accent.ScG, accent.ScB));
        var chroma = max - min;
        var brightness = Luminance(original.ScR, original.ScG, original.ScB);
        if (chroma <= 0) return Color.FromScRgb(original.ScA, brightness, brightness, brightness);

        var red = (accent.ScR - min) / chroma;
        var green = (accent.ScG - min) / chroma;
        var blue = (accent.ScB - min) / chroma;
        var tintBrightness = Luminance(red, green, blue);
        var sourceChroma = Math.Max(original.ScR, Math.Max(original.ScG, original.ScB)) -
            Math.Min(original.ScR, Math.Min(original.ScG, original.ScB));
        var strength = Math.Min(sourceChroma * (chroma / max), Math.Min(brightness / tintBrightness, (1 - brightness) / (1 - tintBrightness)));

        // Keep the original luminance and alpha so a new hue does not lower the text contrast.
        return Color.FromScRgb(original.ScA, brightness + strength * (red - tintBrightness),
            brightness + strength * (green - tintBrightness), brightness + strength * (blue - tintBrightness));
    }

    static float Luminance(float red, float green, float blue) => .2126f * red + .7152f * green + .0722f * blue;

    public static uint TintAbgr(uint value)
    {
        var tint = Tint(Color.FromArgb((byte)(value >> 24), (byte)value, (byte)(value >> 8), (byte)(value >> 16)));
        return (uint)tint.A << 24 | (uint)tint.B << 16 | (uint)tint.G << 8 | tint.R;
    }
}

sealed partial class FylrWindow
{
    static readonly (string Name, string Hex)[] AccentPresets =
    [
        ("Lavender", ThemeColors.DefaultAccent), ("Aurora Mint", "#70D1C1"), ("Blue", "#8BAEFF"),
        ("Rose", "#F497BD"), ("Gold", "#F5BC74"), ("Neutral", ThemeColors.NeutralAccent)
    ];

    static SolidColorBrush ThemeBrush(string value) => ThemeColors.Brush(value);

    // The fill of the chosen option in a row of choices. On the light design the usual violet was remapped to the
    // accent, the same colour as the option's own label, which hid the label.
    static Brush ActiveChoiceFill => ModernDesign.Active && ModernDesign.Light ? new SolidColorBrush(ModernDesign.Selection) : ThemeBrush("#41305F");

    static Brush DriveAccent(int index)
    {
        var accentIndex = index % Accents.Length;
        return accentIndex == 0 ? ThemeBrush(Accents[0]) : BrushOf(Accents[accentIndex]);
    }

    partial void FillThemeColors(StackPanel appearance)
    {
        var controls = new StackPanel();
        var swatches = new WrapPanel();
        var current = Text("", 12, Muted);
        current.Margin = new Thickness(0, 0, 0, 9);
        controls.Children.Add(current);
        controls.Children.Add(swatches);
        var buttons = new List<(string Hex, Button Button)>();

        void ShowSelection()
        {
            var hex = ThemeColors.Normalize(prefs.AccentColor);
            var name = AccentPresets.FirstOrDefault(preset => preset.Hex == hex).Name ?? "Custom";
            current.Text = $"{name} · {hex}";
            foreach (var (itemColor, button) in buttons)
            {
                button.Background = itemColor == hex ? ActiveChoiceFill : CardSurface;
                button.BorderBrush = itemColor == hex ? Violet : Edge;
            }
        }

        foreach (var (name, hex) in AccentPresets)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var sample = new Border
            {
                Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = BrushOf(hex),
                BorderBrush = Ink, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 7, 0)
            };
            row.Children.Add(sample);
            row.Children.Add(Text(name, 12));
            var button = ButtonFor(row, () => { SetAccentColor(hex); ShowSelection(); });
            AutomationProperties.SetName(button, name + " accent color");
            button.Margin = new Thickness(0, 0, 7, 7);
            buttons.Add((hex, button));
            swatches.Children.Add(button);
        }

        var custom = Capsule("\uE790", "Choose custom color", () =>
        {
            var color = ThemeColors.Parse(ThemeColors.Normalize(prefs.AccentColor));
            if (PickColor("Accent color", color) is not Color chosen) return;
            SetAccentColor(ColorHex(chosen));
            ShowSelection();
        });
        custom.Margin = new Thickness(0, 0, 7, 7);
        swatches.Children.Add(custom);
        ShowSelection();
        appearance.Children.Add(SettingCard("Accent color", "Tint the app’s surfaces, highlights, and menus.", controls));
    }

    void InitializeThemeColors()
    {
        RefreshAccentPalette();
        SystemParameters.StaticPropertyChanged += ThemeSystemChanged;
        Closed += (_, _) => SystemParameters.StaticPropertyChanged -= ThemeSystemChanged;
    }

    void ThemeSystemChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SystemParameters.HighContrast))
            Dispatcher.BeginInvoke(ApplyAccentAppearance);
        else if (args.PropertyName == nameof(SystemParameters.WindowGlassColor) && FollowsWindowsAppearance)
            Dispatcher.BeginInvoke(RefreshWindowsAppearance);
    }

    void RefreshWindowsAppearance()
    {
        if (FollowsWindowsAppearance && WindowsAppearance.Update(true))
            ApplyToBrowsers(window => window.ApplyAccentAppearance());
    }

    void SetAccentColor(string value)
    {
        var color = ThemeColors.Normalize(value);
        if (prefs.AccentColor == color) return;
        prefs.AccentColor = color;
        MarkWholeAppCustom();
        Save();
        ApplyToBrowsers(window => window.ApplyAccentAppearance());
    }

    void ApplyAccentAppearance() => RefreshAppearance(reloadBackground: false);

    void RefreshAppearance(bool reloadBackground)
    {
        RefreshAccentPalette();
        ApplyFont();
        UpdateWindowTaskbarLocation();
        if (reloadBackground || FollowsWindowsAppearance || backgroundMedia == null || !File.Exists(prefs.Background)) ApplyBackground();
        else ApplyMaterial();
        RenderAll();
    }

    void RefreshAccentPalette()
    {
        ThemeColors.Vivid = prefs.VividHighlights && !FollowsWindowsAppearance;
        var resources = Application.Current.Resources;
        resources["FylrAnimateHighlights"] = prefs.AnimatedHighlights && !FollowsWindowsAppearance;
        RefreshTypography();
    }

    void RefreshTypography()
    {
        var resources = Application.Current.Resources;
        var customText = ThemeColors.NormalizeHex(prefs.FontColor);
        ThemeColors.CustomTextIsTint = customText == null;
        var textTint = prefs.WholeAppPreset == WholeAppPresets.Aurora
            ? "#C5CDD7" : InterfaceLightingPresets.Find(prefs.TextPreset).Accent;
        WindowsAppearance.Update(FollowsWindowsAppearance);
        ModernDesign.Current = FollowsWindowsAppearance ? WindowsAppearance.Id : prefs.WholeAppPreset;
        ThemeColors.CustomText = customText is { } color ? ThemeColors.Parse(color) : ThemeColors.Parse(textTint);
        AppTypography.Apply(prefs.FontScale, resources);
        ThemeColors.Apply(prefs.AccentColor, resources);
        RefreshInteractionBrushes(force: true);
    }
}
