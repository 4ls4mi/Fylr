using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Fylr;

// "Fewer details": like the compact Windows Task Manager, a small window listing only the running apps,
// with End task and "More details" to return. The choice is remembered.
sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        const double CompactWidth = 400, CompactHeight = 460;
        DockPanel? compactView;
        TmTable? compactTable;
        Size? fullWindowSize;
        bool compact;

        Button FewerDetailsButton()
        {
            var button = w.Capsule("", "Fewer details", () => SetCompact(true));
            button.Padding = new Thickness(7, 2, 9, 2);
            button.Margin = new Thickness(0, 0, 10, 0);
            button.Background = System.Windows.Media.Brushes.Transparent;
            button.BorderBrush = System.Windows.Media.Brushes.Transparent;
            button.ToolTip = "Show only the running apps in a small window";
            AutomationProperties.SetAutomationId(button, "FylrTaskManagerFewerDetails");
            return button;
        }

        void SetCompact(bool on, bool remember = true)
        {
            if (remember && w.prefs.TaskManagerCompact != on) { w.prefs.TaskManagerCompact = on; w.Save(); }
            if (compact == on) return;
            compact = on;
            compactView ??= BuildCompactView();
            if (!Root.Children.Contains(compactView)) Root.Children.Add(compactView);
            foreach (UIElement child in Root.Children)
                child.Visibility = (child == compactView) == on ? Visibility.Visible : Visibility.Collapsed;
            Root.Margin = on ? new Thickness(8, 0, 8, 8) : new Thickness(10, 0, 10, 6);
            ResizeForCompact(on);
            Refresh();
        }

        void ResizeForCompact(bool on)
        {
            if (!w.standaloneTaskManager) return;
            if (on)
            {
                if (w.WindowState != WindowState.Normal) w.WindowState = WindowState.Normal;
                fullWindowSize = new Size(w.Width, w.Height);
                w.taskManagerCompactWindow = true;
                w.MinWidth = 320;
                w.MinHeight = 300;
                w.Width = CompactWidth;
                w.Height = CompactHeight;
            }
            else
            {
                var size = fullWindowSize ?? new Size(TaskManagerDefaultWidth, TaskManagerDefaultHeight);
                if (size.Width < 850 || size.Height < 560) size = new Size(TaskManagerDefaultWidth, TaskManagerDefaultHeight);
                w.MinWidth = 850;
                w.MinHeight = 560;
                w.Width = size.Width;
                w.Height = size.Height;
                w.taskManagerCompactWindow = false;
            }
        }

        DockPanel BuildCompactView()
        {
            var view = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            Grid.SetRowSpan(view, 4);
            AutomationProperties.SetAutomationId(view, "FylrTaskManagerCompact");

            var bar = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            DockPanel.SetDock(bar, Dock.Bottom);
            var more = w.Capsule("", "More details", () => SetCompact(false));
            more.Padding = new Thickness(7, 3, 9, 3);
            more.Background = System.Windows.Media.Brushes.Transparent;
            more.BorderBrush = System.Windows.Media.Brushes.Transparent;
            AutomationProperties.SetAutomationId(more, "FylrTaskManagerMoreDetails");
            var end = HeaderButton("", "End task", EndCompactSelection, primary: true);
            DockPanel.SetDock(end, Dock.Right);
            bar.Children.Add(end);
            bar.Children.Add(more);
            more.HorizontalAlignment = HorizontalAlignment.Left;
            view.Children.Add(bar);

            compactTable = NewTable();
            compactTable.Columns.AddRange(
            [
                new TmColumn { Id = "app", Header = "App", Width = 0, Sort = row => row.Sorts[0] },
                new TmColumn { Id = "cpu", Header = "CPU", Width = 56, Right = true, Heat = true, Sort = row => row.Sorts[1] },
                new TmColumn { Id = "memory", Header = "Memory", Width = 78, Right = true, Heat = true, Sort = row => row.Sorts[2] }
            ]);
            compactTable.SortColumn = 0;
            compactTable.BuildHeader();
            compactTable.SortChanged = Refresh;
            compactTable.Activated += row =>
            {
                if (row.Tag is TaskProcess[] members && members.FirstOrDefault(item => item.HasWindow) is { } app)
                    ChangeWindow(app, TaskWindowAction.Activate);
            };
            compactTable.MenuFor = row => row.Tag is TaskProcess[] ? ProcessMenu(row) : null;
            view.Children.Add(DashboardSurface(compactTable.Root));
            return view;
        }

        void RefreshCompact()
        {
            if (compactTable == null || sys == null) return;
            var memoryScale = Math.Max(1, sys.MemoryTotal * 0.08);
            var rows = procs.Where(item => item.Group == "Apps" && item.Pid != 0).GroupBy(item => item.GroupKey).Select(group =>
            {
                var members = group.ToArray();
                var lead = members.FirstOrDefault(item => item.HasWindow) ?? members.OrderByDescending(item => item.PrivateBytes).First();
                var name = ProcessLabel(lead) + (members.Any(item => item.NotResponding) ? " (Not responding)" : "");
                var cpu = members.Sum(item => item.Cpu);
                var memory = members.Sum(item => item.PrivateBytes);
                return new TmRow
                {
                    Key = "c:" + group.Key, Tag = members, IconPath = TaskIcons.For(lead), Tip = lead.Title ?? lead.Path ?? lead.Name,
                    Cells = [name, Percent(cpu), Megabytes(memory)],
                    Heat = [0, Math.Clamp(cpu / 40, 0, 1), Math.Clamp(memory / memoryScale, 0, 1)],
                    Sorts = [name, cpu, memory]
                };
            });
            var comparer = Comparer<IComparable>.Create(Compare);
            var column = compactTable.SortColumn;
            var ordered = compactTable.SortDescending ? rows.OrderByDescending(row => row.Sorts[column]!, comparer) : rows.OrderBy(row => row.Sorts[column]!, comparer);
            compactTable.SetRows(ordered.ThenBy(row => row.Key, StringComparer.Ordinal).ToList());
        }

        void EndCompactSelection()
        {
            if (compactTable?.SelectedRows.FirstOrDefault()?.Tag is not TaskProcess[] members)
            {
                w.Notify("Select an app first.");
                return;
            }
            EndTask(members, tree: false, confirmBatch: false);
        }
    }
}
