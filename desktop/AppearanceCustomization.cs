using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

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
        return SettingCard("Interface lighting", "Choose the lighting for files, folders, buttons, the sidebar, and Control Panel.", options);
    }

    Border PartitionStyleOptions()
    {
        var options = new WrapPanel();
        foreach (var preset in PartitionStyles.Choices)
        {
            var preview = new PartitionLighting(preset.Id, .88, ThemeColors.Parse(preset.Accent))
            {
                Width = 62, Height = 30
            };
            var sample = new StackPanel { Orientation = Orientation.Horizontal };
            var mount = Pill(preview, Clear, 5);
            mount.SetResourceReference(Border.BackgroundProperty, "HomeDriveFill");
            sample.Children.Add(mount);
            var label = Text(preset.Label, 13, Ink, FontWeights.SemiBold);
            label.Margin = new Thickness(8, 0, 0, 0);
            label.VerticalAlignment = VerticalAlignment.Center;
            sample.Children.Add(label);
            var option = new RadioButton
            {
                GroupName = "PartitionLighting", Content = sample, IsChecked = prefs.PartitionStyle == preset.Id,
                VerticalContentAlignment = VerticalAlignment.Center, Padding = Box(6, 3), Margin = new Thickness(0, 0, 10, 6)
            };
            AutomationProperties.SetName(option, preset.Label);
            void UpdatePreview() => preview.Highlighted = option.IsMouseOver || option.IsKeyboardFocusWithin;
            option.MouseEnter += (_, _) => UpdatePreview();
            option.MouseLeave += (_, _) => UpdatePreview();
            option.IsKeyboardFocusWithinChanged += (_, _) => UpdatePreview();
            option.Checked += (_, _) => SetPartitionStyle(preset.Id);
            options.Children.Add(option);
        }
        return SettingCard("Partition lighting", "Choose the capacity meter and hover highlight for your drives.", options);
    }

    void SetPartitionStyle(string style)
    {
        if (prefs.PartitionStyle == style) return;
        prefs.PartitionStyle = style;
        Save();
        ApplyToBrowsers(window =>
        {
            if (window.Location == Home || (window.Location == Settings && window != this))
                window.RenderContent(keepCount: true, refreshCommands: false);
            else if (!window.Location.StartsWith('@'))
                window.RenderFolderCapacity();
        });
    }

    void SetTileStyle(string style)
    {
        if (prefs.TileStyle == style) return;
        prefs.TileStyle = style;
        Save();
        ApplyToBrowsers(window =>
        {
            window.ApplyMaterial();
            window.RenderTabs();
            window.RenderSidebar();
            if (window != this || Location != Settings) window.RenderContent(true);
        });
    }

    Border InterfacePresetOptions(string title, string group, string selected, Action<string> change)
    {
        var options = new WrapPanel();
        foreach (var preset in InterfaceLightingPresets.Choices)
        {
            var sample = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var color in new[] { preset.Accent, preset.Secondary, preset.Bright })
            {
                var swatch = new Border
                {
                    Width = 13, Height = 13, CornerRadius = new CornerRadius(7),
                    Background = ThemeBrush(color), BorderBrush = Edge, BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 4, 0)
                };
                sample.Children.Add(swatch);
            }
            var label = Text(preset.Label, 12, Ink, FontWeights.SemiBold);
            label.Margin = new Thickness(4, 0, 0, 0);
            label.VerticalAlignment = VerticalAlignment.Center;
            sample.Children.Add(label);
            var option = new RadioButton
            {
                GroupName = group, Content = sample, IsChecked = selected == preset.Id,
                VerticalContentAlignment = VerticalAlignment.Center, Padding = Box(7, 5),
                Margin = new Thickness(0, 0, 9, 7)
            };
            AutomationProperties.SetName(option, preset.Label);
            option.Checked += (_, _) => change(preset.Id);
            options.Children.Add(option);
        }
        return SettingCard(title, "Choose a separate color and lighting treatment for this part of Fylr.", options);
    }

    void ApplyInterfacePresetChange()
    {
        ApplyToBrowsers(window =>
        {
            window.ApplyAccentAppearance();
            window.RenderSidebar();
            if (window.Location == Settings) window.RenderContent();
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
        if (prefs.TextPreset == preset) return;
        prefs.TextPreset = preset;
        Save();
        ApplyInterfacePresetChange();
    }

    partial void FillAppearanceOptions(StackPanel appearance)
    {
        appearance.Children.Add(InterfacePresetOptions("Left sidebar", "SidebarAppearance", prefs.SidebarPreset, SetSidebarPreset));
        appearance.Children.Add(InterfacePresetOptions("Buttons", "ButtonAppearance", prefs.ButtonPreset, SetButtonPreset));
        appearance.Children.Add(InterfacePresetOptions("Text and labels", "TextAppearance", prefs.TextPreset, SetTextPreset));
        var highlights = new StackPanel();
        highlights.Children.Add(Toggle("Vivid icons and highlights", prefs.VividHighlights, value =>
        {
            prefs.VividHighlights = value;
            ApplyToBrowsers(window => window.ApplyAccentAppearance());
        }));
        highlights.Children.Add(Toggle("Animate highlights", prefs.AnimatedHighlights, value =>
        {
            prefs.AnimatedHighlights = value;
            Application.Current.Resources["FylrAnimateHighlights"] = value;
        }));
        highlights.Children.Add(Toggle("Interface sounds", prefs.InterfaceSounds, value =>
        {
            prefs.InterfaceSounds = value;
            if (value) PlayFeedback(FeedbackCue.Click);
        }));
        appearance.Children.Add(SettingCard("Highlights, motion and sound", "", highlights));
        appearance.Children.Add(BackgroundEffectsOptions());
        appearance.Children.Add(HomeBannerOptions());
        FillIconAndPreviewOptions(appearance);
        FillTooltipOptions(appearance);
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
        using var dialog = new Forms.ColorDialog { FullOpen = true };
        if (RGBFill() is Color current) dialog.Color = System.Drawing.Color.FromArgb(current.R, current.G, current.B);
        if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
        prefs.BackgroundFill = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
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
