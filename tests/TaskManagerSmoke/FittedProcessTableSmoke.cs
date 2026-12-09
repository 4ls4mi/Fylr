using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

static partial class Program
{
    static void CheckFittedProcessTable(Type pageType, object sourcePage, Window window, Application application)
    {
        var prefs = window.GetType().GetField("prefs", I)!.GetValue(window)!;
        var widthsProp = prefs.GetType().GetProperty("TaskManagerColumnWidths")!;
        var viewProp = prefs.GetType().GetProperty("TaskManagerProcessView")!;
        var originalWidths = widthsProp.GetValue(prefs);
        var originalView = viewProp.GetValue(prefs);
        var legacy = new Dictionary<string, double> { ["process"] = 1400, ["pid"] = 1300, ["download"] = 1600 };
        widthsProp.SetValue(prefs, new Dictionary<string, Dictionary<string, double>> { ["Processes"] = legacy });
        var typography = T("AppTypography").GetMethod("Apply", S)!;
        try
        {
            CheckAtScale(100);
            CheckAtScale(125);
        }
        finally
        {
            widthsProp.SetValue(prefs, originalWidths);
            viewProp.SetValue(prefs, originalView);
            typography.Invoke(null, [100, application.Resources]);
        }

        void CheckAtScale(int scale)
        {
            typography.Invoke(null, [scale, application.Resources]);
            var page = Activator.CreateInstance(pageType, window)!;
            var system = pageType.GetField("sys", I)!;
            system.SetValue(page, system.GetValue(sourcePage));
            var processes = (IList)pageType.GetField("procs", I)!.GetValue(page)!;
            var process = T("TaskProcess");
            var moment = DateTime.Now;
            for (var index = 0; index < 140; index++)
            {
                var item = Activator.CreateInstance(process)!;
                process.GetField("Pid")!.SetValue(item, 1000 + index);
                process.GetField("ParentPid")!.SetValue(item, index == 0 ? 0 : 1000 + (index - 1) / 2);
                process.GetField("Started")!.SetValue(item, moment.AddSeconds(index));
                process.GetField("Name")!.SetValue(item, $"test{index}.exe");
                process.GetField("Description")!.SetValue(item, $"Synthetic process with a long name {index}");
                process.GetField("Group")!.SetValue(item, "Apps");
                process.GetField("GroupKey")!.SetValue(item, $"app:{index}");
                process.GetField("Cpu")!.SetValue(item, 2d);
                process.GetField("PrivateBytes")!.SetValue(item, 224_000_000L);
                process.GetField("ReadBytesPerSecond")!.SetValue(item, 1024d);
                process.GetField("DownloadBytesPerSecond")!.SetValue(item, 233_000d);
                process.GetField("UploadBytesPerSecond")!.SetValue(item, 22_000d);
                processes.Add(item);
            }
            pageType.GetMethod("Select", I)!.Invoke(page, ["Processes", false]);
            var content = (ContentControl)pageType.GetField("body", I)!.GetValue(page)!;
            var dashboard = (FrameworkElement)content.Content;
            var table = pageType.GetField("processTable", I)!.GetValue(page)!;
            var tableType = table.GetType();
            var root = (Grid)tableType.GetField("Root", I)!.GetValue(table)!;
            var header = (Grid)tableType.GetField("header", I)!.GetValue(table)!;
            var body = (ListBox)tableType.GetField("body", I)!.GetValue(table)!;
            var viewport = Tree(dashboard).OfType<ScrollViewer>().Single(scroll => ReferenceEquals(scroll.Content, root));
            var inspector = Tree(dashboard).OfType<GroupBox>().Single(box => AutomationProperties.GetAutomationId(box) == "FylrTaskManagerInspector");
            var views = (IDictionary)tableType.GetField("views", I)!.GetValue(table)!;
            var headerCells = header.Children.OfType<Border>().Where(border => border.Child is StackPanel).ToArray();
            var headerLabels = headerCells.Select(border => (TextBlock)((StackPanel)border.Child).Children[0]).ToArray();

            foreach (var filter in new[] { "Apps", "Process tree", "List" })
            {
                viewProp.SetValue(prefs, filter);
                pageType.GetMethod("RefreshProcesses", I)!.Invoke(page, null);
                Arrange(810);
                Check(Aligned() && Math.Abs(headerLabels[1].FontSize - 11d * scale / 100d) < .01,
                    $"{filter} headings and values align at {scale}% text size even with oversized saved widths (label size {headerLabels[1].FontSize})");
            }
            if (scale != 125) return;
            var vertical = (ScrollViewer)body.GetType().GetProperty("Scroller", I)!.GetValue(body)!;
            Check(vertical.ComputedVerticalScrollBarVisibility == Visibility.Visible && vertical.ScrollableHeight > 0 &&
                viewport.ComputedHorizontalScrollBarVisibility == Visibility.Collapsed && viewport.ScrollableWidth < .1,
                "Processes shows a vertical scroll bar and never a horizontal page scroll bar");
            Check(!Tree(dashboard).OfType<GridSplitter>().Any() && (inspector.ActualWidth is > 0 and <= 220 || inspector.Visibility == Visibility.Collapsed) &&
                AutomationProperties.GetName(headerLabels[8]) == "Download" && AutomationProperties.GetName(headerLabels[9]) == "Upload" &&
                headerLabels[8].ActualWidth > 0 && headerLabels[9].ActualWidth > 0,
                "network columns stay visible and accessible beside the fixed inspector");
            var grip = header.Children.OfType<Thumb>().Single(thumb => AutomationProperties.GetAutomationId(thumb) == "FylrTaskColumnResize_cpu");
            var before = header.ColumnDefinitions[2].ActualWidth;
            var panelWidth = root.ActualWidth;
            grip.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            grip.RaiseEvent(new DragDeltaEventArgs(23, 0) { RoutedEvent = Thumb.DragDeltaEvent });
            Arrange(810);
            Check(Aligned() && header.ColumnDefinitions[2].ActualWidth > before + 20 &&
                Math.Abs(root.ActualWidth - panelWidth) < .1 && !legacy.ContainsKey("cpu"),
                "dragging a divider redistributes in-panel widths with no drift or dragging the panel");
            grip.RaiseEvent(new DragCompletedEventArgs(23, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
            Check(Math.Abs(legacy["cpu"] - header.ColumnDefinitions[2].ActualWidth) < .1 && legacy["process"] == 1400,
                "column drag saves the new width without overwriting unrelated existing preferences");
            Arrange(460);
            Check(viewport.HorizontalScrollBarVisibility == ScrollBarVisibility.Hidden && viewport.ScrollableWidth > 0 &&
                Aligned(), "a very narrow viewport keeps the whole table available through hidden horizontal scrolling");

            bool Aligned()
            {
                if (views.Count == 0 || headerCells.Length != 10) return false;
                foreach (var view in views.Values.Cast<object>())
                {
                    var rowGrid = (Grid)view.GetType().GetField("Grid", I)!.GetValue(view)!;
                    var rowCells = (TextBlock[])view.GetType().GetField("Cells", I)!.GetValue(view)!;
                    for (var index = 0; index < headerCells.Length; index++)
                    {
                        var cell = (Border)rowGrid.Children[index];
                        if (Math.Abs(Left(headerCells[index]) - (Left(cell) - 1)) > .05 ||
                            Math.Abs(Right(headerCells[index]) - (Right(cell) + 1)) > .05 ||
                            (index > 0 && rowCells[index].Text.Length > 0 && Math.Abs(Right(headerLabels[index]) - Right(rowCells[index])) > .05))
                        {
                            Console.WriteLine($"Column {index}: header {Left(headerCells[index]):0.##}–{Right(headerCells[index]):0.##}, row {Left(cell):0.##}–{Right(cell):0.##}; text right {Right(headerLabels[index]):0.##}, {Right(rowCells[index]):0.##}");
                            return false;
                        }
                    }
                }
                return true;
            }

            double Left(FrameworkElement element) => element.TranslatePoint(new Point(0, 0), root).X;
            double Right(FrameworkElement element) => element.TranslatePoint(new Point(element.ActualWidth, 0), root).X;
            void Arrange(double width)
            {
                dashboard.Measure(new Size(width, 510));
                dashboard.Arrange(new Rect(0, 0, width, 510));
                dashboard.UpdateLayout();
            }
        }
    }

    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var descendant in Tree(child)) yield return descendant;
    }
}
