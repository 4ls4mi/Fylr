using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace Fylr;

sealed partial class FylrWindow
{
    enum ExtensionDisplayRule { Unknown, Registered, Always, Never }
    readonly Dictionary<string, ExtensionDisplayRule> extensionDisplayRules = new(StringComparer.OrdinalIgnoreCase);
    long extensionDisplayExpires;
    static readonly ConditionalWeakTable<Border, CheckBox> selectionBoxes = new();
    static readonly Style SelectionBoxStyle = new(typeof(CheckBox));

    string DisplayFileName(FileEntry entry) => entry.Folder ? entry.Name : entry.Name[..(entry.Name.Length - HiddenExtension(entry.Name).Length)];

    string HiddenExtension(string name)
    {
        var extension = Path.GetExtension(name);
        if (extension.Length == 0 || extension.Length == name.Length) return "";
        if (Environment.TickCount64 >= extensionDisplayExpires || extensionDisplayRules.Count >= 256)
        {
            extensionDisplayRules.Clear();
            extensionDisplayExpires = Environment.TickCount64 + 60_000;
        }
        if (!extensionDisplayRules.TryGetValue(extension, out var rule))
        {
            rule = FileExtensionDisplayRule(extension);
            extensionDisplayRules[extension] = rule;
        }
        return rule == ExtensionDisplayRule.Never || rule == ExtensionDisplayRule.Registered && !prefs.ShowFileNameExtensions ? extension : "";
    }

    static ExtensionDisplayRule FileExtensionDisplayRule(string extension)
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(extension);
            var declared = key?.GetValue(null) as string;
            var chosen = Native.AssociatedProgramId(extension) ?? declared;
            using var type = string.IsNullOrWhiteSpace(chosen) ? null : Registry.ClassesRoot.OpenSubKey(chosen);
            using var defaultType = string.IsNullOrWhiteSpace(declared) || string.Equals(chosen, declared, StringComparison.OrdinalIgnoreCase)
                ? null : Registry.ClassesRoot.OpenSubKey(declared);
            if (HasFlag("AlwaysShowExt")) return ExtensionDisplayRule.Always;
            if (HasFlag("NeverShowExt")) return ExtensionDisplayRule.Never;
            return type != null || defaultType != null ? ExtensionDisplayRule.Registered : ExtensionDisplayRule.Unknown;

            bool HasFlag(string value) => key?.GetValue(value) != null || type?.GetValue(value) != null || defaultType?.GetValue(value) != null;
        }
        catch (Exception error) when (error is IOException or SecurityException or UnauthorizedAccessException or ArgumentException)
        { return ExtensionDisplayRule.Unknown; }
    }

    MenuItem ExplorerDisplayMenu()
    {
        var show = MenuEntry("Show");
        show.Items.Add(CheckedMenu("File name extensions", prefs.ShowFileNameExtensions, () =>
            SetExplorerDisplay(() => prefs.ShowFileNameExtensions = !prefs.ShowFileNameExtensions)));
        show.Items.Add(CheckedMenu("Hidden items", prefs.Hidden, () => SetExplorerDisplay(() => prefs.Hidden = !prefs.Hidden)));
        show.Items.Add(CheckedMenu("Item check boxes", prefs.ShowItemCheckBoxes, () =>
            SetExplorerDisplay(() => prefs.ShowItemCheckBoxes = !prefs.ShowItemCheckBoxes)));
        show.Items.Add(CheckedMenu("Compact view", prefs.CompactView, () =>
            SetExplorerDisplay(() => prefs.CompactView = !prefs.CompactView)));
        show.Items.Add(new Separator());
        var navigation = MenuEntry("Navigation pane");
        foreach (var item in NavigationPaneOptionItems()) navigation.Items.Add(item);
        show.Items.Add(navigation);
        return show;
    }

    // Explorer's Compact view: rows and list items lose part of their vertical padding; icon grids keep their size.
    void ApplyCompactSpacing(Border panel, string layout)
    {
        if (!prefs.CompactView || layout is not ("Details" or "List" or "Small icons" or "Content" or "Tiles")) return;
        var padding = panel.Padding;
        var margin = panel.Margin;
        panel.Padding = new Thickness(padding.Left, Math.Floor(padding.Top * .4), padding.Right, Math.Floor(padding.Bottom * .4));
        panel.Margin = new Thickness(margin.Left, Math.Floor(margin.Top * .4), margin.Right, Math.Floor(margin.Bottom * .4));
    }

    void SetExplorerDisplay(Action change)
    {
        var previous = CurrentFileVisibility;
        change();
        var visibilityChanged = previous != CurrentFileVisibility;
        Save();
        ApplyToBrowsers(window =>
        {
            if (visibilityChanged) window.RenderSidebar();
            window.ForEachExplorerPane(pane =>
            {
                pane.RenderContent(keepCount: true);
                if (visibilityChanged && pane.Location == Search) _ = pane.Match();
            });
        });
    }

    void AddFileSelectionCheckBox(Border panel, FileEntry entry, bool iconView)
    {
        if (!prefs.ShowItemCheckBoxes || panel.Child is not UIElement content) return;
        panel.Child = null;
        var box = new CheckBox
        {
            Style = SelectionBoxStyle, Width = 16, Height = 16, Focusable = false, IsTabStop = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = iconView ? VerticalAlignment.Top : VerticalAlignment.Center,
            IsChecked = selection.Contains(entry.Path), Margin = new Thickness(1, 0, 4, 0)
        };
        AutomationProperties.SetName(box, "Select " + entry.Name);
        box.Click += (_, _) =>
        {
            Keyboard.Focus(panel);
            SelectItem(entry.Path, ModifierKeys.Control);
        };
        if (iconView)
        {
            var grid = new Grid();
            grid.Children.Add(content);
            grid.Children.Add(box);
            panel.Child = grid;
        }
        else
        {
            var row = new DockPanel();
            DockPanel.SetDock(box, Dock.Left);
            row.Children.Add(box);
            row.Children.Add(content);
            panel.Child = row;
        }
        selectionBoxes.Add(panel, box);
    }
}
