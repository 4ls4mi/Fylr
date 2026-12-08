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
        internal static readonly ControlTemplate RowTemplate = CreateRowTemplate();
        readonly Func<FileEntry, string, bool, Border> createTile;
        string layout = "";
        bool drives;

        internal PickerListBox(Func<FileEntry, string, bool, Border> createTile) => this.createTile = createTile;

        internal void SetView(string view, bool showDrives, bool wider)
        {
            if (layout == view && drives == showDrives) return;
            layout = view;
            drives = showDrives;
            var rows = view is "List" or "Details" or "Content";
            var panel = new FrameworkElementFactory(rows ? typeof(VirtualizingStackPanel) :
                showDrives && LargerDriveCardLayout(view) != null ? typeof(DriveCardWrapPanel) : typeof(WrapPanel));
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
            row.ShowTile(createTile(entry, layout, drives));
            row.ToolTip = entry.Path;
            AutomationProperties.SetName(row, entry.Name);
            AutomationProperties.SetItemStatus(row, entry.Hidden ? "Hidden" : "");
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

        internal void ShowTile(Border value)
        {
            tile = value;
            Content = value;
            Paint();
        }

        internal void CapDriveTileWidth(double width)
        {
            if (tile is DriveCapacityCard card) CapDriveCardWidth(card, width - Margin.Left - Margin.Right);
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
