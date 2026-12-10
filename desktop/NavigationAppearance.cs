using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    Button? windowsSidebarDisclosure;

    // These are brushes, shared by all rendered items. A style change replaces them once.
    static (
        string WholeApp, string Tile, string Partition, string Sidebar, string Button, string Text,
        string SidebarIcon, string SidebarText, string SidebarHover, string SidebarSelected,
        string ButtonHover, string ButtonPressed, bool ButtonGlow, string ButtonShape, string TextHighlight,
        bool TextShadow, bool Contrast, bool Vivid)? interactionStyle;
    void RefreshInteractionBrushes(bool force = false)
    {
        var choice = (prefs.WholeAppPreset, prefs.TileStyle, prefs.PartitionStyle, prefs.SidebarPreset, prefs.ButtonPreset, prefs.TextPreset,
            prefs.SidebarIconColor, prefs.SidebarTextColor, prefs.SidebarHoverColor, prefs.SidebarSelectedColor,
            prefs.ButtonHoverColor, prefs.ButtonPressedColor, prefs.ButtonGlow, prefs.ButtonShape,
            prefs.TextHighlightColor, prefs.TextShadow, SystemParameters.HighContrast, ThemeColors.Vivid);
        if (!force && interactionStyle == choice) return;
        interactionStyle = choice;
        ThemeColors.FileStyle = prefs.TileStyle;

        var resources = Application.Current.Resources;
        var contrast = SystemParameters.HighContrast;
        resources["FylrMonochromeCommands"] = contrast || FollowsWindowsAppearance;
        resources["FylrButtonBase"] = ModernDesign.Active ? new SolidColorBrush(ModernDesign.Surface) : Brushes.Transparent;
        var aurora = prefs.WholeAppPreset == WholeAppPresets.Aurora;
        var dark = ModernDesign.Active ? ModernDesign.Base : aurora ? Color.FromRgb(21, 28, 37) : Color.FromRgb(22, 25, 31);

        SolidColorBrush Tone(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
        Brush Coat(Color color, double intensity = .78) => SurfaceReflection(Tone(color), intensity);

        DropShadowEffect Glow(Color color, double radius, double opacity, bool enabled = true)
        {
            var effect = new DropShadowEffect
            {
                Color = color, BlurRadius = radius, ShadowDepth = 0,
                Opacity = contrast || !enabled ? 0 : opacity,
                RenderingBias = RenderingBias.Quality
            };
            effect.Freeze();
            return effect;
        }

        Color BlendSafe(Color first, Color second, double amount) =>
            Blend(first, second, amount, 255);
        Color PreferenceColor(string value, Color fallback) =>
            ThemeColors.NormalizeHex(value) is { } hex ? ThemeColors.Parse(hex) : fallback;

        // Use the menu's wash and outline on selectable surfaces, independent of icon and capacity colors.
        var buttonPreset = InterfaceLightingPresets.Find(prefs.ButtonPreset);
        var presetButtonAccent = ThemeColors.Parse(buttonPreset.Accent);
        var buttonAccent = PreferenceColor(prefs.ButtonHoverColor, presetButtonAccent);
        var buttonPressed = PreferenceColor(prefs.ButtonPressedColor, presetButtonAccent);
        var interactionSurface = ModernDesign.Active ? ModernDesign.Surface : dark;
        var hoverFill = contrast ? SystemColors.ControlBrush : Tone(BlendSafe(interactionSurface, buttonAccent, .23));
        var selectedFill = contrast ? SystemColors.HighlightBrush : Tone(BlendSafe(interactionSurface, buttonAccent, .38));
        var hoverEdge = contrast ? SystemColors.ControlTextBrush : Tone(BlendSafe(interactionSurface, buttonAccent, .64));
        var selectedEdge = contrast ? SystemColors.HighlightTextBrush : Tone(BlendSafe(interactionSurface, buttonAccent, .86));
        resources["FylrItemHover"] = resources["FylrThemeButtonHover"] = hoverFill;
        resources["FylrItemHoverEdge"] = resources["FylrThemeButtonHoverEdge"] = hoverEdge;
        resources["FylrItemSelected"] = selectedFill;
        resources["FylrItemSelectedEdge"] = selectedEdge;
        resources["FylrThemeButtonPressed"] = contrast ? SystemColors.HighlightBrush :
            Tone(BlendSafe(interactionSurface, buttonPressed, .54));
        resources["FylrThemeButtonPressedEdge"] = contrast ? SystemColors.HighlightTextBrush :
            Tone(BlendSafe(buttonPressed, buttonAccent, .23));

        // File and folder presets still own the artwork and idle tile finish.
        var tilePalette = TileStyles.Palette(prefs.TileStyle);
        var tileAccent = ThemeColors.Vivid ? ThemeColors.Parse(tilePalette.Accent) : Color.FromRgb(153, 169, 186);
        var tileHighlight = ThemeColors.Vivid ? ThemeColors.Parse(tilePalette.Highlight) : Colors.White;
        var (tileTube, tileSecondary) = ChromeTones(prefs.TileStyle);
        if (!ThemeColors.Vivid) tileTube = tileSecondary = tileAccent;

        resources["FylrLightMode"] = prefs.TileStyle;
        resources["FylrLightTone"] = contrast ? SystemColors.WindowTextColor : tileTube;
        resources["FylrLightSecondary"] = contrast ? SystemColors.HighlightTextColor : tileSecondary;
        resources["FylrTileCard"] = contrast ? SystemColors.WindowBrush : Coat(Color.FromArgb(40, tileAccent.R, tileAccent.G, tileAccent.B));
        resources["FylrTileCardEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(Color.FromArgb(105, tileHighlight.R, tileHighlight.G, tileHighlight.B));

        var buttonSecondary = ThemeColors.Parse(buttonPreset.Secondary);
        var buttonBright = ThemeColors.Parse(buttonPreset.Bright);
        resources["FylrButtonLightMode"] = buttonPreset.ChromeStyle;
        resources["FylrButtonLightTone"] = contrast ? SystemColors.WindowTextColor : buttonAccent;
        resources["FylrButtonLightSecondary"] = contrast ? SystemColors.HighlightTextColor : buttonSecondary;
        var buttonGlyph = new LinearGradientBrush(buttonAccent, buttonBright, 42);
        buttonGlyph.GradientStops.Add(new GradientStop(buttonSecondary, .72));
        buttonGlyph.Freeze();
        resources["FylrButtonGlyph"] = contrast ? SystemColors.WindowTextBrush : buttonGlyph;
        resources["FylrButtonLight"] = Glow(buttonAccent, 1.25, .16, prefs.ButtonGlow);
        resources["FylrButtonCornerRadius"] = prefs.ButtonShape switch
        {
            "Square" => new CornerRadius(4),
            "Pill" => new CornerRadius(18),
            _ => new CornerRadius(6)
        };
        resources["FylrThemeButtonTextHighlight"] = contrast ? SystemColors.ControlTextBrush : Tone(buttonBright);
        resources["FylrThemeWindowFocus"] = contrast ? SystemColors.HighlightTextBrush : Tone(buttonBright);
        resources["FylrThemeFieldSelection"] = contrast ? SystemColors.HighlightBrush : Tone(BlendSafe(dark, buttonAccent, .48));
        resources["FylrThemeMenuAccent"] = contrast ? SystemColors.HighlightTextBrush : Tone(buttonAccent);
        resources["FylrThemeMenuArrow"] = contrast ? SystemColors.HighlightTextBrush : Tone(buttonBright);
        resources["FylrThemeFieldCaret"] = contrast ? SystemColors.WindowTextBrush : Tone(buttonBright);
        resources["FylrThemeToggleEnabled"] = contrast ? SystemColors.HighlightBrush : Tone(BlendSafe(dark, buttonAccent, .52));
        resources["FylrThemeToggleEnabledEdge"] = contrast ? SystemColors.HighlightTextBrush : Tone(buttonBright);
        resources["FylrThemeToggleEnabledKnob"] = contrast ? SystemColors.HighlightTextBrush : Tone(buttonBright);
        resources["FylrThemeToggleHoverEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(buttonBright);
        resources["FylrThemeToggleEdge"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(dark, buttonAccent, .48));
        resources["FylrThemeToggleFill"] = contrast ? SystemColors.WindowBrush : Tone(BlendSafe(dark, buttonAccent, .09));
        resources["FylrThemeMenuFill"] = contrast ? SystemColors.WindowBrush : Coat(BlendSafe(dark, buttonAccent, .10));
        resources["FylrThemeMenuEdge"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(dark, buttonAccent, .32));
        resources["FylrThemeTooltipFill"] = contrast ? SystemColors.InfoBrush : Tone(BlendSafe(dark, buttonAccent, .13));
        resources["FylrThemeTooltipEdge"] = contrast ? SystemColors.InfoTextBrush : Tone(BlendSafe(dark, buttonAccent, .36));
        resources["FylrThemeMenuSeparator"] = contrast ? SystemColors.ControlDarkBrush : Tone(Color.FromArgb(92, buttonAccent.R, buttonAccent.G, buttonAccent.B));
        resources["FylrChromeSurface"] = contrast ? SystemColors.WindowBrush : Coat(BlendSafe(dark, buttonAccent, .075));
        resources["FylrToolbarSurface"] = contrast ? SystemColors.ControlBrush : Coat(BlendSafe(dark, buttonAccent, .115));
        resources["FylrTabSurface"] = contrast ? SystemColors.ControlBrush : Coat(BlendSafe(dark, buttonAccent, .09), .63);
        resources["FylrTabSelected"] = selectedFill;
        resources["FylrTabEdge"] = contrast ? SystemColors.HighlightTextBrush : Tone(BlendSafe(buttonAccent, buttonBright, .32));
        resources["FylrChromeEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(BlendSafe(dark, buttonAccent, .28));
        resources["FylrThemeScrollThumbEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(BlendSafe(dark, buttonBright, .42));
        resources["FylrThemeScrollThumbHover"] = contrast ? SystemColors.HighlightBrush : Tone(buttonAccent);
        resources["FylrThemeScrollThumbLight"] = contrast ? SystemColors.HighlightColor : buttonBright;
        resources["FylrThemeScrollThumbDark"] = contrast ? SystemColors.ControlDarkColor : BlendSafe(dark, buttonAccent, .58);
        resources["FylrPanelEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(BlendSafe(dark, buttonAccent, .29));

        // Keep navigation text and symbols close to the surface's neutral foreground.
        var sidebarPreset = InterfaceLightingPresets.Find(prefs.SidebarPreset);
        var neutral = ModernDesign.Active ? ModernDesign.Text : Color.FromRgb(225, 229, 237);
        var sidebarAccent = PreferenceColor(prefs.SidebarIconColor, ThemeColors.Parse(sidebarPreset.Accent));
        var sidebarText = PreferenceColor(prefs.SidebarTextColor, neutral);
        var sidebarHover = PreferenceColor(prefs.SidebarHoverColor, buttonAccent);
        var sidebarSelected = PreferenceColor(prefs.SidebarSelectedColor, buttonAccent);
        var sidebarSurface = ModernDesign.Active ? ModernDesign.Surface : BlendSafe(dark, neutral, .025);
        resources["FylrNavigationGlyph"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(neutral, sidebarAccent, .18));
        resources["FylrSidebarLabel"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(neutral, sidebarText, .38));
        resources["FylrSidebarTextHighlight"] = contrast ? SystemColors.HighlightTextBrush : Tone(neutral);
        resources["FylrSideHeading"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(sidebarSurface, neutral, .70));
        resources["FylrThemeSidebarDivider"] = contrast ? SystemColors.ControlDarkBrush : Tone(BlendSafe(sidebarSurface, neutral, .16));
        resources["FylrThemeSidebarDividerHover"] = contrast ? SystemColors.HighlightBrush : Tone(BlendSafe(sidebarSurface, neutral, .42));
        resources["FylrThemeSidebarDividerFocus"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(sidebarSurface, neutral, .65));
        resources["FylrSidebarSurface"] = contrast ? SystemColors.WindowBrush : Coat(sidebarSurface, .56);
        resources["FylrSidebarEdge"] = contrast ? SystemColors.ControlTextBrush : Tone(BlendSafe(sidebarSurface, neutral, .10));
        resources["FylrSidebarHover"] = contrast ? SystemColors.HighlightTextBrush : Tone(sidebarHover);
        resources["FylrSidebarSelected"] = contrast ? SystemColors.HighlightBrush : Tone(sidebarSelected);
        resources["FylrSidebarSelectionBacking"] = contrast ? SystemColors.HighlightBrush : Brushes.Transparent;

        if (ModernDesign.Active && !contrast)
        {
            resources["FylrButtonGlyph"] = ModernDesign.IconBrush;
        }
        // Text styling has its own palette and does not feed back into the other three systems.
        var textPreset = InterfaceLightingPresets.Find(prefs.TextPreset);
        var textAccent = PreferenceColor(prefs.TextHighlightColor, ThemeColors.Parse(textPreset.Accent));
        var textSecondary = ThemeColors.Parse(textPreset.Secondary);
        var textBright = !string.IsNullOrWhiteSpace(prefs.FontColor) && ThemeColors.CustomText is Color customText
            ? customText : ThemeColors.Parse(textPreset.Bright);
        resources["FylrPaletteTitle"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(textBright, textAccent, .20));
        resources["FylrPaletteLabel"] = contrast ? SystemColors.WindowTextBrush : Tone(textAccent);
        resources["FylrThemeText"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(Colors.White, textAccent, .32));
        resources["FylrThemeMenuShortcut"] = contrast ? SystemColors.WindowTextBrush : Tone(BlendSafe(textSecondary, textAccent, .30));
        resources["FylrPaletteActiveText"] = contrast ? SystemColors.HighlightTextBrush : Tone(Colors.White);
        var textShadow = new DropShadowEffect
        {
            Color = Colors.Black, BlurRadius = 2.25, ShadowDepth = 1, Direction = 270,
            Opacity = contrast || !prefs.TextShadow ? 0 : .72,
            RenderingBias = RenderingBias.Quality
        };
        textShadow.Freeze();
        resources["FylrTextShadow"] = textShadow;

        if (ModernDesign.Active && !contrast)
        {
            foreach (var key in new[] { "FylrThemeText", "FylrPaletteLabel", "FylrPaletteTitle", "FylrThemeMenuShortcut" })
                resources[key] = Tone(ModernDesign.Text);
            resources["FylrThemeMenuFill"] = Coat(ModernDesign.Surface);
            resources["FylrChromeSurface"] = Coat(ModernDesign.Surface);
            resources["FylrToolbarSurface"] = Coat(ModernDesign.Surface);
            resources["FylrTabSurface"] = Coat(ModernDesign.Surface, .63);
            resources["FylrPaletteActiveText"] = Tone(ModernDesign.Text);
        }
        if (ModernDesign.Active && ModernDesign.Light && !contrast)
        {
            // On the light design the preset's "bright" tone is dark ink, which made switches and scroll bars heavy
            // and hard to read. They take the accent and a white knob instead.
            var surface = ModernDesign.Surface;
            resources["FylrThemeToggleFill"] = Tone(surface);
            resources["FylrThemeToggleEdge"] = Tone(BlendSafe(surface, ModernDesign.Text, .38));
            resources["FylrThemeToggleKnob"] = Tone(BlendSafe(surface, ModernDesign.Text, .55));
            resources["FylrThemeToggleEnabled"] = Tone(ModernDesign.Accent);
            resources["FylrThemeToggleEnabledEdge"] = Tone(ModernDesign.Accent);
            resources["FylrThemeToggleEnabledKnob"] = Tone(Colors.White);
            resources["FylrThemeToggleHoverEdge"] = Tone(ModernDesign.Accent);
            resources["FylrThemeScrollThumbLight"] = BlendSafe(surface, ModernDesign.Accent, .34);
            resources["FylrThemeScrollThumbDark"] = BlendSafe(surface, ModernDesign.Accent, .58);
            resources["FylrThemeScrollThumbEdge"] = Tone(BlendSafe(surface, ModernDesign.Accent, .48));
        }
        foreach (int id in new[] { 1, 2, 3, 5, 6, 7, 8, 9 })
        {
            var categoryColor = ControlPanelCategoryArtwork.Accent(id);
            resources[$"FylrCategory{id}Title"] = contrast ? SystemColors.WindowTextBrush : Tone(textBright);
            resources[$"FylrCategory{id}Link"] = contrast ? SystemColors.HotTrackBrush : Tone(BlendSafe(categoryColor, textBright, .53));
            resources[$"FylrCategory{id}Icon"] = ControlPanelCategoryArtwork.Create(id);
        }
        if (FollowsWindowsAppearance) WindowsAppearance.ApplyResources(resources);
        var lightUtilities = ModernDesign.Light || FollowsWindowsAppearance && WindowsAppearance.Light;
        resources["FylrSettingsIcon"] = contrast ? SystemColors.WindowTextBrush :
            Tone(ThemeColors.Parse(lightUtilities ? "#825211" : "#E6BB86"));
        resources["FylrControlPanelIcon"] = contrast ? SystemColors.WindowTextBrush :
            Tone(ThemeColors.Parse(lightUtilities ? "#1E687E" : "#84CAE2"));
        resources["FylrPickerToolFill"] = resources["FylrToolbarSurface"];
        resources["FylrPickerFooterFill"] = resources["FylrChromeSurface"];
        // In the Windows look the tab strip is clear so Mica shows there, as in File Explorer; elsewhere it is the chrome surface.
        resources["FylrTabStripSurface"] = FollowsWindowsAppearance && !contrast ? Brushes.Transparent : resources["FylrChromeSurface"];
        resources["FylrPickerActionFill"] = resources["FylrToolbarSurface"];
        resources["FylrPickerPrimaryFill"] = resources["FylrItemSelected"];
    }

    Button SidebarButton(FrameworkElement content, Action action, string label)
    {
        var button = ButtonFor(content, action, label);
        button.Style = (Style)FindResource("FylrSidebarButton");
        return button;
    }

    static TextBlock SidebarLabel(string value, double size = 12.5)
    {
        var text = Text(value, size);
        text.SetResourceReference(TextBlock.ForegroundProperty, "FylrSidebarLabel");
        text.Effect = null;
        return text;
    }

    static TextBlock SidebarGlyph(string value, double size = 16)
    {
        var glyph = Glyph(value, size);
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "FylrNavigationGlyph");
        return glyph;
    }

    static void EnableSidebarWheelScrolling(ScrollViewer viewer)
    {
        double? target = null;
        DispatcherOperation? reset = null;
        viewer.PreviewMouseWheel += (_, e) =>
        {
            if (viewer.ScrollableHeight <= 0) return;
            target = SidebarWheelTarget(target ?? viewer.VerticalOffset, viewer.ScrollableHeight,
                viewer.ViewportHeight, SystemParameters.WheelScrollLines, e.Delta);
            viewer.ScrollToVerticalOffset(target.Value);
            e.Handled = true;
            reset?.Abort();
            reset = viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                target = null;
                reset = null;
            });
        };
    }

    internal static double SidebarWheelTarget(double offset, double maximum, double viewport, int lines, int delta) =>
        Math.Clamp(offset - delta / 120d * (lines < 0 ? viewport : lines * 16d), 0, maximum);

    internal static string SidebarIdentity(string label, HashSet<string> used)
    {
        var words = label.Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.EnumerateRunes().Where(Rune.IsLetterOrDigit).Select(Rune.ToUpperInvariant).ToArray())
            .Where(word => word.Length > 0).ToArray();
        var characters = words.Length > 1 ? words.Select(word => word[0]) : words.SelectMany(word => word);
        var prefix = string.Concat(characters.Take(3));
        if (prefix.Length == 0) prefix = "DIR";
        if (used.Add(prefix)) return prefix;
        var shortPrefix = string.Concat(characters.Take(2));
        for (int suffix = 2; ; suffix++)
        {
            var candidate = shortPrefix + suffix;
            if (used.Add(candidate)) return candidate;
        }
    }

    static string SidebarDriveGlyph(DriveInfo drive)
    {
        if (string.Equals(drive.Name, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase))
            return "\uE782";
        return drive.DriveType switch
        {
            DriveType.Network => "\uE968",
            DriveType.Removable => "\uE88E",
            DriveType.CDRom => "\uE958",
            _ => "\uEDA2"
        };
    }

    void AppendWindowsSidebar()
    {
        var expanded = prefs.WindowsSidebarExpanded;
        var iconsOnly = prefs.NavigationPanelMode == "Icons only";
        var heading = Horizontal();
        var chevron = SidebarGlyph(expanded ? "\uE70D" : "\uE76C", 12);
        var windowsMark = SidebarSymbol("\uE782", "@windows-tools", 19);
        if (iconsOnly)
        {
            windowsMark.Margin = new Thickness(0, 0, 3, 0);
            Put(heading, windowsMark);
            Put(heading, chevron);
        }
        else
        {
            windowsMark.Margin = new Thickness(3, 0, 8, 0);
            Put(heading, windowsMark);
            chevron.Margin = new Thickness(0, 0, 8, 0);
            Put(heading, chevron, Dock.Right);
            var title = SidebarLabel("Windows", 11);
            title.FontWeight = FontWeights.SemiBold;
            Put(heading, title);
        }
        windowsSidebarDisclosure = SidebarButton(heading, () =>
        {
            prefs.WindowsSidebarExpanded = !prefs.WindowsSidebarExpanded;
            Save();
            ApplyToBrowsers(window => window.RenderSidebar());
            windowsSidebarDisclosure?.Focus();
            if (prefs.WindowsSidebarExpanded) windowsSidebarDisclosure?.BringIntoView();
        }, "Windows tools");
        ApplyArtworkAccent(windowsSidebarDisclosure, windowsMark);
        AutomationProperties.SetItemStatus(windowsSidebarDisclosure, expanded ? "Expanded" : "Collapsed");
        windowsSidebarDisclosure.HorizontalContentAlignment = iconsOnly ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        windowsSidebarDisclosure.Margin = new Thickness(0, 18, 0, 1);
        sidebar.Children.Add(windowsSidebarDisclosure);
        if (!expanded) return;
        foreach (var (path, title, glyph) in WindowsLocations)
            SideLink(WindowsLocationPrefix + path, title, glyph);
        SideLink(AppletLocation(FylrTaskManager), "Task Manager", "\uE9D9");
        SideLink(Network, "Network sharing", "\uE968");
    }

    static (Color Primary, Color Secondary) ChromeTones(string style)
    {
        if (TileStyles.IsAfterglowVariant(style))
        {
            var (primary, secondary, _) = AfterglowFamily.Colors(style);
            return (primary, secondary);
        }
        return style switch
        {
            TileStyles.Frostline => (Color.FromRgb(133, 209, 248), Color.FromRgb(244, 253, 255)),
            TileStyles.Signal => (Color.FromRgb(190, 251, 65), Color.FromRgb(240, 255, 188)),
            TileStyles.Afterglow => (Color.FromRgb(255, 108, 166), Color.FromRgb(255, 197, 151)),
            TileStyles.InkAndEnamel => (Color.FromRgb(255, 187, 75), Color.FromRgb(255, 91, 56)),
            TileStyles.SmokedViolet => (Color.FromRgb(187, 116, 255), Color.FromRgb(63, 232, 255)),
            _ => (Color.FromRgb(38, 245, 207), Color.FromRgb(101, 242, 250))
        };
    }

    static void ApplyArtworkAccent(Control control, FrameworkElement symbol)
    {
        if (symbol is NavigationArtwork.ArtworkImage art)
        {
            var original = control.Resources.Contains("FylrActionAccent") ? control.Resources["FylrActionAccent"] as Brush : null;
            Paint(art.ActiveAccent);
            art.AccentChanged += Paint;

            void Paint(Color? tone)
            {
                if (tone is { } color) ActionHighlight.Apply(control, IconAccent.Brush(color));
                else if (original != null) ActionHighlight.Apply(control, original);
                else ActionHighlight.SetHasAccent(control, false);
            }
        }
        else if (symbol is Image { Source: { } } image)
        {
            ActionHighlight.Apply(control, IconAccent.Brush(IconAccent.ForVisual(image, Colors.SteelBlue)));
        }
        else if (symbol is Image shellIcon && WindowsAppearance.Active && !SystemParameters.HighContrast)
        {
            // Follow Windows: shell icons arrive after the button is built; take their colour when they do.
            IconAccent.Observe(control, shellIcon, WindowsAppearance.Accent, color => ActionHighlight.Apply(control, IconAccent.Brush(color)));
        }
    }

    FrameworkElement SidebarSymbol(string glyph, string destination, double size = 21, bool folder = true)
    {
        var fileSystemItem = Path.IsPathFullyQualified(destination);
        if (SystemParameters.HighContrast) return SidebarGlyph(glyph, size - 2);
        if (WindowsLocationArtKey(destination) is { } key && FindPresetIcon(key, false, 64) is { } custom)
            return new Image { Source = custom, Width = size, Height = size, Stretch = Stretch.Uniform, IsHitTestVisible = false };
        if (FollowsWindowsAppearance)
            // Load sidebar and tab icons as soon as they appear: they live outside the file list's viewport queue,
            // which left Quick access and tab icons blank in the Windows look.
            return fileSystemItem ? WindowsItemGraphic(destination, size, folder, defer: false) : SidebarGlyph(glyph, size - 2);
        if (!fileSystemItem || glyph == "\uE80F") return NavigationArtwork.Command(glyph, size);

        var isDrive = string.Equals(Path.GetPathRoot(destination), destination, StringComparison.OrdinalIgnoreCase);
        if (isDrive && drives.FirstOrDefault(drive => drive.Name.Equals(destination, StringComparison.OrdinalIgnoreCase)) is { } drive)
            glyph = SidebarDriveGlyph(drive);
        if (!isDrive && folder && (splitOwner ?? this).quickAccessKnownFolders is { } known)
        {
            var knownGlyph = known.FirstOrDefault(entry => string.Equals(entry.Path, destination, StringComparison.OrdinalIgnoreCase)).Glyph;
            if (knownGlyph != null) glyph = knownGlyph;
        }
        var art = NavigationArtwork.Place(glyph, destination, size, folder, isDrive);
        var fallback = IconAccent.ForVisual(art, Colors.SteelBlue);
        if (!isDrive || prefs.Icons.ContainsKey(destination))
            ResolveArtwork(new FileEntry(destination, Path.GetFileName(destination), folder, 0, DateTime.MinValue, folder ? "Folder" : "File"),
                art, compact: true, (picture, _) => art.SetArtwork(picture, IconAccent.ForImage(picture, fallback)),
                allowStockFallback: false, allowThumbnails: false);
        return art;
    }

    static string? UtilityIconResource(string location) => location == Settings ? "FylrSettingsIcon" :
        string.Equals(WindowsLocationPath(location), ControlPanelRoot, StringComparison.OrdinalIgnoreCase) ? "FylrControlPanelIcon" : null;

    static TextBlock UtilityNavigationGlyph(string glyph, string resource)
    {
        var mark = Glyph(glyph, 15);
        mark.SetResourceReference(TextBlock.ForegroundProperty, resource);
        return mark;
    }
}


static class InterfaceLightingPresets
{
    internal const string Aurora = "aurora";
    internal const string MintLine = "mint_line";
    internal const string VioletGlass = "violet_glass";
    internal const string GraphiteSpectrum = "graphite_spectrum";
    internal const string ArcticEdge = "arctic_edge";
    internal const string GraphiteMint = "graphite_mint";

    internal sealed record Preset(string Id, string Label, string Accent, string Secondary, string Bright, string ChromeStyle);

    internal static readonly Preset[] Choices =
    [
        new(WholeAppPresets.Obsidian, "Obsidian Studio", "#F58232", "#EAE4DA", "#FAF6EE", WholeAppPresets.Obsidian),
        new(WholeAppPresets.Porcelain, "Porcelain Orbit", "#2674E8", "#75B6FF", "#233650", WholeAppPresets.Porcelain),
        new(WholeAppPresets.Chromatic, "Chromatic Glass", "#66DFFF", "#AC86FF", "#EFF0FF", WholeAppPresets.Chromatic),
        new(Aurora, "Aurora", "#70D1C1", "#A3D2D0", "#DDF7F3", TileStyles.TidalArc),
        new(MintLine, "Mint Line", "#38E4C6", "#8FFFF0", "#D4FFF8", TileStyles.MintGlass),
        new(VioletGlass, "Violet Glass", "#B78BFF", "#68DFF8", "#F0DFFF", TileStyles.SmokedViolet),
        new(GraphiteSpectrum, "Graphite Spectrum", "#70D9F2", "#FF91C8", "#E8F9FF", TileStyles.InkAndEnamel),
        new(ArcticEdge, "Arctic Edge", "#55C9FF", "#A2F0FF", "#E0F8FF", TileStyles.Frostline),
        new(GraphiteMint, "Graphite Mint", "#45DCC4", "#8FCFE6", "#E5FFF9", TileStyles.TidalArc)
    ];

    internal static Preset Find(string? id)
    {
        foreach (var preset in Choices)
            if (preset.Id == id) return preset;
        return Choices[3];
    }
}
