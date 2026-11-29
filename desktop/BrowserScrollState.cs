using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

sealed class BrowserScrollState
{
    public readonly Dictionary<string, BrowserScrollOffset> Offsets = new(StringComparer.Ordinal);
    public int ShownItems;
    public int AppletSection;
}

readonly record struct BrowserScrollOffset(double Horizontal, double Vertical);
sealed record BrowserHistoryEntry(string Location, BrowserScrollState Scroll);

sealed partial class FylrWindow
{
    BrowserScrollState? displayedBrowserScroll;
    readonly Dictionary<string, BrowserScrollOffset> pendingBrowserScroll = new(StringComparer.Ordinal);
    DispatcherOperation? browserScrollRestore;
    bool resetUnknownScrollOffsets;

    void InitializeBrowserScrollTracking()
    {
        foreach (var host in new FrameworkElement[] { scroll, windowsLocationContent })
        {
            host.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => QueueBrowserScrollRestore()), true);
            host.PreviewMouseWheel += (_, args) => { if (args.Delta != 0) CancelBrowserScrollRestore(); };
            host.PreviewMouseDown += (_, args) =>
            {
                if (args.OriginalSource is DependencyObject hit && ScrollbarWasClicked(hit)) CancelBrowserScrollRestore();
            };
            host.PreviewKeyDown += (_, args) =>
            {
                if (args.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.PageUp or Key.PageDown or Key.Home or Key.End)
                    CancelBrowserScrollRestore();
            };
        }
        Loaded += (_, _) => QueueBrowserScrollRestore();
        Closed += (_, _) =>
        {
            CancelBrowserScrollRestore();
            displayedBrowserScroll = null;
        };
    }

    static bool ScrollbarWasClicked(DependencyObject hit)
    {
        for (DependencyObject? element = hit; element is Visual; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ScrollBar) return true;
            if (element is ScrollViewer) return false;
        }
        return false;
    }

    void CaptureBrowserScroll()
    {
        if (displayedBrowserScroll is not { } previous) return;
        previous.ShownItems = shown;
        if (!IsLoaded || resetUnknownScrollOffsets) return;
        foreach (var (key, viewer) in BrowserScrollViewers())
        {
            // The remaining offsets may be waiting for an asynchronously populated list to reach the saved extent.
            if (pendingBrowserScroll.ContainsKey(key)) continue;
            if (viewer.HorizontalOffset == 0 && viewer.VerticalOffset == 0) previous.Offsets.Remove(key);
            else previous.Offsets[key] = new BrowserScrollOffset(viewer.HorizontalOffset, viewer.VerticalOffset);
        }
    }

    void BeginBrowserScrollRender(bool keepCount)
    {
        var next = tabs[currentTab].Scroll;
        CaptureBrowserScroll();
        if (!keepCount || displayedBrowserScroll != next) shown = Math.Max(PageSize, next.ShownItems);
        displayedBrowserScroll = next;
    }

    void RestoreBrowserScroll()
    {
        CancelBrowserScrollRestore();
        if (displayedBrowserScroll == null) return;
        foreach (var (key, offset) in displayedBrowserScroll.Offsets) pendingBrowserScroll.Add(key, offset);
        resetUnknownScrollOffsets = true;
        QueueBrowserScrollRestore();
    }

    void QueueBrowserScrollRestore()
    {
        if (!IsLoaded || shuttingDown || browserScrollRestore != null ||
            (!resetUnknownScrollOffsets && pendingBrowserScroll.Count == 0)) return;
        browserScrollRestore = Dispatcher.BeginInvoke(ApplyBrowserScroll, DispatcherPriority.Loaded);
    }

    void ApplyBrowserScroll()
    {
        browserScrollRestore = null;
        var reset = resetUnknownScrollOffsets;
        resetUnknownScrollOffsets = false;
        foreach (var (key, viewer) in BrowserScrollViewers())
        {
            if (!pendingBrowserScroll.TryGetValue(key, out var offset) && !reset) continue;
            var horizontal = Math.Min(offset.Horizontal, viewer.ScrollableWidth);
            var vertical = Math.Min(offset.Vertical, viewer.ScrollableHeight);
            var horizontalReached = Math.Abs(viewer.HorizontalOffset - horizontal) < .1;
            var verticalReached = Math.Abs(viewer.VerticalOffset - vertical) < .1;
            if (!horizontalReached) viewer.ScrollToHorizontalOffset(horizontal);
            if (!verticalReached) viewer.ScrollToVerticalOffset(vertical);
            if (horizontalReached && verticalReached &&
                Math.Abs(offset.Horizontal - horizontal) < .1 && Math.Abs(offset.Vertical - vertical) < .1)
                pendingBrowserScroll.Remove(key);
            else pendingBrowserScroll[key] = offset;
        }
    }

    void CancelBrowserScrollRestore()
    {
        browserScrollRestore?.Abort();
        browserScrollRestore = null;
        pendingBrowserScroll.Clear();
        resetUnknownScrollOffsets = false;
    }

    IEnumerable<(string Key, ScrollViewer Viewer)> BrowserScrollViewers()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var mainPage = scroll.Visibility == Visibility.Visible;
        if (mainPage) yield return ("main", scroll);
        var content = mainPage ? scroll.Content : windowsLocationContent.Content;
        if (content is not DependencyObject page) yield break;
        foreach (var viewer in FindBrowserContentScrollers(page))
        {
            var owner = viewer.TemplatedParent as FrameworkElement ?? viewer;
            var name = AutomationProperties.GetAutomationId(owner);
            if (string.IsNullOrEmpty(name)) name = AutomationProperties.GetName(owner);
            if (string.IsNullOrEmpty(name)) name = owner.Name;
            var role = owner.GetType().Name + "\0" + name;
            var index = counts.GetValueOrDefault(role);
            counts[role] = index + 1;
            yield return (role + "\0" + index, viewer);
        }
    }

    static IEnumerable<ScrollViewer> FindBrowserContentScrollers(DependencyObject element)
    {
        if (element is FrameworkElement { Visibility: not Visibility.Visible }) yield break;
        // Rows and tile artwork share the main viewer. Only sibling panels can own additional scroll state.
        if (element is Panel panel && ReferenceEquals(panel.Tag, fileItemsPanel)) yield break;
        if (element is ScrollViewer viewer) yield return viewer;
        if (element is TabControl { SelectedContent: DependencyObject selected })
        {
            foreach (var nested in FindBrowserContentScrollers(selected)) yield return nested;
            yield break;
        }
        if (element is ItemsControl control)
        {
            // Walk the scrolling template, never the realized rows or transient menus inside it.
            if (control is ListBox or TreeView or DataGrid && FindItemsViewport(control, control) is { } viewport)
                yield return viewport;
            yield break;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
            foreach (var nested in FindBrowserContentScrollers(child)) yield return nested;
    }

    static ScrollViewer? FindItemsViewport(DependencyObject current, ItemsControl owner)
    {
        if (current is ScrollViewer viewer && viewer.TemplatedParent == owner) return viewer;
        if (current is not Visual) return null;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(current); ++i)
            if (FindItemsViewport(VisualTreeHelper.GetChild(current, i), owner) is { } found) return found;
        return null;
    }
}
