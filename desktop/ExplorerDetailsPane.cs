using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    bool showExplorerDetails;
    bool CanShowExplorerPane => Location != Settings && WindowsLocationPath(Location) == null && !ToolWindowActive;

    void UpdateSharedPreviewButton()
    {
        if (previewPaneButton is not { } button) return;
        var browser = ActiveSplitBrowser;
        button.Visibility = browser.CanShowExplorerPane ? Visibility.Visible : Visibility.Collapsed;
        var label = browser.IsPreviewPaneEnabled ? "Hide preview pane (Alt+P)" : "Show preview pane (Alt+P)";
        button.ToolTip = label;
        AutomationProperties.SetName(button, label);
        if (button.Content is TextBlock icon) icon.Foreground = browser.IsPreviewPaneEnabled ? Violet : Muted;
    }

    void ToggleExplorerPane(bool details)
    {
        if (details) SetExplorerPane(previewEnabled: false, detailsEnabled: !showExplorerDetails);
        else SetPreviewPane(!IsPreviewPaneEnabled);
        Save();
    }

    IEnumerable<MenuItem> ExplorerPaneMenuItems()
    {
        var previewItem = CheckedMenu("Preview pane", IsPreviewPaneEnabled, () => ToggleExplorerPane(details: false));
        previewItem.InputGestureText = "Alt+P";
        yield return previewItem;
        var detailsItem = CheckedMenu("Details pane", showExplorerDetails, () => ToggleExplorerPane(details: true));
        detailsItem.InputGestureText = "Alt+Shift+P";
        yield return detailsItem;
        var fit = MenuAction("Size all columns to fit", () => FitDetailsColumns(), "Ctrl+Num +");
        fit.IsEnabled = CurrentView == "Details";
        yield return fit;
        var fullscreen = CheckedMenu("Full screen", (splitOwner ?? this).explorerFullScreen != null, () => ToggleExplorerFullScreen());
        fullscreen.InputGestureText = "F11";
        yield return fullscreen;
    }

    void ShowExplorerDetails(FileEntry? entry)
    {
        CloseContentsListing();
        var pane = new StackPanel();
        pane.Children.Add(Text("Details", 16, Violet, FontWeights.SemiBold));
        if (entry == null)
        {
            AddDetail(selection.Count > 1 ? $"{selection.Count:N0} items selected" : "Select a file or folder to see its details.");
            preview.Content = pane;
            return;
        }

        AddDetail(DisplayFileName(entry), Ink, 17);
        AddDetail("Type: " + entry.Kind);
        if (!entry.Folder) AddDetail("Size: " + SizeText(entry.Bytes));
        if (entry.Modified != DateTime.MinValue) AddDetail("Modified: " + entry.Modified.ToString("g", CultureInfo.CurrentCulture));
        if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(entry.Path)) is { } folder)
            AddDetail("Location: " + folder);
        var properties = Capsule("\uE946", "Properties", () => ShowItemProperties(entry.Path));
        properties.Margin = new Thickness(0, 12, 0, 0);
        properties.HorizontalAlignment = HorizontalAlignment.Left;
        pane.Children.Add(properties);
        preview.Content = pane;

        void AddDetail(string line, System.Windows.Media.Brush? color = null, double size = 12)
        {
            var label = Text(line, size, color ?? Muted);
            label.Margin = new Thickness(0, 9, 0, 0);
            label.TextWrapping = TextWrapping.Wrap;
            pane.Children.Add(label);
        }
    }

    bool FitDetailsColumns()
    {
        if (CurrentView != "Details" || Location is Home or Settings or Network || WindowsLocationPath(Location) != null)
            return false;
        var ids = DetailsColumnIds;
        SetDetailsColumns(ids, ids.Select(FitDetailsColumn).ToArray());
        return true;
    }
}
