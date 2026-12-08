using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    class MarqueeListBox : ListBox
    {
        const double ScrollIntervalMillis = 35;
        Point? dragOrigin;
        bool marqueeDragging, takingMarqueeCapture;
        HashSet<object> dragBaseline = [];
        readonly Dictionary<object, Rect> dragBounds = [];
        ModifierKeys dragModifiers;
        SelectionAdorner? marquee;
        DispatcherTimer? marqueeTimer;
        ScrollViewer? dragScroll;
        ScrollContentPresenter? dragViewport;
        Panel? dragPanel;

        protected MarqueeListBox() => Unloaded += (_, _) => EndMarquee();

        protected virtual bool CanStartMarqueeOnItem => false;
        protected virtual void ReplaceOffscreenSelection() { }

        internal void EndMarquee() => EndMarquee(false);

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonDown(e);
            if (e.Handled || e.ClickCount != 1 || SelectionMode == SelectionMode.Single ||
                e.OriginalSource is not DependencyObject source) return;
            var overItem = ItemsControl.ContainerFromElement(this, source) is ListBoxItem;
            if (overItem && !CanStartMarqueeOnItem) return;
            for (var current = source; current != null && current != this; current = SelectionParent(current))
                if (current is ScrollBar or ButtonBase or TextBoxBase) return;
            var scroll = FindScroll(this);
            if (scroll == null || FileViewport(scroll) is not { } viewport ||
                !new Rect(viewport.RenderSize).Contains(e.GetPosition(viewport))) return;
            EndMarquee();
            dragScroll = scroll;
            dragViewport = viewport;
            var point = e.GetPosition(viewport);
            dragOrigin = new Point(point.X, point.Y + scroll.VerticalOffset);
            dragBaseline = SelectedItems.Cast<object>().ToHashSet();
            dragModifiers = Keyboard.Modifiers & SelectionModifiers;
            if (dragModifiers == ModifierKeys.None) ReplaceOffscreenSelection();
            // A normal item press still goes to ListBox so Ctrl/Shift clicks retain native range selection.
            if (overItem) return;
            if (!CaptureMarquee()) { EndMarquee(); return; }
            Focus();
            if (dragModifiers == ModifierKeys.None) SelectedItems.Clear();
            e.Handled = true;
        }

        protected override void OnPreviewMouseMove(MouseEventArgs e)
        {
            base.OnPreviewMouseMove(e);
            if (dragOrigin is not Point origin || dragScroll == null || dragViewport == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { EndMarquee(); return; }
            var point = e.GetPosition(dragViewport);
            if (!marqueeDragging && Math.Abs(point.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(point.Y + dragScroll.VerticalOffset - origin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            if (!marqueeDragging)
            {
                if (!CaptureMarquee()) { EndMarquee(); return; }
                marqueeDragging = true;
                var layer = AdornerLayer.GetAdornerLayer(dragViewport);
                if (layer != null) { marquee = new SelectionAdorner(dragViewport); layer.Add(marquee); }
                marqueeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ScrollIntervalMillis) };
                marqueeTimer.Tick += ScrollMarquee;
                marqueeTimer.Start();
            }
            UpdateMarquee(point);
            e.Handled = true;
        }

        bool CaptureMarquee()
        {
            if (dragViewport == null) return false;
            if (dragViewport.IsMouseCaptured) return true;
            takingMarqueeCapture = true;
            try { return Mouse.Capture(dragViewport, CaptureMode.SubTree); }
            finally { takingMarqueeCapture = false; }
        }

        void ScrollMarquee(object? sender, EventArgs args)
        {
            if (Mouse.LeftButton != MouseButtonState.Pressed || dragViewport == null || dragScroll == null)
            { EndMarquee(); return; }
            var point = Mouse.GetPosition(dragViewport);
            var offset = AutoScrollOffset(dragScroll.VerticalOffset, dragScroll.ScrollableHeight,
                point.Y, dragViewport.ActualHeight);
            if (Math.Abs(offset - dragScroll.VerticalOffset) > .1) dragScroll.ScrollToVerticalOffset(offset);
            UpdateMarquee(point);
        }

        void UpdateMarquee(Point point)
        {
            if (dragOrigin is not Point origin || dragScroll == null || dragViewport == null) return;
            point.X = Math.Clamp(point.X, 0, dragViewport.ActualWidth);
            point.Y = Math.Clamp(point.Y, 0, dragViewport.ActualHeight);
            var offset = dragScroll.VerticalOffset;
            var rectangle = new Rect(origin, new Point(point.X, point.Y + offset));
            if (marquee != null)
            {
                marquee.Rectangle = new Rect(new Point(origin.X, origin.Y - offset), point);
                marquee.InvalidateVisual();
            }

            // Record realized bounds in content coordinates so autoscrolling can select and deselect
            // items after their containers are recycled. Never walk the full items collection per move.
            dragPanel ??= FindItemsPanel(dragViewport);
            if (dragPanel == null) return;
            var childCount = VisualTreeHelper.GetChildrenCount(dragPanel);
            for (var index = 0; index < childCount; index++)
            {
                if (VisualTreeHelper.GetChild(dragPanel, index) is not ListBoxItem container ||
                    !container.IsVisible || !container.IsArrangeValid) continue;
                var item = ItemContainerGenerator.ItemFromContainer(container);
                if (item == DependencyProperty.UnsetValue) continue;
                var bounds = container.TransformToAncestor(dragViewport).TransformBounds(new Rect(container.RenderSize));
                bounds.Offset(0, offset);
                dragBounds[item] = bounds;
            }
            ApplyMarqueeSelection(ChooseMarqueeItems(rectangle, dragBounds, dragBaseline, dragModifiers));
        }

        static HashSet<object> ChooseMarqueeItems(Rect rectangle, Dictionary<object, Rect> bounds, HashSet<object> baseline,
            ModifierKeys modifiers)
        {
            var chosen = modifiers == ModifierKeys.None ? [] : new HashSet<object>(baseline);
            foreach (var (item, itemBounds) in bounds)
            {
                if (!rectangle.IntersectsWith(itemBounds)) continue;
                if ((modifiers & ModifierKeys.Control) == 0 || !baseline.Contains(item)) chosen.Add(item);
                else chosen.Remove(item);
            }
            return chosen;
        }

        void ApplyMarqueeSelection(HashSet<object> chosen)
        {
            if (chosen.Count == SelectedItems.Count && SelectedItems.Cast<object>().All(chosen.Contains)) return;
            SetSelectedItems(chosen);
        }

        protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonUp(e);
            if (dragOrigin == null) return;
            var consumed = marqueeDragging || dragViewport?.IsMouseCaptured == true;
            if (marqueeDragging && dragViewport != null) UpdateMarquee(e.GetPosition(dragViewport));
            EndMarquee();
            e.Handled |= consumed;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (!takingMarqueeCapture && (ReferenceEquals(e.OriginalSource, this) ||
                ReferenceEquals(e.OriginalSource, dragViewport))) EndMarquee();
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && dragOrigin != null)
            {
                EndMarquee(true);
                e.Handled = true;
                return;
            }
            base.OnPreviewKeyDown(e);
        }

        void EndMarquee(bool restore)
        {
            if (dragOrigin == null) return;
            dragOrigin = null;
            marqueeDragging = false;
            marqueeTimer?.Stop();
            marqueeTimer = null;
            if (marquee != null && dragViewport != null) AdornerLayer.GetAdornerLayer(dragViewport)?.Remove(marquee);
            marquee = null;
            if (restore) ApplyMarqueeSelection(dragBaseline);
            dragBounds.Clear();
            dragBaseline = [];
            var viewport = dragViewport;
            dragScroll = null;
            dragViewport = null;
            dragPanel = null;
            if (viewport?.IsMouseCaptured == true) viewport.ReleaseMouseCapture();
        }

        static ScrollViewer? FindScroll(DependencyObject parent)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                var child = VisualTreeHelper.GetChild(parent, index);
                if (child is ScrollViewer scroll) return scroll;
                if (FindScroll(child) is { } found) return found;
            }
            return null;
        }

        static Panel? FindItemsPanel(DependencyObject parent)
        {
            if (parent is Panel { IsItemsHost: true } panel) return panel;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
                if (FindItemsPanel(VisualTreeHelper.GetChild(parent, index)) is { } found) return found;
            return null;
        }

        sealed class SelectionAdorner : Adorner
        {
            internal Rect Rectangle;
            internal SelectionAdorner(UIElement owner) : base(owner) => IsHitTestVisible = false;
            protected override void OnRender(DrawingContext dc)
            {
                dc.PushClip(new RectangleGeometry(new Rect(AdornedElement.RenderSize)));
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(60, 90, 180, 255)),
                    new Pen(SystemParameters.HighContrast ? SystemColors.HighlightBrush :
                        new SolidColorBrush(Color.FromRgb(135, 210, 255)), 2), Rectangle);
                dc.Pop();
            }
        }
    }
}
