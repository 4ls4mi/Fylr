using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Fylr;

sealed partial class FylrWindow
{
    bool ShowKeyboardAddressHistory()
    {
        if (splitPath is { IsVisible: true } path)
        {
            var alreadyFocused = path.IsKeyboardFocusWithin;
            path.Focus();
            path.SelectAll();
            if (alreadyFocused) splitAddressHistory?.Show();
            return true;
        }
        if (addressHost?.IsVisible != true) return false;
        BeginAddressEdit(selectAll: true);
        return true;
    }

    bool ShowKeyboardFileMenu()
    {
        if (!scroll.IsKeyboardFocusWithin) return false;
        FrameworkElement target = scroll;
        var path = focusedFile ?? drawnItems.Keys.FirstOrDefault(selection.Contains);
        if (path != null && drawnItems.TryGetValue(path, out var item) && item.IsVisible)
        {
            if (!selection.Contains(path)) SelectItem(path, ModifierKeys.None);
            target = item;
        }
        if (target.ContextMenu is not { } menu) return false;
        menu.PlacementTarget = target;
        menu.SetCurrentValue(ContextMenu.PlacementProperty, PlacementMode.Bottom);
        void RestorePlacement(object sender, RoutedEventArgs args)
        {
            menu.Closed -= RestorePlacement;
            menu.ClearValue(ContextMenu.PlacementTargetProperty);
            menu.ClearValue(ContextMenu.PlacementProperty);
        }
        menu.Closed += RestorePlacement;
        menu.IsOpen = true;
        return true;
    }

    void FocusExplorerListing()
    {
        if (activeWindowsItemList?.IsVisible == true) activeWindowsItemList.Focus();
        else if (focusedFile != null && drawnItems.TryGetValue(focusedFile, out var tile) && tile.IsVisible)
            tile.Focus();
        else if (scroll.IsVisible) scroll.Focus();
    }

    bool CycleExplorerFocus(bool previous)
    {
        var pane = ActiveSplitBrowser;
        var regions = new List<(UIElement Scope, Action Focus)>();
        void Add(UIElement? scope, Action focus)
        {
            if (scope?.IsVisible == true) regions.Add((scope, focus));
        }

        if (currentTabButton is { } tab && tabHost is { } tabsRegion)
            regions.Add((tabsRegion, () => { SetFullScreenTitleVisible(true); tab.Focus(); }));
        if (pane.splitPath is { } path) Add(path, () => { path.Focus(); path.SelectAll(); });
        else Add(addressHost, () => BeginAddressEdit(selectAll: true));
        Add(search, () => { search.Focus(); search.SelectAll(); });
        if (fileCommands.Children.OfType<Button>().FirstOrDefault() is { } command) Add(toolCommands, () => command.Focus());
        if (sidebar.Children.OfType<Button>().FirstOrDefault() is { } location) Add(toolSidebar, () => location.Focus());
        Add(pane.activeWindowsItemList?.IsVisible == true ? pane.activeWindowsItemList : pane.scroll, pane.FocusExplorerListing);
        if (pane.previewBorder?.IsVisible == true)
        {
            pane.preview.Focusable = true;
            AutomationProperties.SetName(pane.preview, pane.showExplorerDetails ? "Details pane" : "Preview pane");
            Add(pane.previewBorder, () => pane.preview.Focus());
        }
        if (regions.Count == 0) return false;
        var focused = regions.FindIndex(region => region.Scope.IsKeyboardFocusWithin);
        var next = focused < 0 ? (previous ? regions.Count - 1 : 0) :
            (focused + (previous ? regions.Count - 1 : 1)) % regions.Count;
        regions[next].Focus();
        return true;
    }
}
