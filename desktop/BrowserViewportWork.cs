using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    const int ViewportWorkLimit = 6;
    sealed record ViewportRequest(FrameworkElement Element, ScrollViewer Viewport, PickerListBox? Picker, Func<Task> Load);
    readonly Queue<ViewportRequest> viewportWork = new();
    readonly List<ViewportRequest> outsideViewport = [];
    DispatcherOperation? viewportWorkDispatch;
    ScrollViewer? sidebarViewport;
    int viewportWorkActive;
    string? captureWorkFailure;

    void InitializeViewportWork()
    {
        scroll.ScrollChanged += ViewportScrolled;
        scroll.SizeChanged += (_, _) => ViewportChanged();
        scroll.IsVisibleChanged += (_, _) => ViewportChanged();
        preview.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(ViewportScrolled));
        preview.SizeChanged += (_, _) => ViewportChanged();
    }

    // Navigation panel icons load when they scroll into the panel's own view, like file icons do in the file area.
    void TrackSidebarViewport(ScrollViewer viewer)
    {
        sidebarViewport = viewer;
        viewer.ScrollChanged += (_, args) => { if (args.VerticalChange != 0 || args.ViewportHeightChange != 0) ViewportChanged(); };
        viewer.SizeChanged += (_, _) => ViewportChanged();
        viewer.IsVisibleChanged += (_, _) => ViewportChanged();
    }

    void ViewportScrolled(object sender, ScrollChangedEventArgs args)
    {
        if (args.VerticalChange != 0 || args.HorizontalChange != 0) DeferFolderScans();
        ViewportChanged();
    }

    void LoadItemInViewport(FrameworkElement element, Func<Task> load)
    {
        if (element.IsLoaded) Enqueue();
        else element.Loaded += FirstLoad;

        void FirstLoad(object sender, RoutedEventArgs args)
        {
            element.Loaded -= FirstLoad;
            Enqueue();
        }

        void Enqueue()
        {
            var (picker, viewport) = FindWorkViewport(element);
            viewportWork.Enqueue(new(element, viewport ?? scroll, picker, load));
            ScheduleViewportWork();
        }
    }

    void ClearViewportWork()
    {
        viewportWorkDispatch?.Abort();
        viewportWorkDispatch = null;
        DiscardViewportWork(work => work.Picker == null && (work.Viewport == scroll || !work.Element.IsLoaded));
        ScheduleViewportWork();
    }

    void ClearPickerViewportWork(PickerListBox picker)
    {
        DiscardViewportWork(work => work.Picker == picker);
        if (viewportWork.Count != 0) return;
        viewportWorkDispatch?.Abort();
        viewportWorkDispatch = null;
    }

    void DiscardViewportWork(Predicate<ViewportRequest> discard)
    {
        outsideViewport.RemoveAll(discard);
        for (int remaining = viewportWork.Count; remaining > 0; remaining--)
        {
            var request = viewportWork.Dequeue();
            if (!discard(request)) viewportWork.Enqueue(request);
        }
    }

    void ViewportChanged()
    {
        foreach (var work in outsideViewport) viewportWork.Enqueue(work);
        outsideViewport.Clear();
        ScheduleViewportWork();
    }

    (PickerListBox? Picker, ScrollViewer? Viewport) FindWorkViewport(FrameworkElement element)
    {
        ScrollViewer? viewport = null;
        for (DependencyObject? candidate = element; candidate != null; candidate = VisualTreeHelper.GetParent(candidate))
        {
            if (candidate is PickerListBox picker && viewport != null) return (picker, viewport);
            if (candidate == preview)
                return (null, viewport ?? previewBorder?.Child as ScrollViewer);
            // The folder tree has its own inner scroll viewer; the panel's viewer is the one that moves.
            if (candidate == sidebarViewport) return (null, sidebarViewport);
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
        int remaining = 32;
        while (remaining-- > 0 && viewportWorkActive < ViewportWorkLimit && viewportWork.TryDequeue(out var work))
        {
            if (!work.Element.IsLoaded) continue;
            if (!ItemIntersectsViewport(work.Element, work.Viewport))
            {
                outsideViewport.Add(work);
                continue;
            }
            viewportWorkActive++;
            _ = CompleteViewportWork(work.Load);
        }
        ScheduleViewportWork();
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
        catch (Exception error) when (visualTest)
        {
            // Only method/type names are included; exception messages may contain filesystem paths.
            var cause = error.GetBaseException();
            var method = new System.Diagnostics.StackTrace(cause, false).GetFrames()?
                .Select(frame => frame.GetMethod()).FirstOrDefault(frame => frame?.DeclaringType?.Namespace == "Fylr");
            captureWorkFailure ??= $"{cause.GetType().Name} at {method?.DeclaringType?.Name}.{method?.Name}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException) { }
        finally
        {
            viewportWorkActive--;
            ScheduleViewportWork();
        }
    }
}
