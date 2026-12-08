using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fylr;

sealed partial class FylrWindow
{
    void PopulateItemShortcut(StackPanel page, ItemPropertyDetails item, Window dialog, Action? changed)
    {
        var form = new StackPanel { IsEnabled = false };
        var browseControls = new List<(TextBox Field, Button Button)>();
        var card = PickerBand(form, "FylrPickerActionFill", new Thickness(1), new Thickness(12));
        card.CornerRadius = new CornerRadius(9);
        page.Children.Add(card);
        var target = AddField("Target", "Target", item.Shortcut?.Target ?? "", "Choose target", [("All files", [])]);
        var arguments = AddField("Arguments", "Arguments", item.Shortcut?.Arguments ?? "");
        var working = AddField("Start in", "WorkingDirectory", item.Shortcut?.WorkingDirectory ?? "",
            "Choose working folder", []);
        var comment = AddField("Comment", "Description", item.Shortcut?.Description ?? "");
        var hotkey = AddField("Shortcut key", "Hotkey", "None");
        hotkey.IsReadOnly = true;
        hotkey.ToolTip = "Press a key combination. Backspace clears it.";
        var run = new ComboBox
        {
            DisplayMemberPath = "Label", SelectedValuePath = "Command", MinHeight = 36
        };
        (string Label, int Command)[] runModes = [("Normal window", 1), ("Minimized", 7), ("Maximized", 3)];
        run.ItemsSource = Array.ConvertAll(runModes, mode => new { mode.Label, mode.Command });
        run.SetResourceReference(StyleProperty, "FylrSettingsComboBox");
        AutomationProperties.SetName(run, "Run");
        AutomationProperties.SetAutomationId(run, "FylrShortcutShowCommand");
        AddRow("Run", run);
        var iconFile = AddField("Icon file", "IconPath", "", "Choose icon file",
            [("Icon files", [".ico", ".exe", ".dll", ".icl"]), ("All files", [])]);
        var iconIndex = AddField("Icon index", "IconIndex", "0");
        AutomationProperties.SetHelpText(iconIndex, "Use the icon position or a negative resource ID.");
        var resetIcon = PickerAction("\uE72C", "Use target icon", () => { iconFile.Clear(); iconIndex.Text = "0"; });
        resetIcon.HorizontalAlignment = HorizontalAlignment.Left;
        form.Children.Add(resetIcon);
        var administrator = new CheckBox { Content = "Run this shortcut as administrator", Margin = new Thickness(0, 11, 0, 3) };
        AutomationProperties.SetAutomationId(administrator, "FylrShortcutRunAsAdministrator");
        form.Children.Add(administrator);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        page.Children.Add(buttons);
        var location = PickerAction("\uE838", "Open target location", () =>
        {
            if (!TryShortcutPath(target.Text, out var entered)) return;
            var resolved = Environment.ExpandEnvironmentVariables(entered);
            if (browserSession is { } session && Path.GetDirectoryName(resolved) is { } folder && Directory.Exists(folder))
                session.Open(new BrowserActivation(folder, null, false) { Select = resolved });
            else OpenFileLocation(resolved);
        });
        var save = PickerAction("\uE73E", "Apply shortcut changes", () => { });
        AutomationProperties.SetAutomationId(save, "FylrShortcutApply");
        location.Margin = new Thickness(0, 0, 6, 0);
        buttons.Children.Add(location);
        buttons.Children.Add(save);
        var status = Text("Reading shortcut…", 12, Muted);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(0, 7, 0, 0);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        page.Children.Add(status);

        ControlPanelStartShortcut.ShortcutProperties? current = null;
        ushort selectedHotkey = 0;
        var busy = true;
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        save.Click += (_, _) => _ = Save();
        hotkey.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.Tab or Key.Escape or Key.Enter) return;
            e.Handled = true;
            if (key is Key.Back or Key.Delete) selectedHotkey = 0;
            else
            {
                var modifiers = Keyboard.Modifiers;
                if ((modifiers & ModifierKeys.Windows) != 0 || key is not (>= Key.A and <= Key.Z or
                    >= Key.D0 and <= Key.D9 or >= Key.F1 and <= Key.F24)) return;
                var mask = (modifiers.HasFlag(ModifierKeys.Shift) ? 1 : 0) |
                    (modifiers.HasFlag(ModifierKeys.Control) ? 2 : 0) | (modifiers.HasFlag(ModifierKeys.Alt) ? 4 : 0);
                if (mask == 0) mask = 6;
                selectedHotkey = (ushort)(KeyInterop.VirtualKeyFromKey(key) | mask << 8);
            }
            hotkey.Text = FormatShortcutKey(selectedHotkey);
            UpdateButtons();
        };
        foreach (var field in new[] { target, arguments, working, comment, iconFile, iconIndex })
            field.TextChanged += (_, _) => UpdateButtons();
        run.SelectionChanged += (_, _) => UpdateButtons();
        administrator.Click += (_, _) => UpdateButtons();
        UpdateButtons();
        _ = Load();

        async Task Load()
        {
            try
            {
                var loaded = await Task.Run(() => ControlPanelStartShortcut.LoadShortcutForEditing(item.Path)).ConfigureAwait(false);
                await dialog.Dispatcher.InvokeAsync(() =>
                {
                    if (closed) return;
                    Display(loaded);
                    busy = false;
                    status.Text = "";
                    UpdateButtons();
                });
            }
            catch (Exception error) when (ShortcutPropertyFailure(error))
            {
                await dialog.Dispatcher.InvokeAsync(() =>
                {
                    if (!closed) status.Text = error.Message;
                });
            }
        }

        async Task Save()
        {
            if (current is not { } original || busy || !save.IsEnabled) return;
            var requestedTarget = original.Target;
            if (!target.IsReadOnly && !string.Equals(target.Text, original.Target, StringComparison.Ordinal) &&
                !TryShortcutPath(target.Text, out requestedTarget))
            {
                status.Text = "Enter an absolute target path.";
                target.Focus();
                return;
            }
            var requestedWorking = original.WorkingDirectory ?? "";
            if (!working.IsReadOnly && !string.Equals(working.Text, requestedWorking, StringComparison.Ordinal) &&
                !TryShortcutPath(working.Text, out requestedWorking, allowEmpty: true))
            {
                status.Text = "Enter an absolute working-folder path or leave it blank.";
                working.Focus();
                return;
            }
            var icon = original.IconPath ?? "";
            if (!string.Equals(iconFile.Text, icon, StringComparison.Ordinal) && !TryShortcutPath(iconFile.Text, out icon, allowEmpty: true))
            {
                status.Text = "Enter an absolute icon path or use the target icon.";
                iconFile.Focus();
                return;
            }
            if (!int.TryParse(iconIndex.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
            {
                status.Text = "Enter an integer icon index.";
                iconIndex.Focus();
                return;
            }
            var values = new ControlPanelStartShortcut.ShortcutProperties
            {
                Target = requestedTarget,
                Arguments = arguments.IsReadOnly ? original.Arguments : arguments.Text,
                WorkingDirectory = requestedWorking,
                Description = comment.Text,
                IconPath = icon, IconIndex = icon.Length == 0 && icon != original.IconPath ? 0 : index,
                Hotkey = selectedHotkey, ShowCommand = run.SelectedValue is int command ? command : original.ShowCommand,
                RunAsAdministrator = administrator.IsEnabled ? administrator.IsChecked : original.RunAsAdministrator
            };
            busy = true;
            status.Text = "Saving shortcut…";
            UpdateButtons();
            try
            {
                var saved = await Task.Run(() => ControlPanelStartShortcut.SaveShortcutProperties(item.Path, original, values)).ConfigureAwait(false);
                await dialog.Dispatcher.InvokeAsync(() =>
                {
                    changed?.Invoke();
                    if (closed) return;
                    Display(saved);
                    status.Text = "Shortcut saved.";
                });
            }
            catch (Exception error) when (ShortcutPropertyFailure(error))
            {
                await dialog.Dispatcher.InvokeAsync(() =>
                {
                    if (!closed) status.Text = error.Message;
                });
            }
            finally
            {
                await dialog.Dispatcher.InvokeAsync(() =>
                {
                    if (closed) return;
                    busy = false;
                    UpdateButtons();
                });
            }
        }

        void Display(ControlPanelStartShortcut.ShortcutProperties loaded)
        {
            current = loaded;
            target.Text = loaded.Target ?? "";
            arguments.Text = loaded.Arguments ?? "";
            working.Text = loaded.WorkingDirectory ?? "";
            comment.Text = loaded.Description ?? "";
            iconFile.Text = loaded.IconPath ?? "";
            iconIndex.Text = loaded.IconIndex.ToString(CultureInfo.InvariantCulture);
            run.SelectedValue = loaded.ShowCommand;
            selectedHotkey = loaded.Hotkey;
            hotkey.Text = FormatShortcutKey(selectedHotkey);
            target.IsReadOnly = arguments.IsReadOnly = working.IsReadOnly =
                loaded.ManagedTarget || !TryShortcutPath(target.Text, out _);
            if (target.IsReadOnly) target.ToolTip = "Windows manages this shortcut's target.";
            administrator.IsEnabled = !target.IsReadOnly && loaded.RunAsAdministrator.HasValue;
            administrator.IsChecked = loaded.RunAsAdministrator == true;
        }

        void UpdateButtons()
        {
            form.IsEnabled = current != null && !busy;
            foreach (var (field, button) in browseControls) button.IsEnabled = !field.IsReadOnly;
            location.IsEnabled = form.IsEnabled && TryShortcutPath(target.Text, out _);
            save.IsEnabled = form.IsEnabled && current is { } original &&
                (target.Text != (original.Target ?? "") || arguments.Text != (original.Arguments ?? "") ||
                working.Text != (original.WorkingDirectory ?? "") || comment.Text != (original.Description ?? "") ||
                iconFile.Text != (original.IconPath ?? "") || iconIndex.Text != original.IconIndex.ToString(CultureInfo.InvariantCulture) ||
                selectedHotkey != original.Hotkey || run.SelectedValue is int selected && selected != original.ShowCommand ||
                administrator.IsEnabled && administrator.IsChecked != original.RunAsAdministrator);
        }

        TextBox AddField(string label, string id, string existing, string? browseTitle = null,
            (string Label, string[] Extensions)[]? filters = null)
        {
            var field = PickerField(label, existing);
            AutomationProperties.SetAutomationId(field, "FylrShortcut" + id);
            if (browseTitle == null) AddRow(label, field);
            else
            {
                var controls = Horizontal();
                var browse = PickerAction("\uE838", "Browse", () =>
                {
                    if (field.IsReadOnly) return;
                    var initial = Path.GetDirectoryName(item.Path);
                    if (TryShortcutPath(field.Text, out var entered))
                    {
                        var resolved = Environment.ExpandEnvironmentVariables(entered);
                        initial = Directory.Exists(resolved) ? resolved : Path.GetDirectoryName(resolved);
                    }
                    var selected = ChoosePickerPath(browseTitle, initial, filters!, owner: dialog);
                    if (selected != null) field.Text = selected;
                });
                AutomationProperties.SetName(browse, browseTitle);
                browse.Margin = new Thickness(6, 0, 0, 0);
                Put(controls, browse, Dock.Right);
                Put(controls, field);
                AddRow(label, controls);
                browseControls.Add((field, browse));
            }
            return field;
        }

        void AddRow(string label, FrameworkElement control)
        {
            var row = Horizontal();
            row.Margin = new Thickness(0, 0, 0, 5);
            var caption = Text(label, 12, Muted);
            caption.Width = 82;
            caption.VerticalAlignment = VerticalAlignment.Center;
            Put(row, caption, Dock.Left);
            Put(row, control);
            form.Children.Add(row);
        }
    }

    static string FormatShortcutKey(ushort hotkey)
    {
        if ((hotkey & 255) == 0) return "None";
        var key = KeyInterop.KeyFromVirtualKey(hotkey & 255);
        var label = key == Key.None ? $"VK {hotkey & 255:X2}" : key is >= Key.D0 and <= Key.D9
            ? ((int)key - (int)Key.D0).ToString(CultureInfo.InvariantCulture) : key.ToString();
        return ((hotkey & 0x200) != 0 ? "Ctrl+" : "") + ((hotkey & 0x400) != 0 ? "Alt+" : "") +
            ((hotkey & 0x100) != 0 ? "Shift+" : "") + label;
    }

    static bool TryShortcutPath(string text, out string value, bool allowEmpty = false)
    {
        value = text.Trim().Trim('"');
        if (value.Length == 0) return allowEmpty;
        try { return Path.IsPathFullyQualified(Environment.ExpandEnvironmentVariables(value)) && value.IndexOfAny(Path.GetInvalidPathChars()) < 0; }
        catch (ArgumentException) { return false; }
    }

    static bool ShortcutPropertyFailure(Exception error) => error is IOException or UnauthorizedAccessException or
        COMException or ArgumentException or NotSupportedException or SecurityException;
}
