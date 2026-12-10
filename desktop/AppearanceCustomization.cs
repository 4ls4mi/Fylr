using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    static readonly string[] MediaFits = ["Cover", "Contain", "Stretch", "Actual size"];
    readonly DispatcherTimer appearanceSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    FrameworkElement? backgroundMedia;
    Border? backgroundShade;
    MediaElement? homeBannerVideo;

    Border TileStyleOptions()
    {
        var options = new WrapPanel();
        foreach (var preset in TileStyles.Choices)
        {
            var sample = new StackPanel { Orientation = Orientation.Horizontal };
            sample.Children.Add(FolderStylePreview(preset.Id, 40, 33));
            var title = Text(preset.Label, 13, Ink, FontWeights.SemiBold);
            title.Margin = new Thickness(8, 0, 0, 0);
            title.VerticalAlignment = VerticalAlignment.Center;
            sample.Children.Add(title);
            var option = new RadioButton
            {
                GroupName = "FileTileStyle", Content = sample, IsChecked = prefs.TileStyle == preset.Id,
                VerticalContentAlignment = VerticalAlignment.Center, Padding = Box(6, 3),
                Margin = new Thickness(0, 0, 10, 6),
            };
            AutomationProperties.SetName(option, preset.Label);
            option.Checked += (_, _) => SetTileStyle(preset.Id);
            options.Children.Add(option);
        }
        return SettingCard("File & folder lighting",
            "Changes only file and folder tile artwork. It does not change the sidebar, buttons, window controls, or text. Applies immediately and saves automatically.", options);
    }

    Border PartitionStyleOptions()
    {
        var options = new WrapPanel();
        if (FollowsWindowsAppearance) AddOption(null, "Windows default");
        foreach (var preset in PartitionStyles.Choices)
            AddOption(preset.Id, preset.Label);
        var description = FollowsWindowsAppearance
            ? "Choose a drive tile finish and capacity rail. Windows default uses a plain card and meter."
            : "Choose the surface, border, and capacity rail for drive tiles. The matching rail also appears in the address bar.";
        return SettingCard("Partition lighting", description, options);

        void AddOption(string? id, string title)
        {
            var highContrast = SystemParameters.HighContrast;
            var preview = new DockPanel();
            var rail = CreateDriveCapacityRail(100, 26, 4, bottomEdge: true, id,
                SurfaceBrush("#384050", "#AD2C3545"), highContrast);
            Put(preview, rail, Dock.Bottom);
            var readout = Horizontal();
            readout.Margin = new Thickness(10, 1, 10, 0);
            readout.VerticalAlignment = VerticalAlignment.Center;
            Put(readout, Text("74%", 9, Muted, FontWeights.SemiBold), Dock.Right);
            Put(readout, Glyph("\uEDA2", 13, Muted), Dock.Left);
            Put(preview, readout);
            var mount = CreateDriveCardFrame(preview, id, highContrast);
            mount.Width = 108;
            mount.Height = 39;
            var sample = new StackPanel { Orientation = Orientation.Horizontal };
            sample.Children.Add(mount);
            var label = Text(title, 13, Ink, FontWeights.SemiBold);
            label.Margin = new Thickness(8, 0, 0, 0);
            label.VerticalAlignment = VerticalAlignment.Center;
            sample.Children.Add(label);
            var option = new RadioButton
            {
                GroupName = "PartitionLighting", Content = sample, IsChecked = ActivePartitionStyle == id,
                VerticalContentAlignment = VerticalAlignment.Center, Padding = Box(6, 3), Margin = new Thickness(0, 0, 10, 6)
            };
            AutomationProperties.SetName(option, title);
            option.Checked += (_, _) => SetPartitionStyle(id);
            options.Children.Add(option);
        }
    }

    void SetPartitionStyle(string? style)
    {
        if (ActivePartitionStyle == style) return;
        if (FollowsWindowsAppearance) prefs.WindowsPartitionStyle = style;
        else if (style != null)
        {
            prefs.PartitionStyle = style;
            MarkWholeAppCustom();
        }
        Save();
        ApplyToBrowsers(window =>
        {
            if (window.Location is Settings or Home or ThisPc)
                window.RenderContent(keepCount: true, refreshCommands: false);
            else if (!window.Location.StartsWith('@'))
                window.RenderFolderCapacity();
        });
    }

    void SetTileStyle(string style)
    {
        if (prefs.TileStyle == style) return;
        prefs.TileStyle = style;
        MarkWholeAppCustom();
        Save();
        ApplyToBrowsers(window =>
        {
            window.RefreshInteractionBrushes(force: true);
            window.RenderContent(keepCount: true, refreshCommands: false);
        });
    }

    Border InterfacePresetOptions(string title, string description, string selected, string previewKind, Action<string> change, Action<StackPanel>? addCustomControls = null)
    {
        var body = new StackPanel();
        var row = new DockPanel { LastChildFill = true };
        var designLabel = Text("Design", 12, Muted, FontWeights.SemiBold);
        designLabel.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(designLabel);
        var selector = new ComboBox
        {
            ItemsSource = InterfaceLightingPresets.Choices,
            DisplayMemberPath = nameof(InterfaceLightingPresets.Preset.Label),
            SelectedValuePath = nameof(InterfaceLightingPresets.Preset.Id),
            SelectedValue = selected,
            MinWidth = 154, MaxWidth = 240, MinHeight = 36, Margin = new Thickness(12, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        AutomationProperties.SetName(selector, title + " design");
        DockPanel.SetDock(selector, Dock.Right);
        row.Children.Add(selector);
        body.Children.Add(row);

        var previewHost = new ContentControl
        {
            Content = InterfacePresetPreview(previewKind, InterfaceLightingPresets.Find(selected)),
            Margin = new Thickness(0, 11, 0, 0)
        };
        body.Children.Add(previewHost);
        var applied = Text("✓ " + InterfaceLightingPresets.Find(selected).Label + " is applied", 11,
            BrushOf(LightAppearance.Tone(InterfaceLightingPresets.Find(selected).Accent)), FontWeights.SemiBold);
        applied.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(applied);
        if (addCustomControls != null)
        {
            var fineTune = new StackPanel { Margin = new Thickness(12, 0, 12, 9) };
            addCustomControls(fineTune);
            var key = "interface-" + previewKind;
            var searching = settingsSearchQuery.Length > 0;
            var details = new Expander
            {
                Header = Text("Colors and effects", 12, Ink, FontWeights.SemiBold),
                Content = fineTune, Margin = new Thickness(0, 12, 0, 0),
                Style = (Style)FindResource("FylrSettingsExpander"),
                IsExpanded = searching || settingsExpansion.GetValueOrDefault(key)
            };
            AutomationProperties.SetName(details, "Colors and effects");
            details.Expanded += (_, _) => { if (!searching) settingsExpansion[key] = true; };
            details.Collapsed += (_, _) => { if (!searching) settingsExpansion[key] = false; };
            body.Children.Add(details);
        }
        selector.SelectionChanged += (_, _) =>
        {
            if (selector.SelectedItem is not InterfaceLightingPresets.Preset preset || preset.Id == selected) return;
            change(preset.Id);
        };
        return SettingCard(title, description, body);
    }

    Border WindowControlsPreview()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var roles = new[]
        {
            ("Minimize", "\uE921", "#FFC34F", "#FFE6A4"),
            ("Maximize", "\uE922", "#42E6A0", "#C4FFE7"),
            ("Close", "\uE8BB", "#FF6478", "#FFC0CA")
        };
        for (var column = 0; column < roles.Length; column++)
        {
            var (name, glyph, accentHex, brightHex) = roles[column];
            // The same deeper hues the real caption buttons use on a light appearance.
            if (LightAppearance.Active) accentHex = brightHex = LightAppearance.Tone(accentHex);
            var title = Text(name, 11, Muted, FontWeights.SemiBold);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetRow(title, 0);
            Grid.SetColumn(title, column);
            grid.Children.Add(title);

            var idle = new Border
            {
                Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(5, 7, 5, 4),
                Child = Text(glyph, 18, BrushOf(accentHex))
            };
            ((TextBlock)idle.Child).FontFamily = IconFont;
            ((TextBlock)idle.Child).HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetRow(idle, 1);
            Grid.SetColumn(idle, column);
            grid.Children.Add(idle);

            var hover = new Border
            {
                Background = BrushOf("#24" + accentHex[1..]), BorderBrush = BrushOf(brightHex),
                BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(5, 3, 5, 0),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = ThemeColors.Parse(accentHex), BlurRadius = 7, ShadowDepth = 0, Opacity = .62
                },
                Child = Text(glyph, 18, BrushOf(brightHex))
            };
            ((TextBlock)hover.Child).FontFamily = IconFont;
            ((TextBlock)hover.Child).HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetRow(hover, 2);
            Grid.SetColumn(hover, column);
            grid.Children.Add(hover);
        }
        return SettingCard("Window controls", "Function colors stay consistent across every design: amber minimizes, mint maximizes/restores, and coral closes. Each has its own hover glow.", grid);
    }

    FrameworkElement ColorChoiceRow(string label, string current, Action<string> change)
    {
        var choices = new[]
        {
            ("Use preset", ""),
            ("Mint", "#38E4C6"),
            ("Cyan", "#53D8FF"),
            ("Violet", "#B78BFF"),
            ("Pink", "#FF78C8"),
            ("Amber", "#FFC34F"),
            ("Coral", "#FF6478"),
            ("Ice", "#A9E8FF"),
            ("White", "#F2F6FF")
        };
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4), LastChildFill = true };
        var caption = Text(label, 11, Muted, FontWeights.Medium);
        caption.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(caption, Dock.Left);
        row.Children.Add(caption);
        var picker = new ComboBox { MinWidth = 150, MaxWidth = 210, MinHeight = 34, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (name, hex) in choices)
            picker.Items.Add(new ComboBoxItem { Content = name, Tag = hex });
        if (!string.IsNullOrWhiteSpace(current) && !choices.Any(item => item.Item2.Equals(current, StringComparison.OrdinalIgnoreCase)))
            picker.Items.Add(new ComboBoxItem { Content = "Custom", Tag = current });
        picker.SelectedItem = picker.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string ?? "", current, StringComparison.OrdinalIgnoreCase))
            ?? picker.Items.OfType<ComboBoxItem>().First();
        AutomationProperties.SetName(picker, label);
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is ComboBoxItem item) change(item.Tag as string ?? "");
        };
        DockPanel.SetDock(picker, Dock.Right);
        row.Children.Add(picker);
        return row;
    }

    FrameworkElement ButtonShapeRow()
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4), LastChildFill = true };
        var caption = Text("Style", 11, Muted, FontWeights.Medium);
        caption.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(caption);
        var picker = new ComboBox
        {
            ItemsSource = new[] { "Rounded", "Square", "Pill" },
            SelectedItem = prefs.ButtonShape,
            MinWidth = 150, MaxWidth = 210, MinHeight = 34, HorizontalAlignment = HorizontalAlignment.Right
        };
        AutomationProperties.SetName(picker, "Button shape");
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is not string shape || shape == prefs.ButtonShape) return;
            prefs.ButtonShape = shape;
            Save();
            ApplyInterfacePresetChange();
        };
        DockPanel.SetDock(picker, Dock.Right);
        row.Children.Add(picker);
        return row;
    }

    FrameworkElement InterfacePresetPreview(string kind, InterfaceLightingPresets.Preset preset)
    {
        var accent = BrushOf(preset.Accent);
        var secondary = BrushOf(preset.Secondary);
        var bright = BrushOf(preset.Bright);
        // A preset whose bright tone is dark ink (Porcelain Orbit) is a light design: it is shown on a light sample.
        var brightTone = ThemeColors.Parse(preset.Bright);
        var lightSample = (brightTone.R + brightTone.G + brightTone.B) / 3 < 110;
        var dark = BrushOf(lightSample ? "#F7F5F1" : "#111820");
        var frame = new Border
        {
            Background = dark, BorderBrush = BrushOf(lightSample ? "#D4DCE7" : "#35414C"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7), Padding = new Thickness(7),
            MinHeight = 88, Margin = new Thickness(0, 7, 0, 0), ClipToBounds = true
        };

        if (kind == "sidebar")
        {
            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var nav = new StackPanel();
            foreach (var (label, glyph, active) in new[]
            {
                ("Home", "\uE80F", true), ("Files", "\uE8B7", false), ("Network", "\uE968", false), ("Settings", "\uE713", false)
            })
            {
                var rowContent = new DockPanel { LastChildFill = true };
                var mark = Text(glyph, 8, active ? bright : secondary);
                mark.FontFamily = new FontFamily("Segoe MDL2 Assets");
                mark.Width = 12;
                rowContent.Children.Add(mark);
                var caption = Text(label, 7.5, active ? bright : secondary);
                caption.Margin = new Thickness(3, 0, 0, 0);
                rowContent.Children.Add(caption);
                nav.Children.Add(new Border
                {
                    Background = active ? BrushOf(lightSample ? "#D6E6FF" : "#263A43") : Brushes.Transparent,
                    CornerRadius = new CornerRadius(3),
                    Margin = new Thickness(0, 1, 0, 1),
                    Padding = new Thickness(3, 2, 2, 2),
                    Child = rowContent
                });
            }
            Grid.SetColumn(nav, 0);
            layout.Children.Add(nav);
            var page = new StackPanel { Margin = new Thickness(7, 4, 0, 0) };
            page.Children.Add(Text("HOME", 7.5, accent, FontWeights.SemiBold));
            page.Children.Add(Text("Your files", 11, bright, FontWeights.SemiBold));
            page.Children.Add(Text("Quick access", 7.5, secondary));
            Grid.SetColumn(page, 1);
            layout.Children.Add(page);
            frame.Child = layout;
        }
        else if (kind == "buttons")
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var (label, state) in new[] { ("New", 0), ("Copy", 1), ("Delete", 2) })
            {
                var button = new Border
                {
                    Background = state == 1 ? BrushOf(lightSample ? "#D6E6FF" : "#27323A") : BrushOf(lightSample ? "#FFFFFF" : "#1A232B"),
                    BorderBrush = state == 1 ? bright : accent,
                    BorderThickness = new Thickness(state == 1 ? 1.5 : 1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 5, 6, 5),
                    Margin = new Thickness(0, 0, 5, 0),
                    Child = Text(label, 8, state == 1 || lightSample ? bright : secondary, FontWeights.SemiBold)
                };
                row.Children.Add(button);
            }
            frame.Child = row;
        }
        else
        {
            var sample = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sample.Children.Add(Text("RECENT FILES", 7.5, accent, FontWeights.SemiBold));
            sample.Children.Add(Text("Fylr Setup.exe", 11, bright, FontWeights.SemiBold));
            sample.Children.Add(Text("Application  ·  913 KB", 7.5, secondary));
            var underline = new Border
            {
                Height = 2, Width = 72, HorizontalAlignment = HorizontalAlignment.Left,
                Background = accent, CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 4, 0, 0)
            };
            sample.Children.Add(underline);
            frame.Child = sample;
        }
        return frame;
    }

    void ApplyInterfacePresetChange()
    {
        MarkWholeAppCustom();
        Save();
        ApplyToBrowsers(window =>
        {
            window.RefreshTypography();
            window.RenderSidebar();
            window.RenderContent(keepCount: true, refreshCommands: false);
        });
    }

    void SetSidebarPreset(string preset)
    {
        if (prefs.SidebarPreset == preset) return;
        prefs.SidebarPreset = preset;
        Save();
        ApplyInterfacePresetChange();
    }

    void SetButtonPreset(string preset)
    {
        if (prefs.ButtonPreset == preset) return;
        prefs.ButtonPreset = preset;
        Save();
        ApplyInterfacePresetChange();
    }

    void SetTextPreset(string preset)
    {
        if (prefs.TextPreset == preset && string.IsNullOrEmpty(prefs.FontColor)) return;
        prefs.TextPreset = preset;
        prefs.FontColor = "";
        Save();
        ApplyInterfacePresetChange();
    }

    string interfaceSettingsArea = "sidebar";

    FrameworkElement InterfaceAppearanceOptions()
    {
        var body = new StackPanel();
        var choices = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var buttons = new System.Collections.Generic.List<(string Area, Button Button)>();
        foreach (var (area, label, icon) in new[]
        {
            ("sidebar", "Left sidebar", "\uE8A7"), ("buttons", "Buttons", "\uE8B9"), ("text", "Text", "\uE8D2")
        })
        {
            var choose = ButtonFor(Inline(icon, label, Ink, 12), () => { interfaceSettingsArea = area; ShowArea(); });
            choose.Style = (Style)FindResource("FylrSettingsSectionButton");
            choose.Margin = new Thickness(0, 0, 6, 6);
            AutomationProperties.SetName(choose, label + " customization");
            choices.Children.Add(choose);
            buttons.Add((area, choose));
        }
        body.Children.Add(choices);
        body.Children.Add(host);
        if (settingsSearchQuery.Contains("sidebar", StringComparison.OrdinalIgnoreCase) ||
            settingsSearchQuery.Contains("icon", StringComparison.OrdinalIgnoreCase)) interfaceSettingsArea = "sidebar";
        else if (settingsSearchQuery.Contains("button", StringComparison.OrdinalIgnoreCase) ||
            settingsSearchQuery.Contains("pressed", StringComparison.OrdinalIgnoreCase) ||
            settingsSearchQuery.Contains("shape", StringComparison.OrdinalIgnoreCase)) interfaceSettingsArea = "buttons";
        else if (settingsSearchQuery.Contains("text", StringComparison.OrdinalIgnoreCase) ||
            settingsSearchQuery.Contains("shadow", StringComparison.OrdinalIgnoreCase)) interfaceSettingsArea = "text";
        ShowArea();
        return body;

        void ShowArea()
        {
            foreach (var (area, choose) in buttons) NeonChrome.SetSelected(choose, area == interfaceSettingsArea);
            host.Content = SettingsBody(InterfaceAreaOptions(interfaceSettingsArea));
        }
    }

    Border InterfaceAreaOptions(string area) => area switch
    {
        "buttons" => InterfacePresetOptions("Buttons", "Toolbar and command-button appearance.",
            prefs.ButtonPreset, "buttons", SetButtonPreset, controls =>
            {
                controls.Children.Add(ButtonShapeRow());
                controls.Children.Add(ColorChoiceRow("Hover color", prefs.ButtonHoverColor, value =>
                { prefs.ButtonHoverColor = value; Save(); ApplyInterfacePresetChange(); }));
                controls.Children.Add(ColorChoiceRow("Pressed color", prefs.ButtonPressedColor, value =>
                { prefs.ButtonPressedColor = value; Save(); ApplyInterfacePresetChange(); }));
                controls.Children.Add(Toggle("Glow", prefs.ButtonGlow, value =>
                { prefs.ButtonGlow = value; ApplyInterfacePresetChange(); }));
            }),
        "text" => InterfacePresetOptions("Text", "Text color, highlights and shadow.",
            prefs.TextPreset, "text", SetTextPreset, controls =>
            {
                controls.Children.Add(ColorChoiceRow("Text color", prefs.FontColor, value =>
                { prefs.FontColor = value; Save(); ApplyInterfacePresetChange(); }));
                controls.Children.Add(ColorChoiceRow("Highlight color", prefs.TextHighlightColor, value =>
                { prefs.TextHighlightColor = value; Save(); ApplyInterfacePresetChange(); }));
                controls.Children.Add(Toggle("Shadow", prefs.TextShadow, value =>
                { prefs.TextShadow = value; ApplyInterfacePresetChange(); }));
            }),
        _ => InterfacePresetOptions("Left sidebar", "Navigation icons, labels and selection colors.",
            prefs.SidebarPreset, "sidebar", SetSidebarPreset, controls =>
            {
                controls.Children.Add(ColorChoiceRow("Icon color", prefs.SidebarIconColor, value =>
                { prefs.SidebarIconColor = value; Save(); ApplyInterfacePresetChange(); }));
                controls.Children.Add(ColorChoiceRow("Text color", prefs.SidebarTextColor, value =>
                { prefs.SidebarTextColor = value; Save(); ApplyInterfacePresetChange(); }));
                controls.Children.Add(ColorChoiceRow("Hover color", prefs.SidebarHoverColor, value =>
                { prefs.SidebarHoverColor = value; Save(); ApplyInterfacePresetChange(); }));
                controls.Children.Add(ColorChoiceRow("Selected color", prefs.SidebarSelectedColor, value =>
                { prefs.SidebarSelectedColor = value; Save(); ApplyInterfacePresetChange(); }));
            })
    };

    FrameworkElement FileArtworkEffectsOptions()
    {
        var controls = new StackPanel();
        controls.Children.Add(Toggle("Vivid file and folder artwork", prefs.VividHighlights, value =>
        {
            prefs.VividHighlights = value;
            MarkWholeAppCustom();
            ApplyToBrowsers(window => window.ApplyAccentAppearance());
        }));
        controls.Children.Add(Toggle("Animate highlights", prefs.AnimatedHighlights, value =>
        {
            prefs.AnimatedHighlights = value;
            Application.Current.Resources["FylrAnimateHighlights"] = value;
        }));
        return controls;
    }

    static readonly string[] FeedbackSoundSets = ["Soft", "Glass", "Digital", "Warm", "Wood", "Arcade"];
    FrameworkElement InterfaceSoundOptions()
    {
        var controls = new StackPanel();
        controls.Children.Add(Toggle("Interface sounds", prefs.InterfaceSounds, value => { prefs.InterfaceSounds = value; Save(); }));
        var master = new ComboBox { ItemsSource = FeedbackSoundSets, SelectedItem = prefs.FeedbackSoundSet, MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(master, "Default feedback sound set");
        master.SelectionChanged += (_, _) => { prefs.FeedbackSoundSet = master.SelectedItem as string ?? "Soft"; Save(); };
        controls.Children.Add(Text("Default sound set", 12, Ink)); controls.Children.Add(master);
        controls.Children.Add(AppearanceRange("Master sound volume", (int)Math.Clamp(prefs.FeedbackVolume, 0, 100), 0, 100, "%", value => { prefs.FeedbackVolume = value; Save(); }));
        foreach (var cue in Enum.GetValues<FeedbackCue>())
        {
            if (!prefs.FeedbackSounds.TryGetValue(cue.ToString(), out var setting)) setting = new FeedbackSoundSetting();
            var options = setting;
            void Store() { prefs.FeedbackSounds[cue.ToString()] = options; Save(); }
            var row = new StackPanel { Margin = new Thickness(0, 10, 0, 10) };
            row.Children.Add(Toggle(cue.ToString(), options.Enabled, enabled => { options.Enabled = enabled; Store(); }));
            var sound = new ComboBox { ItemsSource = new[] { "Default" }.Concat(FeedbackSoundSets).ToArray(), SelectedItem = options.SoundSet, MinWidth = 150, HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(sound, cue + " sound set");
            sound.SelectionChanged += (_, _) => { options.SoundSet = sound.SelectedItem as string ?? "Default"; Store(); };
            row.Children.Add(sound);
            row.Children.Add(AppearanceRange(cue + " volume", (int)Math.Clamp(options.Volume, 0, 100), 0, 100, "%", value => { options.Volume = value; Store(); }));
            row.Children.Add(Capsule("\uE768", "Preview " + cue, () => PlayFeedback(cue, preview: true)));
            controls.Children.Add(row);
        }
        return controls;
    }

    Border BackgroundEffectsOptions()
    {
        var controls = new StackPanel();
        controls.Children.Add(MediaFitOption("Background fit", prefs.BackgroundFit, value =>
        {
            prefs.BackgroundFit = value;
            ApplyBackgroundOptions();
        }));
        controls.Children.Add(AppearanceRange("Media opacity", prefs.BackgroundOpacity, 0, 100, "%", value =>
        {
            prefs.BackgroundOpacity = value;
            ApplyBackgroundOptions();
        }));
        controls.Children.Add(AppearanceRange("Darken background", prefs.BackgroundDim, 0, 80, "%", value =>
        {
            prefs.BackgroundDim = value;
            ApplyBackgroundOptions();
        }));
        controls.Children.Add(AppearanceRange("Background blur", prefs.BackgroundBlur, 0, 32, "", value =>
        {
            prefs.BackgroundBlur = value;
            ApplyBackgroundOptions();
        }));
        controls.Children.Add(Toggle("Pause background and banner videos when Fylr is inactive", prefs.PauseInactiveMedia, value =>
        {
            prefs.PauseInactiveMedia = value;
            RefreshAppearancePlayback();
        }));
        var colors = new WrapPanel();
        colors.Children.Add(Capsule("\uE790", "Choose background fill", SelectBackgroundFill));
        colors.Children.Add(Capsule("\uE777", "Reset effects", () =>
        {
            prefs.BackgroundFit = "Cover";
            prefs.BackgroundOpacity = 100;
            prefs.BackgroundDim = 41;
            prefs.BackgroundBlur = 0;
            prefs.BackgroundFill = "";
            prefs.PauseInactiveMedia = false;
            RefreshBackgroundFill();
            RefreshAppearancePlayback();
            Save();
            RenderContent();
        }));
        controls.Children.Add(colors);
        return SettingCard("Visual effects", "Adjust window background media and its fill color.", controls);
    }

    Border HomeBannerOptions()
    {
        var controls = new StackPanel();
        controls.Children.Add(Toggle("Show a media banner on Home", prefs.ShowHomeBanner, value => prefs.ShowHomeBanner = value));
        var media = new WrapPanel();
        media.Children.Add(Capsule("\uEB9F", "Choose banner image or video", () =>
        {
            if (ChooseAppearanceMedia("Choose a Home banner") is not { } path) return;
            prefs.HomeBanner = path;
            prefs.ShowHomeBanner = true;
            Save();
            RenderContent();
        }));
        if (prefs.HomeBanner.Length > 0)
        {
            media.Children.Add(Capsule("\uE711", "Clear banner", () =>
            {
                prefs.HomeBanner = "";
                Save();
                RenderContent();
            }));
        }
        controls.Children.Add(media);
        controls.Children.Add(MediaFitOption("Banner fit", prefs.HomeBannerFit, value => prefs.HomeBannerFit = value));
        controls.Children.Add(AppearanceRange("Banner height", prefs.HomeBannerHeight, 90, 300, " px", value => prefs.HomeBannerHeight = value));
        return SettingCard("Home media banner", prefs.HomeBanner.Length == 0 ? "Choose a separate image or looping video for Home." : Path.GetFileName(prefs.HomeBanner), controls);
    }

    Button MediaFitOption(string label, string fit, Action<string> change)
    {
        var button = Capsule("\uE8A9", $"{label}  ·  {fit}", () => { });
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(5, 4, 0, 7);
        SetDropdown(button, MediaFits.Select(choice => CheckedMenu(choice, choice == fit, () =>
        {
            change(choice);
            Save();
            RenderContent();
        })));
        return button;
    }

    FrameworkElement AppearanceRange(string name, int value, int minimum, int maximum, string suffix, Action<int> apply)
    {
        var group = new StackPanel { Margin = new Thickness(5, 2, 5, 8) };
        var label = Text($"{name}  ·  {Math.Clamp(value, minimum, maximum)}{suffix}", 12);
        var slider = new Slider
        {
            Minimum = minimum, Maximum = maximum, Value = Math.Clamp(value, minimum, maximum),
            SmallChange = 1, LargeChange = 5, MaxWidth = 390, HorizontalAlignment = HorizontalAlignment.Left,
            Width = 280, Margin = new Thickness(0, 4, 0, 0)
        };
        AutomationProperties.SetName(slider, name);
        slider.ValueChanged += (_, _) =>
        {
            var changed = (int)Math.Round(slider.Value);
            label.Text = $"{name}  ·  {changed}{suffix}";
            apply(changed);
            appearanceSaveTimer.Stop();
            appearanceSaveTimer.Start();
        };
        group.Children.Add(label);
        group.Children.Add(slider);
        return group;
    }

    string? ChooseAppearanceMedia(string title)
    {
        var path = ChoosePath(title, null, ("Images and videos",
            [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".mp4", ".wmv", ".avi", ".mov", ".m4v", ".mpg", ".mkv", ".webm"]),
            ("All files", []));
        if (path == null) return null;
        if (IsVideo(path) || (IsImage(path) && Bitmap(path, 180) != null)) return path;
        Notify("Fylr could not read that image or video.");
        return null;
    }

    void SelectBackgroundFill()
    {
        if (PickColor("Background color", RGBFill() ?? Colors.Black) is not Color chosen) return;
        prefs.BackgroundFill = ColorHex(chosen);
        RefreshBackgroundFill();
        Save();
    }

    void RefreshBackgroundFill()
    {
        if (backgroundMedia == null) ApplyBackground();
        else ApplyBackgroundOptions();
    }

    Color? RGBFill()
    {
        var value = prefs.BackgroundFill;
        return value is { Length: 7 } && value[0] == '#' &&
            uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            ? Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) : null;
    }

    void ApplyBackgroundOptions()
    {
        if (backgroundMedia == null || backgroundShade == null) return;
        background.Background = AppearanceBackgroundFill(windowBackdropApplied, media: true);
        var fit = ParseMediaFit(prefs.BackgroundFit);
        if (backgroundMedia is Image image)
        {
            if (image.Stretch != fit && (image.Stretch == Stretch.None || fit == Stretch.None))
            {
                ApplyBackground();
                return;
            }
            image.Stretch = fit;
        }
        if (backgroundMedia is MediaElement movie) movie.Stretch = fit;
        ApplyAppearanceEffects(backgroundMedia, backgroundShade, windowBackdropApplied);
    }

    void ApplyAppearanceEffects(FrameworkElement media, Border shade, bool nativeBackdrop = false)
    {
        var tint = MaterialTint().Color;
        shade.Background = nativeBackdrop
            ? new SolidColorBrush(Color.FromRgb((byte)(tint.R * .8), (byte)(tint.G * .8), (byte)(tint.B * .8)))
            : ThemeBrush("#151128");
        media.Opacity = Math.Clamp(prefs.BackgroundOpacity, 0, 100) / 100d;
        media.Effect = prefs.BackgroundBlur > 0 && !SystemParameters.HighContrast
            ? new BlurEffect { Radius = Math.Clamp(prefs.BackgroundBlur, 0, 32) }
            : null;
        shade.Opacity = Math.Clamp(prefs.BackgroundDim, 0, 80) / 100d;
    }

    static Stretch ParseMediaFit(string fit) => fit switch
    {
        "Contain" => Stretch.Uniform,
        "Stretch" => Stretch.Fill,
        "Actual size" => Stretch.None,
        _ => Stretch.UniformToFill
    };

    FrameworkElement? BuildAppearanceMedia(string path, string role, Stretch fit = Stretch.UniformToFill,
        Action<MediaElement>? refreshPlayback = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        if (!IsVideo(path))
            return Bitmap(path, fit == Stretch.None ? 0 : 2400, capLongestEdge: true) is { } image
                ? new Image { Source = image, Stretch = fit, IsHitTestVisible = false }
                : null;

        var media = new MediaElement
        {
            Source = new Uri(path), Stretch = fit, IsMuted = true, IsHitTestVisible = false,
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close
        };
        void Refresh()
        {
            if (refreshPlayback == null) RefreshAppearancePlayback();
            else refreshPlayback(media);
        }
        media.Loaded += (_, _) => Refresh();
        media.MediaEnded += (_, _) => { media.Position = TimeSpan.Zero; Refresh(); };
        if (refreshPlayback == null) media.MediaFailed += (_, _) => Notify($"Windows could not play the {role} video.");
        return media;
    }

    FrameworkElement? BuildHomeBanner()
    {
        if (!prefs.ShowHomeBanner || BuildAppearanceMedia(prefs.HomeBanner, "Home banner", ParseMediaFit(prefs.HomeBannerFit)) is not { } media)
            return null;
        homeBannerVideo = media as MediaElement;
        var frame = new Border
        {
            Child = media, Height = Math.Clamp(prefs.HomeBannerHeight, 90, 300),
            Background = CardSurface, CornerRadius = new CornerRadius(10), ClipToBounds = true,
            Margin = new Thickness(0, 0, 0, 16), IsHitTestVisible = false
        };
        frame.SizeChanged += (_, _) => frame.Clip = new RectangleGeometry(new Rect(frame.RenderSize), 10, 10);
        frame.Unloaded += (_, _) =>
        {
            if (media is not MediaElement movie) return;
            movie.Close();
            if (ReferenceEquals(homeBannerVideo, movie)) homeBannerVideo = null;
        };
        return frame;
    }

    void InitializeAppearanceMedia()
    {
        appearanceSaveTimer.Tick += (_, _) => { appearanceSaveTimer.Stop(); Save(); };
        Activated += (_, _) => RefreshAppearancePlayback();
        Deactivated += (_, _) => RefreshAppearancePlayback();
        IsVisibleChanged += (_, _) => RefreshAppearancePlayback();
        StateChanged += (_, _) => RefreshAppearancePlayback();
        Closed += (_, _) =>
        {
            homeBannerVideo?.Close();
            if (!appearanceSaveTimer.IsEnabled) return;
            appearanceSaveTimer.Stop();
            Save();
        };
    }

    void RefreshAppearancePlayback()
    {
        var active = IsVisible && WindowState != WindowState.Minimized && (!prefs.PauseInactiveMedia || IsActive);
        UpdatePlayback(video, active);
        UpdatePlayback(homeBannerVideo, active);
    }

    static void UpdatePlayback(MediaElement? media, bool play)
    {
        if (media is not { IsLoaded: true }) return;
        if (play) media.Play();
        else media.Pause();
    }
}
