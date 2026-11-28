using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    const int ViewportWorkLimit = 6;
    readonly List<(FrameworkElement Element, Func<Task> Load)> viewportWork = [];
    DispatcherOperation? viewportWorkDispatch;
    int viewportWorkActive;

    void InitializeViewportWork()
    {
        scroll.ScrollChanged += (_, _) => ScheduleViewportWork();
        scroll.SizeChanged += (_, _) => ScheduleViewportWork();
        scroll.IsVisibleChanged += (_, _) => ScheduleViewportWork();
    }

    void LoadItemInViewport(FrameworkElement element, Func<Task> load)
    {
        RoutedEventHandler? firstLoad = null;
        firstLoad = (_, _) =>
        {
            element.Loaded -= firstLoad;
            viewportWork.Add((element, load));
            ScheduleViewportWork();
        };
        element.Loaded += firstLoad;
    }

    void ClearViewportWork()
    {
        viewportWorkDispatch?.Abort();
        viewportWorkDispatch = null;
        viewportWork.Clear();
    }

    void ScheduleViewportWork()
    {
        if (viewportWork.Count == 0 || viewportWorkActive >= ViewportWorkLimit || viewportWorkDispatch != null || shuttingDown) return;
        viewportWorkDispatch = Dispatcher.BeginInvoke(DrainViewportWork, DispatcherPriority.Background);
    }

    void DrainViewportWork()
    {
        viewportWorkDispatch = null;
        if (shuttingDown || scroll.ActualWidth <= 0 || scroll.ActualHeight <= 0) return;
        var viewport = new Rect(-36, -84, scroll.ActualWidth + 72, scroll.ActualHeight + 168);
        for (var index = 0; index < viewportWork.Count && viewportWorkActive < ViewportWorkLimit;)
        {
            var (element, load) = viewportWork[index];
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

    bool ItemIntersectsViewport(FrameworkElement element, Rect viewport)
    {
        for (DependencyObject? candidate = element; candidate != null && candidate != scroll;)
        {
            if (candidate is FrameworkElement anchor && anchor.IsVisible && anchor.ActualWidth > 0 && anchor.ActualHeight > 0)
                return scroll.IsAncestorOf(anchor) &&
                    anchor.TransformToAncestor(scroll).TransformBounds(new Rect(anchor.RenderSize)).IntersectsWith(viewport);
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
