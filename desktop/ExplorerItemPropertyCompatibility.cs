using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Fylr;

sealed partial class FylrWindow
{
    const string AppCompatibilityLayersKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    const string AppCompatibilityPolicyKey = @"Software\Policies\Microsoft\Windows\AppCompat";
    sealed record CompatibilityChoice(string Label, string Layer);

    static readonly CompatibilityChoice[] CompatibilityModes =
    [
        new("Default", ""), new("Windows 8", "WIN8RTM"), new("Windows 7", "WIN7RTM"),
        new("Windows Vista (Service Pack 2)", "VISTASP2"), new("Windows Vista (Service Pack 1)", "VISTASP1"),
        new("Windows Vista", "VISTARTM"), new("Windows XP (Service Pack 3)", "WINXPSP3"),
        new("Windows XP (Service Pack 2)", "WINXPSP2"), new("Windows 98 / Windows Me", "WIN98"),
        new("Windows 95", "WIN95")
    ];
    static readonly CompatibilityChoice[] CompatibilityColors =
    [
        new("Default", ""), new("8-bit (256 colors)", "256COLOR"), new("16-bit (65,536 colors)", "16BITCOLOR")
    ];
    static readonly CompatibilityChoice[] CompatibilityDpi =
    [
        new("Default", ""), new("Application", "HIGHDPIAWARE"), new("System", "DPIUNAWARE"),
        new("System (Enhanced)", "GDIDPISCALING DPIUNAWARE")
    ];
    static readonly (string Label, string Layer)[] CompatibilitySwitches =
    [
        ("Run in 640 × 480 screen resolution", "640X480"),
        ("Disable fullscreen optimizations", "DISABLEDXMAXIMIZEDWINDOWEDMODE"),
        ("Run this program as an administrator", "RUNASADMIN")
    ];

    void PopulateItemCompatibility(StackPanel page, ItemPropertyDetails item)
    {
        var form = new StackPanel();
        var card = PickerBand(form, "FylrPickerActionFill", new Thickness(1), new Thickness(12));
        card.CornerRadius = new CornerRadius(9);
        page.Children.Add(card);
        var mode = Options("Compatibility mode", "Mode", CompatibilityModes);
        var color = Options("Reduced color mode", "Color", CompatibilityColors);
        var dpi = Options("High DPI scaling override", "Dpi", CompatibilityDpi);
        var toggles = CompatibilitySwitches.Select(option =>
        {
            var toggle = new CheckBox { Content = option.Label, Margin = new Thickness(0, 2, 0, 7) };
            AutomationProperties.SetAutomationId(toggle, "FylrCompatibility" + option.Layer);
            form.Children.Add(toggle);
            return toggle;
        }).ToArray();
        var save = PickerAction("\uE73E", "Apply compatibility settings", () => { });
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Margin = new Thickness(0, 10, 0, 0);
        AutomationProperties.SetAutomationId(save, "FylrCompatibilityApply");
        page.Children.Add(save);
        const string help = "Changes apply to your Windows account the next time this program starts.";
        var status = Text(help, 12, Muted);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(0, 7, 0, 0);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        page.Children.Add(status);
        string? original = null;
        var ready = false;
        save.Click += (_, _) => Save();

        try
        {
            CheckCompatibilityPolicy();
            using var layers = Registry.CurrentUser.OpenSubKey(AppCompatibilityLayersKey);
            Display(ReadCompatibilityLayers(layers, item.Path));
            ready = true;
        }
        catch (Exception error) when (CompatibilityFailure(error))
        {
            status.Text = error.Message;
        }
        form.IsEnabled = ready;
        save.IsEnabled = false;
        mode.SelectionChanged += (_, _) => Sync();
        color.SelectionChanged += (_, _) => Sync();
        dpi.SelectionChanged += (_, _) => Sync();
        foreach (var toggle in toggles) toggle.Click += (_, _) => Sync();

        ComboBox Options(string label, string id, CompatibilityChoice[] items)
        {
            var field = new ComboBox
            {
                ItemsSource = items, DisplayMemberPath = nameof(CompatibilityChoice.Label),
                SelectedValuePath = nameof(CompatibilityChoice.Layer), MinHeight = 36,
                Margin = new Thickness(0, 3, 0, 9)
            };
            field.SetResourceReference(StyleProperty, "FylrSettingsComboBox");
            AutomationProperties.SetName(field, label);
            AutomationProperties.SetAutomationId(field, "FylrCompatibility" + id);
            form.Children.Add(Text(label, 12, Muted));
            form.Children.Add(field);
            return field;
        }

        void Display(string? stored)
        {
            original = stored;
            var flags = SplitCompatibilityLayers(stored);
            mode.SelectedValue = ActiveLayer(flags, CompatibilityModes);
            color.SelectedValue = ActiveLayer(flags, CompatibilityColors);
            dpi.SelectedValue = ActiveLayer(flags, CompatibilityDpi);
            for (var index = 0; index < toggles.Length; index++)
                toggles[index].IsChecked = flags.Contains(CompatibilitySwitches[index].Layer, StringComparer.OrdinalIgnoreCase);
        }

        (CompatibilityChoice[] Options, string Desired)[] Choices() =>
        [
            (CompatibilityModes, (string?)mode.SelectedValue ?? ""),
            (CompatibilityColors, (string?)color.SelectedValue ?? ""),
            (CompatibilityDpi, (string?)dpi.SelectedValue ?? "")
        ];

        (string Layer, bool Enabled)[] Switches() => CompatibilitySwitches.Select((option, index) =>
            (option.Layer, toggles[index].IsChecked == true)).ToArray();

        void Sync() => save.IsEnabled = ready && !string.Equals(original,
            MergeCompatibilityLayers(original, original, Choices(), Switches()), StringComparison.Ordinal);

        void Save()
        {
            if (!ready || !save.IsEnabled) return;
            try
            {
                CheckCompatibilityPolicy();
                if (!File.Exists(item.Path)) throw new FileNotFoundException("This program has moved or no longer exists.");
                using var layers = Registry.CurrentUser.CreateSubKey(AppCompatibilityLayersKey) ??
                    throw new IOException("Windows did not open the compatibility settings for editing.");
                var latest = ReadCompatibilityLayers(layers, item.Path);
                var updated = MergeCompatibilityLayers(original, latest, Choices(), Switches());
                if (updated == null) layers.DeleteValue(item.Path, throwOnMissingValue: false);
                else layers.SetValue(item.Path, updated, RegistryValueKind.String);
                Display(ReadCompatibilityLayers(layers, item.Path));
                status.Text = "Compatibility settings saved. They apply the next time the program starts.";
                Sync();
            }
            catch (Exception error) when (CompatibilityFailure(error))
            {
                status.Text = error.Message;
            }
        }
    }

    static string? ReadCompatibilityLayers(RegistryKey? layers, string path)
    {
        var value = layers?.GetValue(path, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value switch
        {
            null => null,
            string layersValue when layers!.GetValueKind(path) == RegistryValueKind.String => layersValue,
            _ => throw new IOException("Windows stores this program’s compatibility settings in an unsupported format.")
        };
    }

    static void CheckCompatibilityPolicy()
    {
        using var policy = Registry.LocalMachine.OpenSubKey(AppCompatibilityPolicyKey);
        if (policy?.GetValue("DisablePropPage") is 1 || policy?.GetValue("DisableEngine") is 1)
            throw new UnauthorizedAccessException("Windows policy disables program compatibility settings on this computer.");
    }

    static string[] SplitCompatibilityLayers(string? value) =>
        value?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];

    static string ActiveLayer(string[] current, CompatibilityChoice[] choices) => choices
        .OrderByDescending(choice => choice.Layer.Length)
        .First(choice => SplitCompatibilityLayers(choice.Layer).All(layer => current.Contains(layer, StringComparer.OrdinalIgnoreCase))).Layer;

    static string? MergeCompatibilityLayers(string? original, string? latest,
        (CompatibilityChoice[] Options, string Desired)[] choices, (string Layer, bool Enabled)[] switches)
    {
        var before = SplitCompatibilityLayers(original);
        var current = SplitCompatibilityLayers(latest);
        var merged = current.ToList();
        var edited = false;
        foreach (var (options, desired) in choices)
        {
            var previous = ActiveLayer(before, options);
            if (desired == previous) continue;
            var observed = ActiveLayer(current, options);
            if (observed != previous && observed != desired) throw CompatibilityConflict();
            foreach (var token in options.SelectMany(choice => SplitCompatibilityLayers(choice.Layer)))
                merged.RemoveAll(layer => layer.Equals(token, StringComparison.OrdinalIgnoreCase));
            merged.AddRange(SplitCompatibilityLayers(desired));
            edited = true;
        }
        foreach (var (layer, enabled) in switches)
        {
            if (before.Contains(layer, StringComparer.OrdinalIgnoreCase) == enabled) continue;
            merged.RemoveAll(token => token.Equals(layer, StringComparison.OrdinalIgnoreCase));
            if (enabled) merged.Add(layer);
            edited = true;
        }
        if (!edited) return latest;
        if (merged.All(layer => layer == "~")) return null;
        if (merged[0] is not ("~" or "#")) merged.Insert(0, "~");
        return string.Join(" ", merged);
    }

    static IOException CompatibilityConflict() =>
        new("These compatibility settings changed elsewhere. Close and reopen Properties to edit the current settings.");

    static bool CompatibilityFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException;
}
