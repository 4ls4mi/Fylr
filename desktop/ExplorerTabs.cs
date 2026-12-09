using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fylr;

sealed partial class FylrWindow
{
    static (List<string> Locations, int Active) BrowserStartupTabs(string landing, IReadOnlyList<string> saved)
    {
        var (locations, _) = BrowserTabsForRestore(saved, 0);
        var tab = locations.IndexOf(landing);
        if (tab >= 0) return (locations, tab);
        locations.Insert(0, landing);
        return (locations, 0);
    }

    void OpenFolderInBackgroundTab(string location)
    {
        var window = splitOwner ?? this;
        window.tabs.Add(new BrowserTab(location));
        window.RenderTabs();
    }

    void AddMiddleClickFolderGesture(UIElement element, string location)
    {
        if (IsToolLocation(location)) return;
        element.MouseUp += (_, args) =>
        {
            if (args.ChangedButton != MouseButton.Middle || !IsFolderOrPage(location)) return;
            OpenFolderInBackgroundTab(location);
            args.Handled = true;
        };
    }

    void DuplicateTab(int index)
    {
        var source = tabs[index];
        var copy = new BrowserTab(source.Location) { Query = source.Query, SearchFrom = source.SearchFrom };
        tabs.Insert(index + 1, copy);
        if (index < currentTab) currentTab++;
        SwitchTab(index + 1);
    }

    void ConfigureExplorerTabMenu(Border tab, int index)
    {
        tab.PreviewMouseUp += (_, args) =>
        {
            if (args.ChangedButton != MouseButton.Middle) return;
            CloseTab(index);
            args.Handled = true;
        };
        ConfigureTabDrag(tab, index);
        EnsureTabDropTarget();
        tab.ContextMenu = AcrylicMenu();
        tab.ContextMenu.Items.Add(MenuAction("Duplicate tab", () => DuplicateTab(index), null, "\uE8C8"));
        tab.ContextMenu.Items.Add(MenuAction("Close tab", () => CloseTab(index), "Ctrl+W", "\uE711"));
    }

    // Tabs move like File Explorer's: drag a tab along the strip to reorder it, onto another Fylr window to move it there,
    // or out of the window to open it in a window of its own.
    const string TabDragFormat = "Fylr.Tab";
    static (FylrWindow Window, BrowserTab Tab)? draggedTab;
    static bool draggedTabConsumed;
    bool tabDropReady;


    void ConfigureTabDrag(Border tab, int index)
    {
        Point? start = null;
        tab.PreviewMouseLeftButtonDown += (_, args) => start = args.GetPosition(tab);
        tab.PreviewMouseLeftButtonUp += (_, _) => start = null;
        tab.PreviewMouseMove += (_, args) =>
        {
            if (start is not { } origin || args.LeftButton != MouseButtonState.Pressed) return;
            var point = args.GetPosition(tab);
            if (Math.Abs(point.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance * 3 &&
                Math.Abs(point.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance * 3) return;
            start = null;
            DragTab(tab, index);
        };
    }

    void DragTab(Border tab, int index)
    {
        if (ToolWindowActive || index >= tabs.Count) return;
        var moving = tabs[index];
        Mouse.Capture(null);
        var data = new DataObject();
        data.SetData(TabDragFormat, moving.Location);
        var cancelled = false;
        QueryContinueDragEventHandler watch = (_, args) => { if (args.EscapePressed) cancelled = true; };
        tab.QueryContinueDrag += watch;
        draggedTab = (this, moving);
        draggedTabConsumed = false;
        DragDropEffects result;
        try { result = DragDrop.DoDragDrop(tab, data, DragDropEffects.Move); }
        finally
        {
            tab.QueryContinueDrag -= watch;
            draggedTab = null;
        }
        if (cancelled) return;
        if (!GetCursorPos(out var cursor)) cursor = default;
        FinishTabDrag(moving, result, cursor);
    }

    void FinishTabDrag(BrowserTab moving, DragDropEffects result, DockPoint cursor)
    {
        if (draggedTabConsumed) { if (tabs.Contains(moving)) RemoveMovedTab(moving); return; }
        if (result == DragDropEffects.Move) { RemoveMovedTab(moving); return; }
        // Dropped outside every Fylr tab strip: tear the tab off into its own window, unless it is this window's only
        // tab or the pointer is still over this window.
        if (tabs.Count < 2 || CursorInside(cursor)) return;
        var before = Application.Current.Windows.OfType<FylrWindow>().ToHashSet();
        OpenBrowserWindow(moving.Location);
        RemoveMovedTab(moving);
        if (Application.Current.Windows.OfType<FylrWindow>().FirstOrDefault(window => !before.Contains(window)) is { } opened &&
            PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
        {
            var place = target.TransformFromDevice.Transform(new Point(cursor.X, cursor.Y));
            opened.WindowState = WindowState.Normal;
            opened.Left = place.X - 80;
            opened.Top = place.Y - 18;
        }
    }

    bool CursorInside(DockPoint cursor)
    {
        if (PresentationSource.FromVisual(this) == null) return false;
        var topLeft = PointToScreen(new Point(0, 0));
        var bottomRight = PointToScreen(new Point(ActualWidth, ActualHeight));
        return cursor.X >= topLeft.X && cursor.X <= bottomRight.X && cursor.Y >= topLeft.Y && cursor.Y <= bottomRight.Y;
    }

    void RemoveMovedTab(BrowserTab tab)
    {
        var index = tabs.IndexOf(tab);
        if (index < 0) return;
        if (tabs.Count == 1) { Close(); return; }
        CloseTab(index);
    }

    void EnsureTabDropTarget()
    {
        if (tabDropReady || ToolWindowActive || splitOwner != null) return;
        tabDropReady = true;
        chrome.AllowDrop = true;
        DragEventHandler hover = (_, args) =>
        {
            if (!args.Data.GetDataPresent(TabDragFormat) || ToolWindowActive) return;
            args.Effects = DragDropEffects.Move;
            args.Handled = true;
        };
        chrome.AddHandler(DragEnterEvent, hover, true);
        chrome.AddHandler(DragOverEvent, hover, true);
        chrome.AddHandler(DropEvent, new DragEventHandler((_, args) =>
        {
            if (!args.Data.GetDataPresent(TabDragFormat) || ToolWindowActive) return;
            args.Handled = true;
            args.Effects = DragDropEffects.Move;
            AcceptDroppedTab(args);
        }), true);
    }

    void AcceptDroppedTab(DragEventArgs args)
    {
        var x = args.GetPosition(tabsBar).X;
        var at = tabsBar.Children.OfType<FrameworkElement>()
            .Count(child => child.TranslatePoint(new Point(child.ActualWidth / 2, 0), tabsBar).X < x);
        ReceiveTab(at, args.Data.GetData(TabDragFormat) as string);
    }

    void ReceiveTab(int at, string? location)
    {
        if (draggedTab is { } dragged)
        {
            draggedTabConsumed = true;
            if (dragged.Window == this)
            {
                var from = tabs.IndexOf(dragged.Tab);
                if (from < 0) return;
                if (at > from) at--;
                at = Math.Clamp(at, 0, tabs.Count - 1);
                if (at == from) return;
                var selected = tabs[currentTab];
                tabs.RemoveAt(from);
                tabs.Insert(at, dragged.Tab);
                currentTab = tabs.IndexOf(selected);
                RenderTabs();
                return;
            }
            // The tab keeps its history when it moves between windows of this Fylr.
            dragged.Window.tabs.Remove(dragged.Tab);
            if (dragged.Window.tabs.Count == 0) dragged.Window.Dispatcher.BeginInvoke(dragged.Window.Close);
            else
            {
                dragged.Window.currentTab = Math.Min(dragged.Window.currentTab, dragged.Window.tabs.Count - 1);
                dragged.Window.Dispatcher.BeginInvoke(() => dragged.Window.SwitchTab(dragged.Window.currentTab));
            }
            at = Math.Clamp(at, 0, tabs.Count);
            tabs.Insert(at, dragged.Tab);
            SwitchTab(at);
            Activate();
            return;
        }
        // A tab from another Fylr process arrives as its location.
        if (location is { Length: > 0 })
        {
            at = Math.Clamp(at, 0, tabs.Count);
            tabs.Insert(at, new BrowserTab(location));
            SwitchTab(at);
            Activate();
        }
    }
}
