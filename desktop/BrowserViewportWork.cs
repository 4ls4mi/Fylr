using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    const int ViewportWorkLimit = 6;
    readonly List<(FrameworkElement Element, ScrollViewer Viewport, PickerListBox? Picker, Func<Task> Load)> viewportWork = [];
    DispatcherOperation? viewportWorkDispatch;
    int viewportWorkActive;

    void InitializeViewportWork()
    {
        scroll.ScrollChanged += (_, _) => ScheduleViewportWork();
        scroll.SizeChanged += (_, _) => ScheduleViewportWork();
        scroll.IsVisibleChanged += (_, _) => ScheduleViewportWork();
        preview.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => ScheduleViewportWork()));
        preview.SizeChanged += (_, _) => ScheduleViewportWork();
    }

    void LoadItemInViewport(FrameworkElement element, Func<Task> load)
    {
        RoutedEventHandler? firstLoad = null;
        firstLoad = (_, _) =>
        {
            element.Loaded -= firstLoad;
            var (picker, viewport) = FindWorkViewport(element);
            viewportWork.Add((element, viewport ?? scroll, picker, load));
            ScheduleViewportWork();
        };
        element.Loaded += firstLoad;
    }

    void ClearViewportWork()
    {
        viewportWorkDispatch?.Abort();
        viewportWorkDispatch = null;
        viewportWork.RemoveAll(work => work.Picker == null && (work.Viewport == scroll || !work.Element.IsLoaded));
        ScheduleViewportWork();
    }

    void ClearPickerViewportWork(PickerListBox picker)
    {
        viewportWork.RemoveAll(work => work.Picker == picker);
        if (viewportWork.Count != 0) return;
        viewportWorkDispatch?.Abort();
        viewportWorkDispatch = null;
    }

    (PickerListBox? Picker, ScrollViewer? Viewport) FindWorkViewport(FrameworkElement element)
    {
        ScrollViewer? viewport = null;
        for (DependencyObject? candidate = element; candidate != null; candidate = VisualTreeHelper.GetParent(candidate))
        {
            if (candidate is PickerListBox picker && viewport != null) return (picker, viewport);
            if (candidate == preview)
                return (null, viewport ?? previewBorder?.Child as ScrollViewer);
            if (candidate is ScrollViewer scrolling) viewport ??= scrolling;
        }
        return (null, null);
    }

    void ScheduleViewportWork()
    {
        if (viewportWork.Count == 0 || viewportWorkActive >= ViewportWorkLimit || viewportWorkDispatch != null || shuttingDown) return;
        viewportWorkDispatch = Dispatcher.BeginInvoke(DrainViewportWork, DispatcherPriority.Background);
    }

    void DrainViewportWork()
    {
        viewportWorkDispatch = null;
        if (shuttingDown) return;
        for (var index = 0; index < viewportWork.Count && viewportWorkActive < ViewportWorkLimit;)
        {
            var (element, viewport, _, load) = viewportWork[index];
            if (!element.IsLoaded)
            {
                viewportWork.RemoveAt(index);
                continue;
            }
            if (!ItemIntersectsViewport(element, viewport)) { index++; continue; }
            viewportWork.RemoveAt(index);
            viewportWorkActive++;
            _ = CompleteViewportWork(load);
        }
    }

    static bool ItemIntersectsViewport(FrameworkElement element, ScrollViewer viewport)
    {
        if (!viewport.IsVisible || viewport.ActualWidth <= 0 || viewport.ActualHeight <= 0) return false;
        var bounds = new Rect(-36, -84, viewport.ActualWidth + 72, viewport.ActualHeight + 168);
        for (DependencyObject? candidate = element; candidate != null && candidate != viewport;)
        {
            if (candidate is FrameworkElement anchor && anchor.IsVisible && anchor.ActualWidth > 0 && anchor.ActualHeight > 0)
                return viewport.IsAncestorOf(anchor) &&
                    anchor.TransformToAncestor(viewport).TransformBounds(new Rect(anchor.RenderSize)).IntersectsWith(bounds);
            candidate = VisualTreeHelper.GetParent(candidate);
        }
        return false;
    }

    async Task CompleteViewportWork(Func<Task> load)
    {
        try { await load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException) { }
        finally
        {
            viewportWorkActive--;
            ScheduleViewportWork();
        }
    }
}
