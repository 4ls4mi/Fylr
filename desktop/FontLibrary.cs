using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    const string SystemFontPrefix = "system|";
    sealed record FontChoice(string Name, string Preference, FontFamily Family);

    string AppFontName => FontFamily.Source.Split('#').Last();

    Border AppFontSetting()
    {
        var actions = new WrapPanel();
        actions.Children.Add(Capsule("\uE8D2", "Browse fonts", OpenFontLibrary));
        actions.Children.Add(Capsule("\uE8B5", "Import TTF font", ChooseFont));
        if (!string.IsNullOrEmpty(prefs.Font))
            actions.Children.Add(Capsule("\uE711", "Restore Windows font", () => SetAppFont("")));
        return SettingCard("App font", AppFontName, actions);
    }

    void OpenFontLibrary()
    {
        var choices = Fonts.SystemFontFamilies
            .Where(font => !string.Equals(font.Source, RegularFont.Source, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(font => font.Source, StringComparer.OrdinalIgnoreCase)
            .OrderBy(font => font.Source, StringComparer.CurrentCultureIgnoreCase)
            .Select(font => new FontChoice(font.Source, SystemFontPrefix + font.Source, font))
            .Prepend(new FontChoice(RegularFont.Source + " (default)", "", RegularFont))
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
            Foreground = Ink, FontFamily = RegularFont, FontSize = 14, Padding = new Thickness(5),
            ItemContainerStyle = FontChoiceStyle()
        };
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
        var file = ChoosePath("Import a TrueType font", null, ("TrueType fonts", [".ttf"]));
        if (file == null) return;
        try
        {
            var typeface = new GlyphTypeface(new Uri(file));
            var family = typeface.FamilyNames.Values.FirstOrDefault() ?? throw new FormatException();
            SetAppFont(ImportAsset(file, "fonts") + "|" + family);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            Notify("Fylr could not import that TrueType font.");
        }
    }

    void SetAppFont(string preference)
    {
        if (prefs.Font == preference) return;
        var previousOffset = scroll.VerticalOffset;
        prefs.Font = preference;
        Save();
        ApplyToBrowsers(window => window.ApplyFont());
        RenderAll();
        scroll.ScrollToVerticalOffset(previousOffset);
    }

    void ApplyFont()
    {
        var preference = prefs.Font ?? "";
        if (preference.StartsWith(SystemFontPrefix, StringComparison.Ordinal))
        {
            var source = preference[SystemFontPrefix.Length..];
            FontFamily = Fonts.SystemFontFamilies.FirstOrDefault(font =>
                string.Equals(font.Source, source, StringComparison.OrdinalIgnoreCase)) ?? RegularFont;
            return;
        }
        var parts = preference.Split('|', 2);
        if (parts.Length == 2 && File.Exists(parts[0]) && !string.IsNullOrWhiteSpace(parts[1]))
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(parts[0]))! + Path.DirectorySeparatorChar;
            FontFamily = new FontFamily(new Uri(parent), "./#" + parts[1]);
            return;
        }
        FontFamily = RegularFont;
    }
}
