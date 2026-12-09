using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        // Resource history views: one graph, every reading in its own lane, or a day-by-hour heatmap. A watched program
        // can replace the whole-machine reading.
        string timelineView = "Graph";
        string? timelineProgram;   // a watched program's path (lowercase), or null for the whole PC
        StackPanel? timelineLanes;
        TaskHistoryHeatmap? timelineHeatmap;
        readonly List<TaskHistoryGraph> laneGraphs = [];

        void BuildHistoryViews(WrapPanel controls, DockPanel root)
        {
            var view = new ComboBox { ItemsSource = new[] { "Graph", "All lanes", "Heatmap" }, SelectedIndex = 0, MinWidth = 120, Margin = new Thickness(8, 0, 0, 0) };
            view.Style = (Style)w.FindResource("FylrSettingsComboBox");
            System.Windows.Automation.AutomationProperties.SetName(view, "Resource history view");
            view.SelectionChanged += (_, _) =>
            {
                timelineView = view.SelectedItem as string ?? "Graph";
                if (timelineView == "Heatmap" && timelineRange < TaskHistoryStore.Retention) { timelineRange = TaskHistoryStore.Retention; _ = LoadResourceHistory(); }
                PaintResourceHistory();
            };
            controls.Children.Add(view);
            var programs = new List<string?> { null };
            programs.AddRange((w.prefs.TaskManagerWatched ?? []).Select(path => (string?)path.ToLowerInvariant()));
            var program = new ComboBox
            {
                ItemsSource = programs.Select(path => path == null ? "Whole PC" : "Watched · " + System.IO.Path.GetFileName(path)).ToArray(),
                SelectedIndex = 0, MinWidth = 150, Margin = new Thickness(8, 0, 0, 0),
                ToolTip = "Programs you watch (right-click a process › Process › Watch this program) are recorded every sample."
            };
            program.Style = (Style)w.FindResource("FylrSettingsComboBox");
            program.SelectionChanged += (_, _) => { timelineProgram = program.SelectedIndex > 0 ? programs[program.SelectedIndex] : null; PaintResourceHistory(); };
            controls.Children.Add(program);

            timelineLanes = new StackPanel { Visibility = Visibility.Collapsed };
            foreach (var metric in Enum.GetValues<TaskHistoryMetric>())
            {
                var label = Text(metric switch { TaskHistoryMetric.Disk => "Disk I/O", TaskHistoryMetric.Network => "Network I/O", _ => metric.ToString().Replace("Cpu", "CPU").Replace("Gpu", "GPU") }, 11, muted);
                label.Margin = new Thickness(0, 4, 0, 2);
                timelineLanes.Children.Add(label);
                var lane = new TaskHistoryGraph { Height = 46, Focusable = true, Tag = metric };
                lane.Chosen += sample => { timelineSelection = sample; PaintResourceHistory(); };
                laneGraphs.Add(lane);
                timelineLanes.Children.Add(lane);
            }
            DockPanel.SetDock(timelineLanes, Dock.Top);
            root.Children.Add(timelineLanes);
            timelineHeatmap = new TaskHistoryHeatmap { Height = 7 * 18 + 22, Visibility = Visibility.Collapsed, Focusable = true };
            timelineHeatmap.Chosen += sample => { timelineSelection = sample; PaintResourceHistory(); };
            DockPanel.SetDock(timelineHeatmap, Dock.Top);
            root.Children.Add(timelineHeatmap);
        }

        Func<TaskHistorySample, double>? ProgramReading(TaskHistoryMetric metric)
        {
            if (timelineProgram is not { } key) return null;
            return sample => sample.Watched?.FirstOrDefault(app => app.Key == key) is { } app ? TaskHistorySample.Usage(app, metric) : 0;
        }

        static Brush MetricColor(TaskHistoryMetric metric) => metric switch
        {
            TaskHistoryMetric.Cpu => CpuColor, TaskHistoryMetric.Memory => MemoryColor, TaskHistoryMetric.Disk => DiskColor,
            TaskHistoryMetric.Network => NetColor, _ => GpuColor
        };

        void PaintHistoryViews(TaskHistorySample[] points, TaskHistorySample? sample)
        {
            if (timelineGraph == null || timelineLanes == null || timelineHeatmap == null) return;
            timelineGraph.Visibility = timelineView == "Graph" ? Visibility.Visible : Visibility.Collapsed;
            timelineLanes.Visibility = timelineView == "All lanes" ? Visibility.Visible : Visibility.Collapsed;
            timelineHeatmap.Visibility = timelineView == "Heatmap" ? Visibility.Visible : Visibility.Collapsed;
            if (timelineView == "All lanes")
                foreach (var lane in laneGraphs)
                {
                    var metric = (TaskHistoryMetric)lane.Tag;
                    lane.Update(points, timelineStart, timelineEnd, metric, sample, MetricColor(metric), edge, ProgramReading(metric));
                }
            if (timelineView == "Heatmap")
                timelineHeatmap.Update(points, timelineMetric, MetricColor(timelineMetric), muted, ProgramReading(timelineMetric));
        }

        void ToggleWatch(TaskProcess item)
        {
            if (item.Path == null) return;
            var list = w.prefs.TaskManagerWatched ??= [];
            var existing = list.FirstOrDefault(path => string.Equals(path, item.Path, StringComparison.OrdinalIgnoreCase));
            if (existing != null) list.Remove(existing); else list.Add(item.Path);
            w.Save();
            tabs.Remove("ResourceHistory");
            w.Notify(existing != null ? "Stopped watching " + ProcessLabel(item) + "." : "Watching " + ProcessLabel(item) + ": Resource history records it every sample.");
        }
    }
}

// Seven days by 24 hours, each cell the hour's average reading; click a cell to select that hour.
internal sealed class TaskHistoryHeatmap : FrameworkElement
{
    TaskHistorySample[] samples = [];
    TaskHistoryMetric metric;
    Brush tint = Brushes.White, label = Brushes.Gray;
    Func<TaskHistorySample, double>? selector;
    public event Action<TaskHistorySample>? Chosen;
    const double LabelWidth = 44, Top = 18;

    public void Update(TaskHistorySample[] points, TaskHistoryMetric measure, Brush color, Brush text, Func<TaskHistorySample, double>? reading)
    {
        (samples, metric, tint, label, selector) = (points, measure, color, text, reading);
        InvalidateVisual();
    }

    double Value(TaskHistorySample sample) => selector?.Invoke(sample) ?? sample.Value(metric);
    static DateTime Today => DateTime.Now.Date;

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        var width = ActualWidth - LabelWidth;
        if (width < 50) return;
        var cellWidth = width / 24;
        var cellHeight = (ActualHeight - Top) / 7;
        var byHour = samples.GroupBy(sample => { var local = sample.Time.LocalDateTime; return (Day: (Today - local.Date).Days, local.Hour); })
            .ToDictionary(group => group.Key, group => group.Average(Value));
        var maximum = metric is TaskHistoryMetric.Disk or TaskHistoryMetric.Network || selector != null && metric == TaskHistoryMetric.Memory
            ? Math.Max(1, byHour.Values.DefaultIfEmpty().Max()) : 100;
        var color = tint is SolidColorBrush solid ? solid.Color : Colors.White;
        var typeface = new Typeface("Segoe UI");
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (var hour = 0; hour < 24; hour += 3)
            context.DrawText(new FormattedText(hour.ToString("00", CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 10, label, dpi),
                new Point(LabelWidth + hour * cellWidth + 2, 2));
        for (var day = 0; day < 7; day++)
        {
            var date = Today.AddDays(-day);
            context.DrawText(new FormattedText(day == 0 ? "Today" : date.ToString("ddd", CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 10, label, dpi),
                new Point(0, Top + day * cellHeight + cellHeight / 2 - 7));
            for (var hour = 0; hour < 24; hour++)
            {
                var rect = new Rect(LabelWidth + hour * cellWidth + 1, Top + day * cellHeight + 1, Math.Max(1, cellWidth - 2), Math.Max(1, cellHeight - 2));
                if (byHour.TryGetValue((day, hour), out var value))
                {
                    var alpha = (byte)(40 + 215 * Math.Clamp(value / maximum, 0, 1));
                    context.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B)), null, rect, 3, 3);
                }
                else context.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(40, color.R, color.G, color.B)), 1), rect, 3, 3);
            }
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var point = e.GetPosition(this);
        var cellWidth = (ActualWidth - LabelWidth) / 24;
        var cellHeight = (ActualHeight - Top) / 7;
        if (point.X < LabelWidth || point.Y < Top || cellWidth <= 0) return;
        var hour = (int)((point.X - LabelWidth) / cellWidth);
        var day = (int)((point.Y - Top) / cellHeight);
        var middle = Today.AddDays(-day).AddHours(hour + 0.5);
        var nearest = samples.Where(sample => sample.Time.LocalDateTime.Date == middle.Date && sample.Time.LocalDateTime.Hour == hour)
            .MaxBy(sample => Value(sample));
        if (nearest != null) { Focus(); Chosen?.Invoke(nearest); }
        e.Handled = true;
    }
}
