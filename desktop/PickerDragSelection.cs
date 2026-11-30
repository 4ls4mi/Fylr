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
    sealed partial class PickerListBox
    {
        Point? dragOrigin;
        double dragOffset;
        bool marqueeDragging;
        HashSet<object> dragBaseline = [];
        ModifierKeys dragModifiers;
        SelectionAdorner? marquee;
        DispatcherTimer? marqueeTimer;
        ScrollViewer? dragScroll;

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonDown(e);
            if (e.ClickCount != 1 || SelectionMode == SelectionMode.Single ||
                e.OriginalSource is not DependencyObject source) return;
            if (ItemsControl.ContainerFromElement(this, source) is ListBoxItem) return;
            for (var current = source; current != null && current != this; current = SelectionParent(current))
                if (current is ScrollBar or ButtonBase or TextBoxBase) return;
            dragScroll = FindScroll(this);
            if (dragScroll == null) return;
            // Pixel offsets let the rectangle and autoscroll share the same coordinate space.
            dragOrigin = e.GetPosition(this);
            dragOffset = dragScroll.VerticalOffset;
            dragBaseline = SelectedItems.Cast<object>().ToHashSet();
            dragModifiers = Keyboard.Modifiers & SelectionModifiers;
            if (!CaptureMouse()) { dragOrigin = null; return; }
            Focus();
            if (dragModifiers == ModifierKeys.None) SelectedItems.Clear();
            e.Handled = true;
        }

        protected override void OnPreviewMouseMove(MouseEventArgs e)
        {
            base.OnPreviewMouseMove(e);
            if (dragOrigin is not Point origin) return;
            if (e.LeftButton != MouseButtonState.Pressed) { EndMarquee(); return; }
            var point = e.GetPosition(this);
            if (!marqueeDragging && Math.Abs(point.X-origin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(point.Y-origin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            if (!marqueeDragging)
            {
                marqueeDragging = true;
                var layer = AdornerLayer.GetAdornerLayer(this);
                if (layer != null) { marquee = new SelectionAdorner(this); layer.Add(marquee); }
                marqueeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
                marqueeTimer.Tick += (_, _) =>
                {
                    if (Mouse.LeftButton != MouseButtonState.Pressed) { EndMarquee(); return; }
                    var cursor = Mouse.GetPosition(this);
                    if (dragScroll != null)
                    {
                        if (cursor.Y < 24) dragScroll.ScrollToVerticalOffset(dragScroll.VerticalOffset - 18);
                        else if (cursor.Y > ActualHeight-24) dragScroll.ScrollToVerticalOffset(dragScroll.VerticalOffset + 18);
                    }
                    UpdateMarquee(cursor);
                };
                marqueeTimer.Start();
            }
            UpdateMarquee(point);
            e.Handled = true;
        }

        void UpdateMarquee(Point point)
        {
            if (dragOrigin is not Point origin || dragScroll == null) return;
            origin.Y -= dragScroll.VerticalOffset - dragOffset;
            var rectangle = new Rect(origin, point);
            if (marquee != null) { marquee.Rectangle = rectangle; marquee.InvalidateVisual(); }
            var chosen = new HashSet<object>(dragModifiers == ModifierKeys.None ? [] : dragBaseline);
            // Preserve previously intersected offscreen items while autoscrolling.
            foreach (var selected in SelectedItems.Cast<object>())
                if (ItemContainerGenerator.ContainerFromItem(selected) == null) chosen.Add(selected);
            for (var index = 0; index < Items.Count; index++)
            {
                if (ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem row || !row.IsVisible) continue;
                var bounds = row.TransformToAncestor(this).TransformBounds(new Rect(row.RenderSize));
                var hit = rectangle.IntersectsWith(bounds);
                var item = Items[index];
                if (dragModifiers.HasFlag(ModifierKeys.Control))
                {
                    if (hit != dragBaseline.Contains(item)) chosen.Add(item); else chosen.Remove(item);
                }
                else if (hit) chosen.Add(item);
            }
            foreach (var item in SelectedItems.Cast<object>().Where(item => !chosen.Contains(item)).ToArray()) SelectedItems.Remove(item);
            foreach (var item in chosen) if (!SelectedItems.Contains(item)) SelectedItems.Add(item);
        }

        protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonUp(e);
            if (dragOrigin == null) return;
            if (marqueeDragging) UpdateMarquee(e.GetPosition(this));
            EndMarquee();
            e.Handled = true;
        }
        protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); EndMarquee(); }
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && dragOrigin != null)
            {
                SelectedItems.Clear();
                foreach (var item in dragBaseline) SelectedItems.Add(item);
                EndMarquee(); e.Handled = true; return;
            }
            base.OnPreviewKeyDown(e);
        }
        void EndMarquee()
        {
            dragOrigin = null; marqueeDragging = false;
            marqueeTimer?.Stop(); marqueeTimer = null;
            if (marquee != null) AdornerLayer.GetAdornerLayer(this)?.Remove(marquee);
            marquee = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
        }
        static ScrollViewer? FindScroll(DependencyObject parent)
        {
            for (var i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child=VisualTreeHelper.GetChild(parent,i);
                if (child is ScrollViewer scroll) return scroll;
                if (FindScroll(child) is { } found) return found;
            }
            return null;
        }
        sealed class SelectionAdorner : Adorner
        {
            internal Rect Rectangle;
            internal SelectionAdorner(UIElement owner) : base(owner) { IsHitTestVisible=false; }
            protected override void OnRender(DrawingContext dc)
            {
                dc.PushClip(new RectangleGeometry(new Rect(AdornedElement.RenderSize)));
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(60,90,180,255)),
                    new Pen(SystemParameters.HighContrast ? SystemColors.HighlightBrush : new SolidColorBrush(Color.FromRgb(135,210,255)), 2), Rectangle);
                dc.Pop();
            }
        }
    }
}
