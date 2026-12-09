using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

static partial class Program
{
    static void CheckTaskManagerTableControls(Type pageType, object page)
    {
        var tableType = T("TmTable");
        var rowType = T("TmRow");
        var columnType = T("TmColumn");
        var table = pageType.GetMethod("NewTable", I)!.Invoke(page, [true])!;
        var columns = (IList)tableType.GetProperty("Columns")!.GetValue(table)!;
        AddColumn("process", "Process", 0);
        AddColumn("cpu", "CPU", 58);
        var saved = new Dictionary<string, double> { ["cpu"] = 136 };
        var writes = 0;
        Action<string, double?> persist = (id, width) =>
        {
            writes++;
            if (width is { } value) saved[id] = value;
            else saved.Remove(id);
        };
        tableType.GetMethod("EnableColumnResize", I)!.Invoke(table, [saved, persist]);
        tableType.GetMethod("BuildHeader", I)!.Invoke(table, null);
        var views = (IDictionary)tableType.GetField("views", I)!.GetValue(table)!;
        var header = (Grid)tableType.GetField("header", I)!.GetValue(table)!;
        var rows = Array.CreateInstance(rowType, 1800);
        for (var i = 0; i < rows.Length; i++) rows.SetValue(MakeRow(i), i);
        var setRows = tableType.GetMethod("SetRows", I)!;
        setRows.Invoke(table, [rows]);

        var host = (FrameworkElement)tableType.GetMethod("BuildHorizontalScroller", I)!.Invoke(table, null)!;
        host.Measure(new Size(220, 245));
        host.Arrange(new Rect(0, 0, 220, 245));
        host.UpdateLayout();
        var body = (ListBox)tableType.GetField("body", I)!.GetValue(table)!;
        // Rows scroll on both axes in one viewer, so the vertical bar stays visible when the table is scrolled sideways.
        var vertical = (ScrollViewer)body.GetType().GetProperty("Scroller", I)!.GetValue(body)!;
        var horizontal = vertical;
        Check(body.Items.Count == 1800 && views.Count is > 0 and < 100 &&
            VirtualizingPanel.GetVirtualizationMode(body) == VirtualizationMode.Recycling,
            "a large table creates only visible row controls in a recycling viewport");
        Check(vertical.VerticalScrollBarVisibility == ScrollBarVisibility.Auto && vertical.ScrollableHeight > 0 &&
            horizontal.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto && horizontal.ScrollableWidth > 0,
            "the table exposes native scrollbars on both axes when the viewport is constrained");

        var first = views["0"]!;
        var rowGrid = (Grid)first.GetType().GetField("Grid", I)!.GetValue(first)!;
        var grip = header.Children.OfType<Thumb>().Single(element => AutomationProperties.GetAutomationId(element) == "FylrTaskColumnResize_cpu");
        Check(header.ColumnDefinitions[1].Width.Value == 136 && rowGrid.ColumnDefinitions[1].Width.Value == 136,
            "saved widths match the same column in the heading and realized rows");
        grip.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        grip.RaiseEvent(new DragDeltaEventArgs(37, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        Check(header.ColumnDefinitions[1].Width.Value == 173 && rowGrid.ColumnDefinitions[1].Width.Value == 173 && writes == 0,
            "dragging a column divider updates header and rows without writing preferences mid-drag");
        grip.RaiseEvent(new DragCompletedEventArgs(37, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        Check(saved["cpu"] == 173 && writes == 1, "a completed drag persists one width by its stable column ID");
        grip.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        grip.RaiseEvent(new DragDeltaEventArgs(-500, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        Check(header.ColumnDefinitions[1].Width.Value == 44, "column resize clamps to a usable minimum width");
        grip.RaiseEvent(new DragCompletedEventArgs(-500, 0, true) { RoutedEvent = Thumb.DragCompletedEvent });
        Check(header.ColumnDefinitions[1].Width.Value == 173 && saved["cpu"] == 173 && writes == 1,
            "canceling a drag restores the previous geometry and does not save");

        var fixture = new MenuFixture(rowType);
        var menuField = tableType.GetField("MenuFor", I)!;
        menuField.SetValue(table, typeof(MenuFixture).GetMethod("Create", I)!.CreateDelegate(menuField.FieldType, fixture));
        var prepare = tableType.GetMethod("PrepareContextMenu", I)!;
        var second = views["1"]!;
        var select = tableType.GetMethod("Select", I, null, [typeof(string), typeof(System.Windows.Input.ModifierKeys)], null)!;
        select.Invoke(table, ["0", System.Windows.Input.ModifierKeys.None]);
        select.Invoke(table, ["1", System.Windows.Input.ModifierKeys.Control]);
        var pointer = (ContextMenu)prepare.Invoke(table, [first, false])!;
        Check(fixture.Requests == 1 && fixture.LastKey == "0" && pointer.Placement == PlacementMode.MousePoint &&
            pointer.Items.Count == 1 && SelectedKeys().SequenceEqual(["0", "1"]),
            "the first pointer request prepares the clicked row menu and preserves selected peers");
        var keyboard = (ContextMenu)prepare.Invoke(table, [views["2"], true])!;
        Check(fixture.Requests == 2 && fixture.LastKey == "2" && keyboard.Placement == PlacementMode.Bottom &&
            SelectedKeys().SequenceEqual(["2"]),
            "keyboard menu placement anchors to the row and selects an unselected target");
        var compact = Array.CreateInstance(rowType, 1);
        compact.SetValue(MakeRow(1), 0);
        var press = tableType.GetField("contextPress", I)!;
        press.SetValue(table, second);
        setRows.Invoke(table, [compact]);
        Check(body.Items.Count == 1800, "a refresh waits while a row context gesture is in progress");
        press.SetValue(table, null);
        tableType.GetMethod("FlushDeferredRows", I)!.Invoke(table, null);
        Check(body.Items.Count == 1 && !SelectedKeys().Any(), "the latest refresh is applied after the gesture without stale selection");

        string[] SelectedKeys() => ((IEnumerable)tableType.GetProperty("SelectedRows", I)!.GetValue(table)!)
            .Cast<object>().Select(row => (string)rowType.GetField("Key")!.GetValue(row)!).ToArray();

        object MakeRow(int index)
        {
            var row = Activator.CreateInstance(rowType)!;
            rowType.GetField("Key")!.SetValue(row, index.ToString());
            rowType.GetField("Cells")!.SetValue(row, new[] { "Process " + index, "2.5%" });
            return row;
        }

        void AddColumn(string id, string label, double width)
        {
            var column = Activator.CreateInstance(columnType)!;
            columnType.GetField("Id")!.SetValue(column, id);
            columnType.GetField("Header")!.SetValue(column, label);
            columnType.GetField("Width")!.SetValue(column, width);
            columns.Add(column);
        }
    }

    sealed class MenuFixture(Type rowType)
    {
        public int Requests;
        public string? LastKey;

        public ContextMenu Create(object row)
        {
            Requests++;
            LastKey = (string)rowType.GetField("Key")!.GetValue(row)!;
            var menu = new ContextMenu();
            menu.Items.Add(new MenuItem { Header = "Fixture action" });
            return menu;
        }
    }
}
