using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed partial class PickerListBox : ListBox
    {
        static readonly ControlTemplate RowTemplate = CreateRowTemplate();
        readonly Func<FileEntry, string, bool, Border> createTile;
        string layout = "";
        bool drives;
        bool adaptive;

        internal PickerListBox(Func<FileEntry, string, bool, Border> createTile) => this.createTile = createTile;

        internal void SetView(string view, bool showDrives, bool wider)
        {
            if (layout == view && drives == showDrives) return;
            layout = view;
            drives = showDrives;
            adaptive = UsesArtworkTiles(view, showDrives);
            var rows = view is "List" or "Details" or "Content";
            var panel = new FrameworkElementFactory(adaptive ? typeof(AdaptiveTilePanel) : rows ? typeof(VirtualizingStackPanel) : typeof(WrapPanel));
            if (adaptive)
            {
                panel.SetValue(AdaptiveTilePanel.PreferredWidthProperty, FileTileDimensions(view, false).width);
                panel.SetValue(AdaptiveTilePanel.GapProperty, wider ? 12d : 7d);
                var width = FileTileDimensions(view, false).width;
                panel.SetValue(AdaptiveTilePanel.AspectRatioProperty, (width + 57) / width);
            }
            ItemsPanel = new ItemsPanelTemplate(panel);
            SetValue(ScrollViewer.CanContentScrollProperty, rows);
            SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
        }

        protected override DependencyObject GetContainerForItemOverride() => new PickerListItem { Template = RowTemplate };

        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            var row = (PickerListItem)element;
            var entry = (FileEntry)item;
            row.ShowTile(createTile(entry, layout, drives), adaptive);
            row.ToolTip = entry.Path;
            AutomationProperties.SetName(row, entry.Name);
        }

        static ControlTemplate CreateRowTemplate()
        {
            var surface = new FrameworkElementFactory(typeof(Border));
            surface.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            surface.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            return new ControlTemplate(typeof(PickerListItem)) { VisualTree = surface };
        }
    }

    sealed class PickerListItem : ListBoxItem
    {
        Border? tile;

        internal void ShowTile(Border value, bool adaptive)
        {
            tile = value;
            if (adaptive) value.Margin = new Thickness(0);
            Content = adaptive ? new Viewbox { Child = value, Stretch = Stretch.Uniform } : value;
            Paint();
        }

        void Paint()
        {
            if (tile != null) PaintSelectionState(tile, IsSelected, IsMouseOver);
        }

        protected override void OnSelected(RoutedEventArgs args) { base.OnSelected(args); Paint(); }
        protected override void OnUnselected(RoutedEventArgs args) { base.OnUnselected(args); Paint(); }
        protected override void OnMouseEnter(System.Windows.Input.MouseEventArgs args) { base.OnMouseEnter(args); Paint(); }
        protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs args) { base.OnMouseLeave(args); Paint(); }
    }
}
