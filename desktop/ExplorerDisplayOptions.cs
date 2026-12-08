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
    readonly Dictionary<string, bool> hideableExtensions = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConditionalWeakTable<Border, CheckBox> selectionBoxes = new();
    static readonly Style SelectionBoxStyle = new(typeof(CheckBox));

    string DisplayFileName(FileEntry entry) => prefs.ShowFileNameExtensions || entry.Folder
        ? entry.Name : entry.Name[..(entry.Name.Length - HiddenExtension(entry.Name).Length)];

    string HiddenExtension(string name)
    {
        if (prefs.ShowFileNameExtensions) return "";
        var extension = Path.GetExtension(name);
        if (extension.Length == 0 || extension.Length == name.Length) return "";
        if (!hideableExtensions.TryGetValue(extension, out var registered))
        {
            if (hideableExtensions.Count >= 256) hideableExtensions.Clear();
            hideableExtensions[extension] = registered = CanHideExtension(extension);
        }
        return registered ? extension : "";
    }

    static bool CanHideExtension(string extension)
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(extension);
            if (key?.GetValue(null) is not string { Length: > 0 } programId) return false;
            using var type = Registry.ClassesRoot.OpenSubKey(programId);
            return type != null && key.GetValue("AlwaysShowExt") == null && type.GetValue("AlwaysShowExt") == null;
        }
        catch (Exception error) when (error is IOException or SecurityException or UnauthorizedAccessException) { return false; }
    }

    MenuItem ExplorerDisplayMenu()
    {
        var show = MenuEntry("Show");
        show.Items.Add(CheckedMenu("File name extensions", prefs.ShowFileNameExtensions, () =>
            SetExplorerDisplay(() => prefs.ShowFileNameExtensions = !prefs.ShowFileNameExtensions)));
        show.Items.Add(CheckedMenu("Hidden items", prefs.Hidden, () => SetExplorerDisplay(() => prefs.Hidden = !prefs.Hidden)));
        show.Items.Add(CheckedMenu("Item check boxes", prefs.ShowItemCheckBoxes, () =>
            SetExplorerDisplay(() => prefs.ShowItemCheckBoxes = !prefs.ShowItemCheckBoxes)));
        return show;
    }

    void SetExplorerDisplay(Action change)
    {
        change();
        Save();
        ApplyToBrowsers(window => window.RenderContent(keepCount: true));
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
