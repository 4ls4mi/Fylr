using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace Fylr;

sealed partial class FylrWindow
{
    const string SystemFontPrefix = "system|";
    const string DefaultFontName = "Janna LT";
    internal const string DefaultAppFont = SystemFontPrefix + DefaultFontName;
    sealed record FontChoice(string Name, string Preference, FontFamily Family);

    TextBlock? fontSummary;
    string AppFontName => FontFamily.Source.Split('#').Last();

    Border AppFontSetting()
    {
        var content = new StackPanel();
        fontSummary = Text(FontSummary(), 12, Muted);
        fontSummary.Margin = new Thickness(0, 0, 0, 8);
        content.Children.Add(fontSummary);
        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        actions.Children.Add(Capsule("\uE8D2", "Browse fonts", OpenFontLibrary));
        actions.Children.Add(Capsule("\uE8B5", "Import font", ChooseFont));
        actions.Children.Add(Capsule("\uE711", "Restore default font", () => SetAppFont(DefaultAppFont)));
        content.Children.Add(actions);

        var sizeLabel = Text($"Font size · {AppTypography.NormalizeScale(prefs.FontScale)}%", 13);
        content.Children.Add(sizeLabel);
        var size = new Slider
        {
            Minimum = 85, Maximum = 125, TickFrequency = 5, IsSnapToTickEnabled = true,
            Value = AppTypography.NormalizeScale(prefs.FontScale), Width = 236,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 12)
        };
        AutomationProperties.SetName(size, "App font size percentage");
        size.ValueChanged += (_, _) =>
        {
            var value = (int)size.Value;
            if (value == prefs.FontScale) return;
            prefs.FontScale = value;
            sizeLabel.Text = $"Font size · {value}%";
            Save();
            AppTypography.Apply(value, Application.Current.Resources);
        };
        content.Children.Add(size);

        var colorLabel = Text(FontColorLabel(), 13);
        content.Children.Add(colorLabel);
        var colors = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        colors.Children.Add(Capsule("\uE790", "Choose font color", () =>
        {
            var ink = ThemeColors.Parse(ThemeColors.NormalizeHex(prefs.FontColor) ?? "#F0EFF8");
            using var picker = new Forms.ColorDialog
            {
                Color = System.Drawing.Color.FromArgb(ink.R, ink.G, ink.B),
                FullOpen = true
            };
            if (picker.ShowDialog() != Forms.DialogResult.OK) return;
            SetFontColor($"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}");
        }));
        colors.Children.Add(Capsule("\uE711", "Use theme text color", () => SetFontColor("")));
        content.Children.Add(colors);
        return SettingCard("App font", "", content);

        string FontColorLabel() => "Font color · " + (ThemeColors.NormalizeHex(prefs.FontColor) ?? "Theme");

        void SetFontColor(string color)
        {
            if (prefs.FontColor == color) return;
            prefs.FontColor = color;
            colorLabel.Text = FontColorLabel();
            Save();
            ApplyInterfacePresetChange();
        }
    }

    void OpenFontLibrary()
    {
        var standard = FindInstalledFont(DefaultFontName);
        var choices = Fonts.SystemFontFamilies
            .Where(font => !SameFontName(font.Source, RegularFont.Source) && !SameFontName(font.Source, standard?.Source))
            .DistinctBy(font => font.Source, StringComparer.OrdinalIgnoreCase)
            .OrderBy(font => font.Source, StringComparer.CurrentCultureIgnoreCase)
            .Select(font => new FontChoice(font.Source, SystemFontPrefix + font.Source, font))
            .Prepend(new FontChoice(RegularFont.Source + " (Windows font)", "", RegularFont))
            .Prepend(new FontChoice(standard == null ? DefaultFontName + " (uses Segoe UI)" : DefaultFontName + " (default)", DefaultAppFont, standard ?? RegularFont))
            .ToList();
        if (prefs.Font is { Length: > 0 } saved && !saved.StartsWith(SystemFontPrefix, StringComparison.Ordinal) && FontFamily != RegularFont)
            choices.Insert(0, new FontChoice(AppFontName + " (imported)", saved, FontFamily));

        var content = new DockPanel { Margin = new Thickness(18) };
        var find = PickerField("Search fonts");
        var label = new Label { Content = "_Search fonts", Target = find, Foreground = Ink, Padding = Box(0, 4) };
        Put(content, label, Dock.Top);
        find.Margin = new Thickness(0, 0, 0, 10);
        Put(content, find, Dock.Top);

        var list = new ListBox
        {
            DisplayMemberPath = nameof(FontChoice.Name), Background = CardSurface, BorderBrush = Edge,
            Foreground = Ink, FontFamily = RegularFont, Padding = new Thickness(5),
            ItemContainerStyle = FontChoiceStyle()
        };
        AppTypography.SetBaseSize(list, 14);
        AutomationProperties.SetName(list, "Installed font families");
        var sample = Text("", 21, Ink);
        sample.TextWrapping = TextWrapping.Wrap;
        sample.MinHeight = 58;
        sample.Margin = new Thickness(0, 9, 0, 7);
        AutomationProperties.SetName(sample, "Font preview");
        AutomationProperties.SetLiveSetting(sample, AutomationLiveSetting.Polite);

        var footer = new DockPanel { LastChildFill = false };
        Put(content, footer, Dock.Bottom);
        Put(content, sample, Dock.Bottom);
        Put(content, list);
        var dialog = PickerWindow("Font library", content, 490, 510, this);
        dialog.MinWidth = 340;
        dialog.MinHeight = 325;
        var choose = ButtonFor("Use font", () => dialog.DialogResult = true);
        choose.Background = ThemeBrush("#493467");
        choose.IsDefault = true;
        Put(footer, choose, Dock.Right);
        var cancel = ButtonFor("Cancel", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0, 0, 7, 0);
        Put(footer, cancel, Dock.Right);

        list.SelectionChanged += (_, _) =>
        {
            var option = list.SelectedItem as FontChoice;
            choose.IsEnabled = option != null;
            sample.FontFamily = option?.Family ?? RegularFont;
            sample.Text = option != null ? "The quick brown fox jumps over the lazy dog.\n0123456789" : "No matching fonts.";
        };
        list.MouseDoubleClick += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(list, source) is ListBoxItem && choose.IsEnabled)
                dialog.DialogResult = true;
        };
        find.TextChanged += (_, _) => Filter(list.SelectedItem as FontChoice);
        dialog.Loaded += (_, _) =>
        {
            if (list.SelectedItem is FontChoice selected) list.ScrollIntoView(selected);
            find.Focus();
        };

        void Filter(FontChoice? previous)
        {
            var query = find.Text.Trim();
            var results = choices.Where(option => option.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
            list.ItemsSource = results;
            list.SelectedItem = previous != null && results.Contains(previous) ? previous : results.FirstOrDefault();
            if (list.SelectedItem == null) sample.Text = "No matching fonts.";
            choose.IsEnabled = list.SelectedItem != null;
        }

        Filter(choices.FirstOrDefault(option => option.Preference == prefs.Font));
        if (dialog.ShowDialog() == true && list.SelectedItem is FontChoice choice) SetAppFont(choice.Preference);
    }

    static Style FontChoiceStyle()
    {
        var row = new FrameworkElementFactory(typeof(Border), "FontRow");
        row.SetValue(Border.BackgroundProperty, Clear);
        row.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        row.SetValue(Border.PaddingProperty, Box(8, 4));
        row.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = row };
        var hovered = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hovered.Setters.Add(new Setter(Border.BackgroundProperty, Hover.CloneCurrentValue(), "FontRow"));
        template.Triggers.Add(hovered);
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, ThemeBrush("#493467").CloneCurrentValue(), "FontRow"));
        template.Triggers.Add(selected);
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        return style;
    }

    void ChooseFont()
    {
        var file = ChoosePath("Import a font", null, ("OpenType and TrueType fonts", [".otf", ".ttf"]));
        if (file == null) return;
        try
        {
            var typeface = new GlyphTypeface(new Uri(file));
            var family = typeface.FamilyNames.Values.FirstOrDefault() ?? throw new FormatException();
            SetAppFont(ImportAsset(file, "fonts") + "|" + family);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            Notify("Fylr could not import that font.");
        }
    }

    void SetAppFont(string preference)
    {
        if (prefs.Font == preference) return;
        prefs.Font = preference;
        MarkWholeAppCustom();
        Save();
        ApplyToBrowsers(window =>
        {
            window.ApplyFont();
            if (window.Location == Settings) window.RenderContent(keepCount: true, refreshCommands: false);
        });
    }

    void ApplyFont()
    {
        AppTypography.SetBaseSize(this, 13);
        FontFamily = FollowsWindowsAppearance ? WindowsUiFont : ResolveAppFont(prefs.Font);
        if (Application.Current is { } application) application.Resources["FylrAppFontFamily"] = FontFamily;
        if (fontSummary != null) fontSummary.Text = FontSummary();
    }

    // Windows 11 draws File Explorer in Segoe UI Variable; older systems fall back to the message font (Segoe UI).
    static FontFamily? windowsUiFont;
    static FontFamily WindowsUiFont => windowsUiFont ??= FindInstalledFont("Segoe UI Variable Text") ?? SystemFonts.MessageFontFamily;

    string FontSummary() => prefs.Font == DefaultAppFont && SameFontName(AppFontName, RegularFont.Source)
        ? DefaultFontName + " unavailable · using " + RegularFont.Source : AppFontName;

    static FontFamily? FindInstalledFont(string name) => Fonts.SystemFontFamilies.FirstOrDefault(font =>
        SameFontName(font.Source, name) || font.FamilyNames.Values.Any(alias => SameFontName(alias, name)));

    static bool SameFontName(string? first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    static FontFamily ResolveAppFont(string? preference)
    {
        preference ??= DefaultAppFont;
        if (preference.StartsWith(SystemFontPrefix, StringComparison.Ordinal))
            return FindInstalledFont(preference[SystemFontPrefix.Length..]) ?? RegularFont;
        var parts = preference.Split('|', 2);
        if (parts.Length == 2 && File.Exists(parts[0]) && !string.IsNullOrWhiteSpace(parts[1]))
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(parts[0]))! + Path.DirectorySeparatorChar;
            return new FontFamily(new Uri(parent), "./#" + parts[1]);
        }
        return RegularFont;
    }
}
